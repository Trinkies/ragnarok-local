using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Options;
using Ragnarok.Domain;

namespace Ragnarok.UnitTests;

public sealed class IngestionServiceTests : IDisposable
{
    private const string LongText =
        "Die Kaffeemaschine muss nach 200 Bezügen entkalkt werden. Dazu den Tank mit Entkalker füllen und das Programm starten.";

    private readonly InMemoryDb _db = new();
    private readonly FakeEmbeddings _embeddings = new();
    private readonly FakeVectorStore _vectors = new();

    [Fact]
    public async Task IngestAsync_TextPdf_StoresChunksWithPageNumbersAndMarksReady()
    {
        var id = await AddDocumentAsync();
        var service = CreateService(new FakePdf(LongText, LongText + " Seite zwei."), []);

        await service.IngestAsync(id, CancellationToken.None);

        var doc = await LoadAsync(id);
        Assert.Equal(DocumentStatus.Ready, doc.Status);
        Assert.Equal(2, doc.PageCount);
        Assert.Equal(0, doc.OcrPageCount);
        Assert.Equal(2, doc.ChunkCount);
        Assert.Equal(new[] { 1, 2 }, _vectors.Records.Select(r => r.Payload.PageNumber));
        Assert.All(_vectors.Records, r => Assert.Equal("handbuch.pdf", r.Payload.FileName));
        Assert.Equal(3, _vectors.EnsuredSize);
        Assert.All(_embeddings.Kinds, k => Assert.Equal(EmbeddingKind.Document, k));
    }

    [Fact]
    public async Task IngestAsync_TakesThePublicationDateFromThePdf_UnlessOneWasSetByHand()
    {
        var fromPdf = await AddDocumentAsync();
        var byHand = await AddDocumentAsync(new DateOnly(2015, 6, 1));
        var pdf = new FakePdf(LongText) { CreationDate = new DateOnly(2023, 5, 4) };
        var service = CreateService(pdf, []);

        await service.IngestAsync(fromPdf, CancellationToken.None);
        await service.IngestAsync(byHand, CancellationToken.None);

        Assert.Equal(new DateOnly(2023, 5, 4), (await LoadAsync(fromPdf)).PublishedOn);
        Assert.Equal(new DateOnly(2015, 6, 1), (await LoadAsync(byHand)).PublishedOn);
    }

