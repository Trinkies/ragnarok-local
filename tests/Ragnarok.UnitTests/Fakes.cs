using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Infrastructure.Persistence;

namespace Ragnarok.UnitTests;

/// <summary>Real SQLite in memory: same SQL translation as production, no files.</summary>
internal sealed class InMemoryDb : IAppDbContextFactory, IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<AppDbContext> _options;

    public InMemoryDb()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public AppDbContext Create() => new(_options);

    public Task<IAppDbContext> CreateAsync(CancellationToken ct) => Task.FromResult<IAppDbContext>(Create());

    public void Dispose() => _connection.Dispose();
}

internal sealed class FakeEmbeddings : IEmbeddingModel
{
    public List<string> Inputs { get; } = [];

    public List<EmbeddingKind> Kinds { get; } = [];

    public bool Fail { get; set; }

    public Task<float[]> EmbedAsync(string text, EmbeddingKind kind, CancellationToken ct)
    {
        if (Fail)
        {
            throw new HttpRequestException("ollama down");
        }

        Inputs.Add(text);
        Kinds.Add(kind);
        return Task.FromResult(new[] { 0.1f, 0.2f, 0.3f });
    }
}

internal sealed class FakeVectorStore : IVectorStore
{
    public List<VectorRecord> Records { get; } = [];

    public List<Guid> DeletedDocuments { get; } = [];

    public IReadOnlyList<SearchHit> Hits { get; set; } = [];

    public int? EnsuredSize { get; private set; }

    public bool CollectionExists { get; set; } = true;

    public int StaleCollectionDeletes { get; private set; }

    public Task<bool> CollectionExistsAsync(CancellationToken ct) => Task.FromResult(CollectionExists);

    public Task DeleteStaleCollectionsAsync(CancellationToken ct)
    {
        StaleCollectionDeletes++;
        return Task.CompletedTask;
    }

    public Task EnsureCollectionAsync(int vectorSize, CancellationToken ct)
    {
        EnsuredSize = vectorSize;
        return Task.CompletedTask;
    }

    public Task UpsertAsync(IReadOnlyList<VectorRecord> records, CancellationToken ct)
    {
        Records.AddRange(records);
        return Task.CompletedTask;
    }

    /// <summary>The document filter of the last search; null means "all documents".</summary>
    public IReadOnlyCollection<Guid>? LastDocumentFilter { get; private set; }

    public int Searches { get; private set; }

    public Task<IReadOnlyList<SearchHit>> SearchAsync(
        float[] queryVector, int topK, float minScore, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct)
    {
        Searches++;
        LastDocumentFilter = documentIds;
        IReadOnlyList<SearchHit> hits = documentIds is null
            ? Hits
            : Hits.Where(h => documentIds.Contains(h.Payload.DocumentId)).ToList();
        return Task.FromResult(hits);
    }

    /// <summary>Chunks returned by <see cref="GetChunksAsync"/> (filtered by document and index).</summary>
    public List<ChunkPayload> StoredChunks { get; } = [];

    public bool FailGetChunks { get; set; }

    public Task<IReadOnlyList<ChunkPayload>> GetChunksAsync(Guid documentId, IReadOnlyCollection<int> chunkIndices, CancellationToken ct)
    {
        if (FailGetChunks)
        {
            throw new HttpRequestException("qdrant down");
        }

        IReadOnlyList<ChunkPayload> chunks = StoredChunks.Where(c => c.DocumentId == documentId && chunkIndices.Contains(c.ChunkIndex)).ToList();
        return Task.FromResult(chunks);
    }

    public IReadOnlyList<SearchHit> KeywordHits { get; set; } = [];

    public SparseVector? LastKeywordQuery { get; private set; }

    public int KeywordSearches { get; private set; }

    public Task<IReadOnlyList<SearchHit>> SearchKeywordsAsync(
        SparseVector query, int topK, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct)
    {
        KeywordSearches++;
        LastKeywordQuery = query;
        LastDocumentFilter = documentIds;
        IReadOnlyList<SearchHit> hits = documentIds is null
            ? KeywordHits
            : KeywordHits.Where(h => documentIds.Contains(h.Payload.DocumentId)).ToList();
        return Task.FromResult(hits);
    }

    public Task DeleteByDocumentAsync(Guid documentId, CancellationToken ct)
    {
        DeletedDocuments.Add(documentId);
        Records.RemoveAll(r => r.Payload.DocumentId == documentId);
        return Task.CompletedTask;
    }
}

