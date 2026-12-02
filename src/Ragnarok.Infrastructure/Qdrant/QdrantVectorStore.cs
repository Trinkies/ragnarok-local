using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Infrastructure.Qdrant;

public sealed class QdrantOptions
{
    public const string SectionName = "Qdrant";

    public Uri BaseUrl { get; set; } = new("http://localhost:6333");

    /// <summary>Base name. The effective collection is "{Collection}-{fingerprint}", see <see cref="EffectiveCollection"/>.</summary>
    public string Collection { get; set; } = "documents";

    /// <summary>Embedding fingerprint, set at startup from the Ollama options (not meant to be configured).</summary>
    public string? Fingerprint { get; set; }

    public string EffectiveCollection => string.IsNullOrEmpty(Fingerprint) ? Collection : $"{Collection}-{Fingerprint}";
}

/// <summary>Qdrant via its REST API. Cosine distance; one point per chunk; payload carries the citation data.</summary>
public sealed class QdrantVectorStore(
    HttpClient http,
    IOptions<QdrantOptions> options,
    ILogger<QdrantVectorStore> logger) : IVectorStore
{
    private readonly string _baseName = options.Value.Collection;
    private readonly string _collection = Uri.EscapeDataString(options.Value.EffectiveCollection);

    public async Task EnsureCollectionAsync(int vectorSize, CancellationToken ct)
    {
        using var existing = await http.GetAsync($"collections/{_collection}", ct);
        if (existing.IsSuccessStatusCode)
        {
            var info = await existing.Content.ReadFromJsonAsync<JsonElement>(ct);
            var size = ReadVectorSize(info);
            if (size is not null && size != vectorSize)
            {
                throw new InvalidOperationException(
                    $"Qdrant collection '{_collection}' has vector size {size}, but the embedding model returns {vectorSize}. " +
                    "Delete the collection or re-ingest all documents after changing the embedding model.");
            }

            return;
        }

        if (existing.StatusCode != HttpStatusCode.NotFound)
        {
            existing.EnsureSuccessStatusCode();
        }

        var create = new { vectors = new { size = vectorSize, distance = "Cosine" } };
        using var created = await http.PutAsJsonAsync($"collections/{_collection}", create, ct);
        created.EnsureSuccessStatusCode();

        // Index document_id so delete-by-document stays fast with many points.
        var index = new { field_name = "document_id", field_schema = "keyword" };
        using var indexed = await http.PutAsJsonAsync($"collections/{_collection}/index?wait=true", index, ct);
        indexed.EnsureSuccessStatusCode();

        logger.LogInformation("Created Qdrant collection {Collection} with vector size {Size}", _collection, vectorSize);
    }

    public async Task UpsertAsync(IReadOnlyList<VectorRecord> records, CancellationToken ct)
    {
        if (records.Count == 0)
        {
            return;
        }

        var body = new UpsertRequest(records.Select(r => new PointDto(r.Id, r.Vector, PayloadDto.From(r.Payload))).ToList());
        using var response = await http.PutAsJsonAsync($"collections/{_collection}/points?wait=true", body, QdrantJson.Options, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        float[] queryVector, int topK, float minScore, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct)
    {
        if (documentIds is { Count: 0 })
        {
            return []; // an empty library has nothing to find
        }

        var filter = documentIds is null
            ? null
            : new SearchFilter([new FieldCondition("document_id", new MatchAny(documentIds.Select(id => id.ToString()).ToList()))]);
        var body = new SearchRequest(queryVector, topK, WithPayload: true, ScoreThreshold: minScore, Filter: filter);
        using var response = await http.PostAsJsonAsync($"collections/{_collection}/points/search", body, QdrantJson.Options, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Nothing ingested yet.
            return [];
        }

        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SearchResponse>(QdrantJson.Options, ct);
        return (result?.Result ?? [])
            .Where(p => p.Payload is not null)
            .Select(p => new SearchHit(p.Payload!.ToChunk(), p.Score))
            .ToList();
    }

    public async Task DeleteByDocumentAsync(Guid documentId, CancellationToken ct)
    {
        var body = new
        {
            filter = new
            {
                must = new[] { new { key = "document_id", match = new { value = documentId.ToString() } } },
            },
        };
        using var response = await http.PostAsJsonAsync($"collections/{_collection}/points/delete?wait=true", body, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        response.EnsureSuccessStatusCode();
    }

    public async Task<bool> CollectionExistsAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync($"collections/{_collection}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task DeleteStaleCollectionsAsync(CancellationToken ct)
    {
        var list = await http.GetFromJsonAsync<JsonElement>("collections", ct);
        foreach (var name in StaleCollections(list, _baseName, Uri.UnescapeDataString(_collection)))
        {
            using var response = await http.DeleteAsync($"collections/{Uri.EscapeDataString(name)}", ct);
            response.EnsureSuccessStatusCode();
            logger.LogInformation("Deleted stale Qdrant collection {Collection}", name);
        }
    }

    /// <summary>Collections named like ours (base or base-fingerprint) except the current one. Others are left alone.</summary>
    internal static IReadOnlyList<string> StaleCollections(JsonElement list, string baseName, string current)
    {
        var stale = new List<string>();
        if (!list.TryGetProperty("result", out var result) || !result.TryGetProperty("collections", out var collections))
        {
            return stale;
        }

        foreach (var c in collections.EnumerateArray())
        {
            var name = c.GetProperty("name").GetString();
            if (name is null || name == current)
            {
                continue;
            }

            if (name == baseName || name.StartsWith(baseName + "-", StringComparison.Ordinal))
            {
                stale.Add(name);
            }
        }

        return stale;
    }

    internal static int? ReadVectorSize(JsonElement info)
    {
        // { "result": { "config": { "params": { "vectors": { "size": 768, ... } } } } }
        if (info.TryGetProperty("result", out var result) &&
            result.TryGetProperty("config", out var config) &&
            config.TryGetProperty("params", out var parameters) &&
            parameters.TryGetProperty("vectors", out var vectors) &&
            vectors.ValueKind == JsonValueKind.Object &&
            vectors.TryGetProperty("size", out var size) &&
            size.TryGetInt32(out var value))
        {
            return value;
        }

        return null;
    }

    internal sealed record UpsertRequest(IReadOnlyList<PointDto> Points);

    internal sealed record PointDto(Guid Id, float[] Vector, PayloadDto Payload);

    internal sealed record SearchRequest(
        float[] Vector,
        int Limit,
        [property: JsonPropertyName("with_payload")] bool WithPayload,
        [property: JsonPropertyName("score_threshold")] float ScoreThreshold,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SearchFilter? Filter = null);

    /// <summary>Qdrant payload filter; uses the keyword index on <c>document_id</c>.</summary>
    internal sealed record SearchFilter(IReadOnlyList<FieldCondition> Must);

    internal sealed record FieldCondition(string Key, MatchAny Match);

    internal sealed record MatchAny(IReadOnlyList<string> Any);

    internal sealed record SearchResponse(IReadOnlyList<ScoredPointDto>? Result);

    internal sealed record ScoredPointDto(float Score, PayloadDto? Payload);

    internal sealed record PayloadDto(
        [property: JsonPropertyName("document_id")] string DocumentId,
        [property: JsonPropertyName("file_name")] string FileName,
        [property: JsonPropertyName("page")] int Page,
        [property: JsonPropertyName("chunk_index")] int ChunkIndex,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("is_ocr")] bool IsOcr)
    {
        public static PayloadDto From(ChunkPayload p) =>
            new(p.DocumentId.ToString(), p.FileName, p.PageNumber, p.ChunkIndex, p.Text, p.IsOcr);

        public ChunkPayload ToChunk() =>
            new(Guid.TryParse(DocumentId, out var id) ? id : Guid.Empty, FileName, Page, ChunkIndex, Text, IsOcr);
    }
}

internal static class QdrantJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
