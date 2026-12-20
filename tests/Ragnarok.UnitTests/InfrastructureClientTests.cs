using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Infrastructure.Ocr;
using Ragnarok.Infrastructure.Ollama;
using Ragnarok.Infrastructure.Pdf;
using Ragnarok.Infrastructure.Processes;
using Ragnarok.Infrastructure.Qdrant;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Ragnarok.UnitTests;

public class OllamaClientTests
{
    [Fact]
    public async Task StreamAsync_YieldsTokensUntilDone()
    {
        const string ndjson = """
            {"message":{"role":"assistant","content":"Hal"},"done":false}
            {"message":{"role":"assistant","content":"lo"},"done":false}

            {"message":{"role":"assistant","content":""},"done":true}
            {"message":{"role":"assistant","content":"ignored"},"done":false}
            """;
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(ndjson));
        var client = CreateClient(handler);

        var tokens = new List<string>();
        await foreach (var token in client.StreamAsync([PromptMessage.User("Hi")], CancellationToken.None))
        {
            tokens.Add(token);
        }

        Assert.Equal(new[] { "Hal", "lo" }, tokens);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api/chat", request.Path);
        Assert.Contains("\"num_ctx\":8192", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"stream\":true", request.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("think", request.Body, StringComparison.Ordinal); // model default unless configured
    }