internal sealed class FakeChatModel(params string[] tokens) : IChatModel
{
    public IReadOnlyList<PromptMessage>? LastPrompt { get; private set; }

    /// <summary>Prompts of follow-up rewrite calls; they do not change <see cref="LastPrompt"/>.</summary>
    public List<IReadOnlyList<PromptMessage>> RewritePrompts { get; } = [];

    /// <summary>Reply to a rewrite call; null echoes the follow-up question (search as before).</summary>
    public string? RewriteReply { get; set; }

    public bool FailRewrite { get; set; }

    /// <summary>Prompts of query translation calls; they do not change <see cref="LastPrompt"/>.</summary>
    public List<IReadOnlyList<PromptMessage>> TranslatePrompts { get; } = [];

    /// <summary>Reply to a translation call; null echoes the query (nothing to translate).</summary>
    public string? TranslateReply { get; set; }

    public async IAsyncEnumerable<string> StreamAsync(
        IReadOnlyList<PromptMessage> messages, [EnumeratorCancellation] CancellationToken ct)
    {
        if (messages[0].Content == QueryRewriter.Instructions)
        {
            RewritePrompts.Add(messages);
            if (FailRewrite)
            {
                throw new HttpRequestException("model busy");
            }

            await Task.Yield();
            yield return RewriteReply ?? messages[^1].Content.Split("Follow-up question: ")[^1];
            yield break;
        }

        if (messages[0].Content == QueryTranslator.Instructions)
        {
            TranslatePrompts.Add(messages);
            await Task.Yield();
            yield return TranslateReply ?? messages[^1].Content.Split("Query: ")[^1];
            yield break;
        }

        LastPrompt = messages;
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return token;
        }
    }
}

internal sealed class FakePdf(params string[] pages) : IPdfTextExtractor
{
    public List<int> RenderedPages { get; } = [];

    public DateOnly? CreationDate { get; set; }

    public Task<DateOnly?> ReadCreationDateAsync(string pdfPath, CancellationToken ct) => Task.FromResult(CreationDate);

    public Task<IReadOnlyList<string>> ExtractPagesAsync(string pdfPath, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(pages);

    public Task<string> RenderPageAsync(string pdfPath, int pageNumber, CancellationToken ct)
    {
        RenderedPages.Add(pageNumber);
        var path = Path.Combine(Path.GetTempPath(), $"fake-page-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, [1, 2, 3]);
        return Task.FromResult(path);
    }
}

internal sealed class FakeOcr(string name, Func<string> recognize) : IOcrEngine
{
    public int Calls { get; private set; }

    public string Name => name;

    public Task<string> RecognizeAsync(string imagePath, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(recognize());
    }
}

internal sealed class FakeFileStore : IDocumentFileStore
{
    public string GetAbsolutePath(string storagePath) => "/fake/" + storagePath;

    public List<string> Saved { get; } = [];

    public Task<StoredFile> SaveAsync(string originalFileName, Stream content, CancellationToken ct)
    {
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        Saved.Add(originalFileName);
        return Task.FromResult(new StoredFile($"{sha}.pdf", sha, content.Length));
    }

    public void Delete(string storagePath)
    {
    }
}

/// <summary>Returns canned HTTP responses and records the requests.</summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method, request.RequestUri!.PathAndQuery, body));
        return respond(request);
    }
}

/// <summary>Scores passages by a fixed text-to-score map (0 for unknown passages) and records the calls.</summary>
internal sealed class FakeReranker(IReadOnlyDictionary<string, float> scores) : IReranker
{
    public List<(string Query, IReadOnlyList<string> Passages)> Calls { get; } = [];

    public bool Fail { get; set; }

    public bool TimeOut { get; set; }

    /// <summary>Scores per query and passage; when set, it replaces the fixed map.</summary>
    public Func<string, string, float>? ByQuery { get; set; }

    public Task<IReadOnlyList<float>> ScoreAsync(string query, IReadOnlyList<string> passages, CancellationToken ct)
    {
        Calls.Add((query, passages));
        if (Fail)
        {
            throw new HttpRequestException("reranker down");
        }

        if (TimeOut)
        {
            // HttpClient reports its own timeout as a cancellation, although the caller did not cancel.
            throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");
        }

        IReadOnlyList<float> result = passages.Select(p => ByQuery?.Invoke(query, p) ?? scores.GetValueOrDefault(p)).ToList();
        return Task.FromResult(result);
    }
}
