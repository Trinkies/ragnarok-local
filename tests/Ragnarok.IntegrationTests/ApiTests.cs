using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.IntegrationTests;

/// <summary>The REST API against the real app; models and vector store are replaced by in-memory fakes.</summary>
public sealed class ApiTests : IClassFixture<WebAppFactory>, IDisposable
{
    private readonly ApiFakes _fakes = new();
    private readonly WebApplicationFactory<Program> _factory;

    public ApiTests(WebAppFactory factory)
    {
        _factory = factory.WithWebHostBuilder(b => b.ConfigureTestServices(_fakes.Register));
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Libraries_CreateListDelete()
    {
        using var client = _factory.CreateClient();
        var name = "Spiel " + Guid.NewGuid().ToString("N")[..6];

        var created = await client.PostAsJsonAsync(U("/api/libraries"), new { name });
        var duplicate = await client.PostAsJsonAsync(U("/api/libraries"), new { name = name.ToUpperInvariant() });
        var invalid = await client.PostAsJsonAsync(U("/api/libraries"), new { name = " " });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var list = await client.GetStringAsync(U("/api/libraries"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains(name, list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(U($"/api/libraries/{id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(U($"/api/libraries/{id}"))).StatusCode);
    }

    [Fact]
    public async Task Upload_PdfIntoLibrary_IsAccepted_DuplicateAndNonPdfAreRejected()
    {
        using var client = _factory.CreateClient();
        var libraryId = await CreateLibraryAsync(client);
        var pdf = UniquePdf();

        var accepted = await client.PostAsync(U("/api/documents"), Upload(pdf, "regeln.pdf", libraryId));
        var duplicate = await client.PostAsync(U("/api/documents"), Upload(pdf, "kopie.pdf", null));
        var notPdf = await client.PostAsync(U("/api/documents"), Upload("hallo"u8.ToArray(), "x.pdf", null));
        var listed = await client.GetStringAsync(U($"/api/documents?libraryId={libraryId}"));

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notPdf.StatusCode);
        Assert.Contains("regeln.pdf", listed, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"", listed, StringComparison.Ordinal); // enums as names, not numbers
    }

    [Fact]
    public async Task Ask_OneShot_ReturnsAnswerWithOnlyCitedSources()
    {
        using var client = _factory.CreateClient();
        _fakes.Vectors.Hits = [Hit(Guid.NewGuid(), "Der Tank fasst 1,8 Liter.", 0.9f), Hit(Guid.NewGuid(), "Garantie 24 Monate.", 0.85f)];

        var response = await client.PostAsJsonAsync(U("/api/ask"), new { question = "Wie viel fasst der Tank?" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Der Tank fasst 1,8 Liter [1].", body.GetProperty("answer").GetString());
        Assert.Equal(1, body.GetProperty("sources").GetArrayLength());
        Assert.Null(_fakes.Vectors.LastFilter);
    }

    [Fact]
    public async Task Ask_InLibraryConversation_SearchesOnlyLibraryDocuments()
    {
        using var client = _factory.CreateClient();
        var libraryId = await CreateLibraryAsync(client);
        var upload = await client.PostAsync(U("/api/documents"), Upload(UniquePdf(), "spiel.pdf", libraryId));
        var documentId = (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();
        _fakes.Vectors.Hits = [Hit(Guid.NewGuid(), "Fremdes Spiel.", 0.95f), Hit(documentId, "Der Tank fasst 1,8 Liter.", 0.9f)];

        var conversation = await client.PostAsJsonAsync(U("/api/conversations"), new { libraryId });
        var conversationId = (await conversation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var response = await client.PostAsJsonAsync(U($"/api/conversations/{conversationId}/messages"), new { question = "Tank?" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var messages = await client.GetStringAsync(U($"/api/conversations/{conversationId}/messages"));

        Assert.Equal(HttpStatusCode.Created, conversation.StatusCode);
        Assert.Equal(new[] { documentId }, _fakes.Vectors.LastFilter);
        Assert.Equal(documentId, body.GetProperty("sources")[0].GetProperty("documentId").GetGuid());
        Assert.Contains("\"role\":\"Assistant\"", messages, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetGlossary_IsListed_UnknownLibraryIsRejected()
    {
        using var client = _factory.CreateClient();
        var libraryId = await CreateLibraryAsync(client);

        var set = await client.PutAsJsonAsync(U($"/api/libraries/{libraryId}/glossary"), new { glossary = "Emberwatch = Glutwacht" });
        var unknown = await client.PutAsJsonAsync(U($"/api/libraries/{Guid.NewGuid()}/glossary"), new { glossary = "a = b" });
        var listed = await client.GetStringAsync(U("/api/libraries"));

        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("\"glossary\":\"Emberwatch = Glutwacht\"", listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetPublishedOn_IsListed_FutureDateAndUnknownDocumentAreRejected()
    {
        using var client = _factory.CreateClient();
        var libraryId = await CreateLibraryAsync(client);
        var uploaded = await client.PostAsync(U("/api/documents"), Upload(UniquePdf(), "errata.pdf", libraryId));
        var id = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();

        var set = await client.PutAsJsonAsync(U($"/api/documents/{id}/published"), new { publishedOn = "2022-11-01" });
        var future = await client.PutAsJsonAsync(U($"/api/documents/{id}/published"), new { publishedOn = DateTime.UtcNow.AddYears(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
        var unknown = await client.PutAsJsonAsync(U($"/api/documents/{Guid.NewGuid()}/published"), new { publishedOn = "2022-11-01" });
        var listed = await client.GetStringAsync(U($"/api/documents?libraryId={libraryId}"));

        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("\"publishedOn\":\"2022-11-01\"", listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetPriority_IsListed_UnknownDocumentAndValueAreRejected()
    {
        using var client = _factory.CreateClient();
        var libraryId = await CreateLibraryAsync(client);
        var uploaded = await client.PostAsync(U("/api/documents"), Upload(UniquePdf(), "faq.pdf", libraryId));
        var id = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();

        var set = await client.PutAsJsonAsync(U($"/api/documents/{id}/priority"), new { priority = "Authoritative" });
        var unknown = await client.PutAsJsonAsync(U($"/api/documents/{Guid.NewGuid()}/priority"), new { priority = "Excluded" });
        var invalid = await client.PutAsJsonAsync(U($"/api/documents/{id}/priority"), new { priority = "Wichtig" });
        var listed = await client.GetStringAsync(U($"/api/documents?libraryId={libraryId}"));

        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("\"priority\":\"Authoritative\"", listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteConversation_RemovesItWithItsMessages()
    {
        using var client = _factory.CreateClient();
        _fakes.Vectors.Hits = [Hit(Guid.NewGuid(), "Der Tank fasst 1,8 Liter.", 0.9f)];
        var conversation = await client.PostAsJsonAsync(U("/api/conversations"), new { libraryId = (Guid?)null });
        var id = (await conversation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await client.PostAsJsonAsync(U($"/api/conversations/{id}/messages"), new { question = "Tank?" });

        var deleted = await client.DeleteAsync(U($"/api/conversations/{id}"));
        var messages = await client.GetAsync(U($"/api/conversations/{id}/messages"));
        var again = await client.DeleteAsync(U($"/api/conversations/{id}"));

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, messages.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Stream_SendsSourcesTokensAndDoneAsServerSentEvents()
    {
        using var client = _factory.CreateClient();
        _fakes.Vectors.Hits = [Hit(Guid.NewGuid(), "Der Tank fasst 1,8 Liter.", 0.9f)];
        var conversation = await client.PostAsJsonAsync(U("/api/conversations"), new { libraryId = (Guid?)null });
        var id = (await conversation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var response = await client.PostAsJsonAsync(U($"/api/conversations/{id}/messages/stream"), new { question = "Tank?" });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var sources = EventPosition(body, "sources");
        var token = EventPosition(body, "token");
        var done = EventPosition(body, "done");
        Assert.True(sources >= 0 && sources < token && token < done, body);
    }

    [Fact]
    public async Task Rating_AppearsInFeedbackAndEvalCaseDrafts()
    {
        using var client = _factory.CreateClient();
        _fakes.Vectors.Hits = [Hit(Guid.NewGuid(), "Der Tank fasst 1,8 Liter.", 0.9f)];
        var question = "Wie viel fasst der Tank? " + Guid.NewGuid().ToString("N")[..6];
        var answer = await (await client.PostAsJsonAsync(U("/api/ask"), new { question })).Content.ReadFromJsonAsync<JsonElement>();
        var messageId = answer.GetProperty("messageId").GetGuid();

        var rated = await client.PutAsJsonAsync(U($"/api/messages/{messageId}/rating"), new { rating = "Helpful" });
        var unknown = await client.PutAsJsonAsync(U($"/api/messages/{Guid.NewGuid()}/rating"), new { rating = "Helpful" });
        var feedback = await client.GetStringAsync(U("/api/feedback"));
        var download = await client.GetAsync(U("/admin/feedback/eval-cases.json"));
        var drafts = await download.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NoContent, rated.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains(question, feedback, StringComparison.Ordinal);
        Assert.Contains("\"rating\":\"Helpful\"", feedback, StringComparison.Ordinal);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains(question, drafts, StringComparison.Ordinal);
        Assert.Contains("\"expectedSource\": \"d.pdf\"", drafts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidRequests_ReturnClientErrors()
    {
        using var client = _factory.CreateClient();

        var empty = await client.PostAsJsonAsync(U("/api/ask"), new { question = "  " });
        var unknownLibrary = await client.PostAsJsonAsync(U("/api/ask"), new { question = "Frage", libraryId = Guid.NewGuid() });
        var unknownConversation = await client.PostAsJsonAsync(U($"/api/conversations/{Guid.NewGuid()}/messages"), new { question = "Frage" });

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownLibrary.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownConversation.StatusCode);
    }

    [Fact]
    public async Task ApiKey_WhenConfigured_IsRequired()
    {
        using var keyed = _factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Api:Key"] = "test-key" })));
        using var client = keyed.CreateClient();

        var without = await client.GetAsync(U("/api/libraries"));
        client.DefaultRequestHeaders.Add("X-Api-Key", "wrong");
        var wrong = await client.GetAsync(U("/api/libraries"));
        client.DefaultRequestHeaders.Remove("X-Api-Key");
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var with = await client.GetAsync(U("/api/libraries"));

        Assert.Equal(HttpStatusCode.Unauthorized, without.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, with.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheApi()
    {
        using var client = _factory.CreateClient();

        var json = await client.GetStringAsync(U("/openapi/v1.json"));

        Assert.Contains("/api/ask", json, StringComparison.Ordinal);
        Assert.Contains("/api/libraries", json, StringComparison.Ordinal);
    }

    private static int EventPosition(string body, string eventType) =>
        System.Text.RegularExpressions.Regex.Match(body, $@"^event: ?{eventType}\r?$", System.Text.RegularExpressions.RegexOptions.Multiline) is { Success: true } m
            ? m.Index
            : -1;

    private static Uri U(string path) => new(path, UriKind.Relative);

    private static async Task<Guid> CreateLibraryAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(U("/api/libraries"), new { name = "Spiel " + Guid.NewGuid().ToString("N")[..8] });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static byte[] UniquePdf() => Encoding.ASCII.GetBytes($"%PDF-1.4\n% {Guid.NewGuid()}\n%%EOF\n");

    private static MultipartFormDataContent Upload(byte[] content, string fileName, Guid? libraryId)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent { { file, "file", fileName } };
        if (libraryId is not null)
        {
            form.Add(new StringContent(libraryId.Value.ToString()), "libraryId");
        }

        return form;
    }

    private static SearchHit Hit(Guid documentId, string text, float score) =>
        new(new ChunkPayload(documentId, "d.pdf", 1, 0, text, IsOcr: false), score);
}

/// <summary>Replaces Ollama and Qdrant: deterministic answers, no network.</summary>
internal sealed class ApiFakes
{
    public FakeVectorStore Vectors { get; } = new();

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<IVectorStore>(Vectors);
        services.AddSingleton<IEmbeddingModel, FakeEmbeddings>();
        services.AddSingleton<IChatModel, EchoChatModel>();
    }

    internal sealed class FakeEmbeddings : IEmbeddingModel
    {
        public Task<float[]> EmbedAsync(string text, EmbeddingKind kind, CancellationToken ct) => Task.FromResult(new[] { 1f, 0f });
    }

    /// <summary>Answers with the first sentence of source [1] and cites it.</summary>
    internal sealed class EchoChatModel : IChatModel
    {
        public async IAsyncEnumerable<string> StreamAsync(
            IReadOnlyList<PromptMessage> messages, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            var system = messages[0].Content;
            var start = system.IndexOf("Der Tank", StringComparison.Ordinal);
            yield return start < 0 ? "Dazu finde ich in den hochgeladenen Dokumenten keine Information." : "Der Tank fasst ";
            if (start >= 0)
            {
                yield return "1,8 Liter [1].";
            }
        }
    }

    internal sealed class FakeVectorStore : IVectorStore
    {
        private readonly Lock _gate = new();

        public IReadOnlyList<SearchHit> Hits { get; set; } = [];

        public IReadOnlyCollection<Guid>? LastFilter { get; private set; }

        public Task<IReadOnlyList<SearchHit>> SearchAsync(
            float[] queryVector, int topK, float minScore, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct)
        {
            lock (_gate)
            {
                LastFilter = documentIds;
                IReadOnlyList<SearchHit> hits = documentIds is null ? Hits : Hits.Where(h => documentIds.Contains(h.Payload.DocumentId)).ToList();
                return Task.FromResult(hits);
            }
        }

        public Task<IReadOnlyList<SearchHit>> SearchKeywordsAsync(
            SparseVector query, int topK, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SearchHit>>([]);

        public Task EnsureCollectionAsync(int vectorSize, CancellationToken ct) => Task.CompletedTask;

        public Task UpsertAsync(IReadOnlyList<VectorRecord> records, CancellationToken ct) => Task.CompletedTask;

        public Task DeleteByDocumentAsync(Guid documentId, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<ChunkPayload>> GetChunksAsync(Guid documentId, IReadOnlyCollection<int> chunkIndices, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ChunkPayload>>([]);

        public Task<bool> CollectionExistsAsync(CancellationToken ct) => Task.FromResult(true);

        public Task DeleteStaleCollectionsAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