    [Fact]
    public async Task StreamAsync_ThinkOff_AsksForNoReasoning_AndSkipsThinkingTokens()
    {
        const string ndjson = """
            {"message":{"role":"assistant","content":"","thinking":"Hmm"},"done":false}
            {"message":{"role":"assistant","content":"Ja"},"done":true}
            """;
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(ndjson));
        var client = new OllamaClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://ollama:11434/") },
            MsOptions.Create(new OllamaOptions { Think = false }));

        var tokens = new List<string>();
        await foreach (var token in client.StreamAsync([PromptMessage.User("Hi")], CancellationToken.None))
        {
            tokens.Add(token);
        }

        Assert.Equal(new[] { "Ja" }, tokens);
        Assert.Contains("\"think\":false", handler.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseStreamLine_ErrorLine_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => OllamaClient.ParseStreamLine("""{"error":"model not found"}"""));
    }

    [Fact]
    public async Task EmbedAsync_ReturnsFirstEmbedding()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"embeddings":[[0.5,-0.25,1.0]]}"""));

        var vector = await CreateClient(handler).EmbedAsync("Text", EmbeddingKind.Document, CancellationToken.None);

        Assert.Equal(new[] { 0.5f, -0.25f, 1.0f }, vector);
        Assert.Contains("\"model\":\"bge-m3\"", handler.Requests[0].Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nomic-embed-text", null, EmbeddingKind.Query, "search_query: Frage")]
    [InlineData("nomic-embed-text:v1.5", null, EmbeddingKind.Document, "search_document: Frage")]
    [InlineData("bge-m3", null, EmbeddingKind.Query, "Frage")]
    [InlineData("nomic-embed-text", "", EmbeddingKind.Query, "Frage")]
    [InlineData("bge-m3", "query: ", EmbeddingKind.Query, "query: Frage")]
    public async Task EmbedAsync_AddsTaskPrefixForTheModel(string model, string? queryPrefix, EmbeddingKind kind, string expectedInput)
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"embeddings":[[1.0]]}"""));
        var client = new OllamaClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://ollama:11434/") },
            MsOptions.Create(new OllamaOptions { EmbeddingModel = model, QueryPrefix = queryPrefix }));

        await client.EmbedAsync("Frage", kind, CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal(expectedInput, body.RootElement.GetProperty("input").GetString());
    }

    [Fact]
    public void EmbeddingFingerprint_ChangesWithModelOrDocumentPrefix_NotWithQueryPrefix()
    {
        const string Nomic = "nomic-embed-text";
        var baseline = new OllamaOptions { EmbeddingModel = Nomic }.EmbeddingFingerprint();

        Assert.Equal(baseline, new OllamaOptions { EmbeddingModel = Nomic }.EmbeddingFingerprint());
        Assert.Equal(baseline, new OllamaOptions { EmbeddingModel = Nomic, QueryPrefix = "x: " }.EmbeddingFingerprint());
        Assert.NotEqual(baseline, new OllamaOptions { EmbeddingModel = "bge-m3" }.EmbeddingFingerprint());
        Assert.NotEqual(baseline, new OllamaOptions { EmbeddingModel = Nomic, DocumentPrefix = "" }.EmbeddingFingerprint());
        Assert.NotEqual(baseline, new OllamaOptions { EmbeddingModel = Nomic }.EmbeddingFingerprint("sections-v2/1000/150/40"));
    }

    [Fact]
    public async Task EmbedAsync_HttpError_ExplainsHowToFix()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"error":"model not found"}""", HttpStatusCode.NotFound));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => CreateClient(handler).EmbedAsync("x", EmbeddingKind.Query, CancellationToken.None));

        Assert.Contains("ollama pull", ex.Message, StringComparison.Ordinal);
    }

    private static OllamaClient CreateClient(StubHttpHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://ollama:11434/") }, MsOptions.Create(new OllamaOptions()));
}

public class QdrantVectorStoreTests
{
    [Fact]
    public async Task SearchAsync_MapsPayloadToSearchHits()
    {
        var docId = Guid.NewGuid();
        var json = $$$"""
            {"result":[{"id":"1","score":0.83,"payload":{"document_id":"{{{docId}}}","file_name":"a.pdf","page":5,"chunk_index":2,"text":"Inhalt","is_ocr":true}}]}
            """;
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(json));

        var hits = await CreateStore(handler).SearchAsync([0.1f], topK: 3, minScore: 0.4f, documentIds: null, CancellationToken.None);

        var hit = Assert.Single(hits);
        Assert.Equal(0.83f, hit.Score, 3);
        Assert.Equal(new ChunkPayload(docId, "a.pdf", 5, 2, "Inhalt", true), hit.Payload);
        Assert.Equal("/collections/documents/points/search", handler.Requests[0].Path);
        Assert.Contains("\"score_threshold\":0.4", handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"limit\":3", handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"vector\":{\"name\":\"dense\",\"vector\":[0.1]}", handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("filter", handler.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetChunksAsync_ScrollsByDocumentAndChunkIndex()
    {
        var docId = Guid.NewGuid();
        var json = $$$"""
            {"result":{"points":[{"id":"1","payload":{"document_id":"{{{docId}}}","file_name":"a.pdf","page":70,"chunk_index":4,"text":"T","is_ocr":false}}],"next_page_offset":null}}
            """;
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(json));

        var chunks = await CreateStore(handler).GetChunksAsync(docId, [4, 6], CancellationToken.None);

        Assert.Equal(new ChunkPayload(docId, "a.pdf", 70, 4, "T", false), Assert.Single(chunks));
        Assert.Equal("/collections/documents/points/scroll", handler.Requests[0].Path);
        var body = handler.Requests[0].Body;
        Assert.Contains($"{{\"key\":\"document_id\",\"match\":{{\"value\":\"{docId}\"}}}}", body, StringComparison.Ordinal);
        Assert.Contains("{\"key\":\"chunk_index\",\"match\":{\"any\":[4,6]}}", body, StringComparison.Ordinal);
        Assert.Contains("\"with_vector\":false", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchKeywordsAsync_SendsNamedSparseVectorWithoutThreshold()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"result":[]}"""));

        await CreateStore(handler).SearchKeywordsAsync(new SparseVector([3u, 7u], [1f, 0.5f]), 4, null, CancellationToken.None);

        var body = handler.Requests[0].Body;
        Assert.Contains("\"vector\":{\"name\":\"keywords\",\"vector\":{\"indices\":[3,7],\"values\":[1,0.5]}}", body, StringComparison.Ordinal);
        Assert.DoesNotContain("score_threshold", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchKeywordsAsync_EmptyQuery_ReturnsEmptyWithoutRequest()
    {
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("must not be called"));

        var hits = await CreateStore(handler).SearchKeywordsAsync(new SparseVector([], []), 4, null, CancellationToken.None);

        Assert.Empty(hits);
    }

    [Fact]
    public async Task UpsertAsync_SendsDenseAndKeywordVectors()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"result":{}}"""));
        var record = new VectorRecord(
            Guid.NewGuid(), [0.5f], new ChunkPayload(Guid.NewGuid(), "a.pdf", 1, 0, "Text", false), new SparseVector([9u], [1.2f]));

        await CreateStore(handler).UpsertAsync([record], CancellationToken.None);

        Assert.Contains("\"vector\":{\"dense\":[0.5],\"keywords\":{\"indices\":[9],\"values\":[1.2]}}", handler.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchAsync_WithDocumentIds_SendsMatchAnyFilter()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"result":[]}"""));
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        await CreateStore(handler).SearchAsync([0.1f], 3, 0f, [a, b], CancellationToken.None);

        var body = handler.Requests[0].Body;
        Assert.Contains("\"filter\":{\"must\":[{\"key\":\"document_id\",\"match\":{\"any\":[", body, StringComparison.Ordinal);
        Assert.Contains(a.ToString(), body, StringComparison.Ordinal);
        Assert.Contains(b.ToString(), body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchAsync_EmptyDocumentFilter_ReturnsEmptyWithoutRequest()
    {
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("must not be called"));

        var hits = await CreateStore(handler).SearchAsync([0.1f], 3, 0f, [], CancellationToken.None);

        Assert.Empty(hits);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SearchAsync_CollectionMissing_ReturnsEmpty()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var hits = await CreateStore(handler).SearchAsync([0.1f], 3, 0f, documentIds: null, CancellationToken.None);

        Assert.Empty(hits);
    }

    [Fact]
    public async Task EnsureCollectionAsync_CreatesCollectionAndIndexWhenMissing()
    {
        var handler = new StubHttpHandler(r => r.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : StubHttpHandler.Json("""{"result":true}"""));

        await CreateStore(handler).EnsureCollectionAsync(768, CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Contains("\"vectors\":{\"dense\":{\"size\":768,\"distance\":\"Cosine\"}}", handler.Requests[1].Body, StringComparison.Ordinal);
        Assert.Contains("\"sparse_vectors\":{\"keywords\":{\"modifier\":\"idf\"}}", handler.Requests[1].Body, StringComparison.Ordinal);
        Assert.Contains("document_id", handler.Requests[2].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureCollectionAsync_DimensionMismatch_Throws()
    {
        var handler = new StubHttpHandler(_ =>
            StubHttpHandler.Json("""{"result":{"config":{"params":{"vectors":{"dense":{"size":384,"distance":"Cosine"}}}}}}"""));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateStore(handler).EnsureCollectionAsync(768, CancellationToken.None));

        Assert.Contains("384", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EffectiveCollection_IncludesFingerprint()
    {
        Assert.Equal("documents-abc", new QdrantOptions { Fingerprint = "abc" }.EffectiveCollection);
        Assert.Equal("documents", new QdrantOptions().EffectiveCollection);
    }

    [Fact]
    public async Task CollectionExistsAsync_NotFound_ReturnsFalse()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.False(await CreateStore(handler).CollectionExistsAsync(CancellationToken.None));
    }

    [Fact]
    public void StaleCollections_OnlyOwnOlderProfiles()
    {
        using var list = JsonDocument.Parse(
            """{"result":{"collections":[{"name":"documents"},{"name":"documents-old1"},{"name":"documents-cur"},{"name":"other"}]}}""");

        var stale = QdrantVectorStore.StaleCollections(list.RootElement, "documents", "documents-cur");

        Assert.Equal(new[] { "documents", "documents-old1" }, stale);
    }

    [Fact]
    public async Task DeleteByDocumentAsync_SendsPayloadFilter()
    {
        var docId = Guid.NewGuid();
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"result":{}}"""));

        await CreateStore(handler).DeleteByDocumentAsync(docId, CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Requests[0].Body);
        var condition = body.RootElement.GetProperty("filter").GetProperty("must")[0];
        Assert.Equal("document_id", condition.GetProperty("key").GetString());
        Assert.Equal(docId.ToString(), condition.GetProperty("match").GetProperty("value").GetString());
    }

    private static QdrantVectorStore CreateStore(StubHttpHandler handler) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("http://qdrant:6333/") },
            MsOptions.Create(new QdrantOptions()),
            NullLogger<QdrantVectorStore>.Instance);
}

public class PopplerAndTesseractTests
{
    [Fact]
    public void SplitPages_SplitsOnFormFeedAndDropsTrailingEmptyPage()
    {
        var pages = PopplerPdfTextExtractor.SplitPages("Seite 1\fSeite 2\f\f");

        Assert.Equal(new[] { "Seite 1", "Seite 2", "" }, pages);
    }

    [Fact]
    public async Task ExtractPagesAsync_CallsPdfToTextWithSafeArguments()
    {
        var runner = new RecordingRunner(new ProcessResult(0, "A\fB\f", ""));
        var extractor = new PopplerPdfTextExtractor(runner, MsOptions.Create(new PopplerOptions()));

        var pages = await extractor.ExtractPagesAsync("/data/x y;rm -rf.pdf", CancellationToken.None);

        Assert.Equal(new[] { "A", "B" }, pages);
        Assert.EndsWith("pdftotext" + (OperatingSystem.IsWindows() ? ".exe" : ""), runner.FileName, StringComparison.Ordinal);
        Assert.Contains("/data/x y;rm -rf.pdf", runner.Arguments!);
    }

    [Theory]
    [InlineData("Title:          Regeln\nCreationDate:   2023-05-04T10:11:12+02\nPages: 4", "2023-05-04")]
    [InlineData("CreationDate:   2019-11-30T00:00:00Z", "2019-11-30")]
    [InlineData("Title:          Regeln\nPages: 4", null)]
    [InlineData("CreationDate:   1970-01-01T00:00:00Z", null)]
    [InlineData("CreationDate:   kaputt", null)]
    public void ParseCreationDate_ReadsTheIsoDateOrNothing(string output, string? expected) =>
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), PopplerPdfTextExtractor.ParseCreationDate(output));

    [Fact]
    public async Task ReadCreationDateAsync_CallsPdfInfo_AndIgnoresFailures()
    {
        var ok = new RecordingRunner(new ProcessResult(0, "CreationDate:   2021-03-01T08:00:00+01", ""));
        var broken = new RecordingRunner(new ProcessResult(1, "", "Syntax Error"));

        var date = await new PopplerPdfTextExtractor(ok, MsOptions.Create(new PopplerOptions())).ReadCreationDateAsync("/d/a b.pdf", CancellationToken.None);
        var none = await new PopplerPdfTextExtractor(broken, MsOptions.Create(new PopplerOptions())).ReadCreationDateAsync("/d/a.pdf", CancellationToken.None);

        Assert.Equal(new DateOnly(2021, 3, 1), date);
        Assert.Null(none);
        Assert.EndsWith("pdfinfo" + (OperatingSystem.IsWindows() ? ".exe" : ""), ok.FileName, StringComparison.Ordinal);
        Assert.Equal(new[] { "-isodates", "/d/a b.pdf" }, ok.Arguments);
    }

    [Fact]
    public async Task ExtractPagesAsync_NonZeroExit_ThrowsWithStderr()
    {
        var runner = new RecordingRunner(new ProcessResult(1, "", "Syntax Error: broken PDF"));
        var extractor = new PopplerPdfTextExtractor(runner, MsOptions.Create(new PopplerOptions()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => extractor.ExtractPagesAsync("a.pdf", CancellationToken.None));

        Assert.Contains("broken PDF", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderPageAsync_RequestsSinglePageAtConfiguredDpi()
    {
        var runner = new RecordingRunner(new ProcessResult(0, "", ""));
        var extractor = new PopplerPdfTextExtractor(runner, MsOptions.Create(new PopplerOptions { RenderDpi = 200 }));

        var image = await extractor.RenderPageAsync("a.pdf", 3, CancellationToken.None);

        Assert.EndsWith(".png", image, StringComparison.Ordinal);
        Assert.Equal(new[] { "-f", "3", "-l", "3", "-r", "200" }, runner.Arguments!.Take(6));
    }

    [Fact]
    public async Task Tesseract_UsesConfiguredLanguages()
    {
        var runner = new RecordingRunner(new ProcessResult(0, "Erkannter Text", ""));
        var engine = new TesseractOcrEngine(runner, MsOptions.Create(new OcrOptions { TesseractLanguages = "deu" }));

        var text = await engine.RecognizeAsync("page.png", CancellationToken.None);

        Assert.Equal("Erkannter Text", text);
        Assert.Equal(new[] { "page.png", "stdout", "-l", "deu", "--psm", "3" }, runner.Arguments);
    }

    private sealed class RecordingRunner(ProcessResult result) : IProcessRunner
    {
        public string? FileName { get; private set; }

        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
        {
            FileName = fileName;
            Arguments = arguments;
            return Task.FromResult(result);
        }
    }
}
