using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Infrastructure.Ollama;

public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";

    public Uri BaseUrl { get; set; } = new("http://localhost:11434");

    public string ChatModel { get; set; } = "llama3.2";

    /// <summary>
    /// bge-m3 is multilingual. In the evaluation it kept topics apart far better than nomic-embed-text
    /// on German documents (topic purity 9/10 vs 6/10) and cut the answer time ten-fold.
    /// </summary>
    public string EmbeddingModel { get; set; } = "bge-m3";

    /// <summary>Context window requested from Ollama. Its default (2048) is too small for RAG prompts.</summary>
    public int NumCtx { get; set; } = 8192;

    public double Temperature { get; set; } = 0.2;

    /// <summary>
    /// Reasoning of thinking models (qwen3, gpt-oss, …). Null = the model's default; false turns it off, which makes
    /// such a model answer much sooner (the reasoning is not shown anyway). Leave it null for models without thinking.
    /// </summary>
    public bool? Think { get; set; }

    /// <summary>Prefix for search queries. Null = automatic (task prefixes for nomic-embed-text, none otherwise).</summary>
    public string? QueryPrefix { get; set; }

    /// <summary>Prefix for document chunks. Null = automatic, see <see cref="QueryPrefix"/>.</summary>
    public string? DocumentPrefix { get; set; }

    /// <summary>nomic-embed-text is trained with task prefixes; without them query and document vectors blur.</summary>
    private bool UsesNomicPrefixes => EmbeddingModel.StartsWith("nomic-embed-text", StringComparison.OrdinalIgnoreCase);

    public string EffectiveQueryPrefix => QueryPrefix ?? (UsesNomicPrefixes ? "search_query: " : string.Empty);

    public string EffectiveDocumentPrefix => DocumentPrefix ?? (UsesNomicPrefixes ? "search_document: " : string.Empty);

    /// <summary>
    /// Identifies how stored vectors were produced (model + document prefix, plus the chunking profile
    /// when given). Part of the Qdrant collection name, so a change leads to a new collection and an
    /// automatic re-index.
    /// </summary>
    public string EmbeddingFingerprint(string? chunkingProfile = null)
    {
        var profile = chunkingProfile is null ? string.Empty : $"\n{chunkingProfile}";
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{EmbeddingModel}\n{EffectiveDocumentPrefix}{profile}"));
        return Convert.ToHexStringLower(bytes)[..10];
    }
}

/// <summary>Talks to a local Ollama server via its REST API. No data leaves the machine.</summary>
public sealed class OllamaClient(HttpClient http, IOptions<OllamaOptions> options) : IChatModel, IEmbeddingModel
{
    private readonly OllamaOptions _options = options.Value;

    public async Task<float[]> EmbedAsync(string text, EmbeddingKind kind, CancellationToken ct)
    {
        var prefix = kind == EmbeddingKind.Query ? _options.EffectiveQueryPrefix : _options.EffectiveDocumentPrefix;
        var request = new EmbedRequest(_options.EmbeddingModel, prefix + text);
        using var response = await http.PostAsJsonAsync("api/embed", request, OllamaJson.Options, ct);
        await EnsureSuccessAsync(response, ct);

        var body = await response.Content.ReadFromJsonAsync<EmbedResponse>(OllamaJson.Options, ct);
        if (body?.Embeddings is not [var first, ..] || first.Length == 0)
        {
            throw new InvalidOperationException($"Ollama returned no embedding for model '{_options.EmbeddingModel}'.");
        }

        return first;
    }

    public async IAsyncEnumerable<string> StreamAsync(
        IReadOnlyList<PromptMessage> messages,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var request = new ChatRequest(
            _options.ChatModel,
            messages.Select(m => new ChatMessageDto(m.Role, m.Content)).ToList(),
            Stream: true,
            new ChatRequestOptions(_options.NumCtx, _options.Temperature),
            _options.Think);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = JsonContent.Create(request, options: OllamaJson.Options),
        };
        using var response = await http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(response, ct);

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var chunk = ParseStreamLine(line);
            if (chunk is null)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(chunk.Value.Token))
            {
                yield return chunk.Value.Token;
            }

            if (chunk.Value.Done)
            {
                yield break;
            }
        }
    }

    /// <summary>Parses one NDJSON line of Ollama's streaming chat response.</summary>
    internal static (string? Token, bool Done)? ParseStreamLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var chunk = JsonSerializer.Deserialize<ChatStreamChunk>(line, OllamaJson.Options);
        if (chunk is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(chunk.Error))
        {
            throw new InvalidOperationException($"Ollama error: {chunk.Error}");
        }

        return (chunk.Message?.Content, chunk.Done);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        throw new HttpRequestException(
            $"Ollama returned {(int)response.StatusCode}: {body}. Is the model pulled (ollama pull)?",
            null,
            response.StatusCode);
    }

    private sealed record EmbedRequest(string Model, string Input);

    private sealed record EmbedResponse(float[][]? Embeddings);

    private sealed record ChatRequest(
        string Model, IReadOnlyList<ChatMessageDto> Messages, bool Stream, ChatRequestOptions Options, bool? Think);

    private sealed record ChatMessageDto(string Role, string Content);

    private sealed record ChatRequestOptions(
        [property: JsonPropertyName("num_ctx")] int NumCtx,
        double Temperature);

    private sealed record ChatStreamChunk(ChatMessageDto? Message, bool Done, string? Error);
}

internal static class OllamaJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