    [Fact]
    public async Task IngestAsync_Headings_SplitTopicsAndPrefixChunksWithTitleAndHeading()
    {
        var id = await AddDocumentAsync();
        const string page1 = "Gartenhaus Fjordblick 2 – Aufbauanleitung\n1. Lieferumfang\n" + LongText + "\n3. Wände und Dach";
        const string page2 = "Die Dachneigung beträgt 15 Grad, die Dachplatten werden von unten verschraubt.\n"
            + "4. Pflege und Garantie\nAuf das Holz gibt es 10 Jahre Garantie, auf Beschläge 2 Jahre.";
        var service = CreateService(new FakePdf(page1, page2), []);

        await service.IngestAsync(id, CancellationToken.None);

        var texts = _vectors.Records.Select(r => r.Payload.Text).ToList();
        Assert.Equal(3, texts.Count);
        Assert.StartsWith("Gartenhaus Fjordblick 2 – Aufbauanleitung › 1. Lieferumfang\n", texts[0], StringComparison.Ordinal);
        Assert.StartsWith("Gartenhaus Fjordblick 2 – Aufbauanleitung › 3. Wände und Dach\n", texts[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Garantie", texts[1], StringComparison.Ordinal);
        Assert.StartsWith("Gartenhaus Fjordblick 2 – Aufbauanleitung › 4. Pflege und Garantie\n", texts[2], StringComparison.Ordinal);
        Assert.Equal(texts, _embeddings.Inputs);
        Assert.Equal(new[] { 1, 2, 2 }, _vectors.Records.Select(r => r.Payload.PageNumber));
    }

    [Fact]
    public async Task IngestAsync_ContentsPage_IsNotIndexedAsContent()
    {
        var id = await AddDocumentAsync();
        const string contents = "Rules of Play\nContents\nSetup ........ 2\nPlaying a Round ........ 2\nActions ........ 2\nScoring ........ 2";
        const string rules = "1. Setup\nEach player takes a harbour board, three coins and one goods cube of each colour.";
        var service = CreateService(new FakePdf(contents, rules), []);

        await service.IngestAsync(id, CancellationToken.None);

        Assert.DoesNotContain(_vectors.Records, r => r.Payload.Text.Contains("Scoring", StringComparison.Ordinal));
        Assert.Contains(_vectors.Records, r => r.Payload.PageNumber == 2 && r.Payload.Text.StartsWith("Rules of Play › 1. Setup", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IngestAsync_TwoColumnPage_KeepsEachColumnTogether()
    {
        var id = await AddDocumentAsync();
        const string page = """
            Aufbau: Legt den Spielplan in die Mitte.        Fraktionen: Es gibt die Silbermark,
            Mischt die Karten und legt sie bereit.          den Moorbund, die Glutwacht und die
            Jede Person nimmt drei Karten auf die Hand.     Nebelkrone. Erweiterungen bringen die
            Wer zuletzt eine Burg sah, beginnt das Spiel.   Salzfahrer und den Lichtorden dazu.
            Danach geht es reihum im Uhrzeigersinn.         Jede Fraktion hat ein eigenes Tableau.
            Ein Zug besteht aus genau zwei Aktionen.        Jedes Tableau zeigt die Sonderregel.
            """;
        var service = CreateService(new FakePdf(page), []);

        await service.IngestAsync(id, CancellationToken.None);

        var text = string.Join(' ', _vectors.Records.Select(r => r.Payload.Text));
        Assert.Contains("Nebelkrone. Erweiterungen bringen die Salzfahrer und den Lichtorden dazu.", text.ReplaceLineEndings(" "), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IngestAsync_ScannedPage_UsesFirstOcrEngineThatReturnsText()
    {
        var id = await AddDocumentAsync();
        var pdf = new FakePdf(LongText, "   ");
        var paddle = new FakeOcr("PaddleOCR", () => "");
        var tesseract = new FakeOcr("Tesseract", () => LongText);
        var service = CreateService(pdf, [paddle, tesseract]);

        await service.IngestAsync(id, CancellationToken.None);

        var doc = await LoadAsync(id);
        Assert.Equal(DocumentStatus.Ready, doc.Status);
        Assert.Equal(1, doc.OcrPageCount);
        Assert.Equal(new[] { 2 }, pdf.RenderedPages);
        Assert.Equal(1, paddle.Calls);
        Assert.Equal(1, tesseract.Calls);
        Assert.True(_vectors.Records.Single(r => r.Payload.PageNumber == 2).Payload.IsOcr);
    }

    [Fact]
    public async Task IngestAsync_OcrEngineThrows_FallsBackToNextEngine()
    {
        var id = await AddDocumentAsync();
        var broken = new FakeOcr("PaddleOCR", () => throw new HttpRequestException("sidecar down"));
        var tesseract = new FakeOcr("Tesseract", () => LongText);
        var service = CreateService(new FakePdf(""), [broken, tesseract]);

        await service.IngestAsync(id, CancellationToken.None);

        Assert.Equal(DocumentStatus.Ready, (await LoadAsync(id)).Status);
        Assert.Equal(1, tesseract.Calls);
    }

    [Fact]
    public async Task IngestAsync_NoTextAtAll_MarksFailedWithReason()
    {
        var id = await AddDocumentAsync();
        var service = CreateService(new FakePdf("", " "), []);

        await service.IngestAsync(id, CancellationToken.None);

        var doc = await LoadAsync(id);
        Assert.Equal(DocumentStatus.Failed, doc.Status);
        Assert.Contains("OCR", doc.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IngestAsync_EmbeddingFails_MarksFailed()
    {
        var id = await AddDocumentAsync();
        _embeddings.Fail = true;
        var service = CreateService(new FakePdf(LongText), []);

        await service.IngestAsync(id, CancellationToken.None);

        var doc = await LoadAsync(id);
        Assert.Equal(DocumentStatus.Failed, doc.Status);
        Assert.Equal("ollama down", doc.Error);
    }

    [Fact]
    public async Task IngestAsync_RunTwice_ReplacesPreviousVectors()
    {
        var id = await AddDocumentAsync();
        var service = CreateService(new FakePdf(LongText), []);

        await service.IngestAsync(id, CancellationToken.None);
        await service.IngestAsync(id, CancellationToken.None);

        Assert.Single(_vectors.Records);
        Assert.Equal(new[] { id, id }, _vectors.DeletedDocuments);
    }

    [Fact]
    public async Task IngestAsync_UnknownDocument_DoesNothing()
    {
        var service = CreateService(new FakePdf(LongText), []);

        await service.IngestAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Empty(_vectors.Records);
    }

    private IngestionService CreateService(FakePdf pdf, IOcrEngine[] ocr) =>
        new(
            _db,
            new FakeFileStore(),
            pdf,
            ocr,
            _embeddings,
            _vectors,
            Microsoft.Extensions.Options.Options.Create(new RagOptions { ChunkSize = 500, ChunkOverlap = 50 }),
            TimeProvider.System,
            NullLogger<IngestionService>.Instance);

    private async Task<Guid> AddDocumentAsync(DateOnly? publishedOn = null)
    {
        await using var db = _db.Create();
        var doc = new Document { FileName = "handbuch.pdf", StoragePath = "x.pdf", Sha256 = Guid.NewGuid().ToString("N"), PublishedOn = publishedOn };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();
        return doc.Id;
    }

    private async Task<Document> LoadAsync(Guid id)
    {
        await using var db = _db.Create();
        return await db.Documents.FindAsync(id) ?? throw new InvalidOperationException("missing");
    }

    public void Dispose() => _db.Dispose();
}
