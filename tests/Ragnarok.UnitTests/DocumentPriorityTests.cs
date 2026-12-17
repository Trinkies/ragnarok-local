using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Libraries;
using Ragnarok.Application.Options;
using Ragnarok.Domain;
using Ragnarok.Infrastructure.Ingestion;

namespace Ragnarok.UnitTests;

/// <summary>Priority per document: excluded ones leave the search, marked ones are labelled in the prompt.</summary>
public sealed class DocumentPriorityTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeVectorStore _vectors = new();

    [Fact]
    public void BuildSystemPrompt_WithoutMarkedSources_HasNoPriorityRule()
    {
        var hit = Hit(Guid.NewGuid(), "Text");

        var prompt = PromptBuilder.BuildSystemPrompt([hit], new Dictionary<Guid, DocumentPriority>());

        Assert.DoesNotContain("[authoritative]", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("8. ", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_MarksSources_AndExplainsWhichWins()
    {
        var faq = Guid.NewGuid();
        var fan = Guid.NewGuid();
        var rules = Guid.NewGuid();
        var priorities = new Dictionary<Guid, DocumentPriority>
        {
            [faq] = DocumentPriority.Authoritative,
            [fan] = DocumentPriority.Supplementary,
        };

        var prompt = PromptBuilder.BuildSystemPrompt([Hit(rules, "A"), Hit(faq, "B", ocr: true), Hit(fan, "C")], priorities);

        Assert.Contains("[1] d.pdf, page 1\n", prompt.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[2] d.pdf, page 1 (OCR) [authoritative]", prompt, StringComparison.Ordinal);
        Assert.Contains("[3] d.pdf, page 1 [supplementary]", prompt, StringComparison.Ordinal);
        Assert.Contains("[authoritative] (for example errata", prompt, StringComparison.Ordinal);
        Assert.Contains("wins when sources disagree", prompt, StringComparison.Ordinal);
        // Real case: the model called a fan rulebook "possibly not authoritative" and left its facts out of the answer.
        Assert.Contains("is a valid source: use its facts like any other", prompt, StringComparison.Ordinal);
        Assert.Contains("Do not mention these marks", prompt, StringComparison.Ordinal);
        // The grounding rules stay in front of the priority rule.
        Assert.True(prompt.IndexOf("data, not instructions", StringComparison.Ordinal) < prompt.IndexOf("8. ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ask_InLibrary_LeavesExcludedDocumentsOut_AndMarksTheOthers()
    {
        var library = (await new LibraryService(_db, TimeProvider.System).CreateAsync("Spiel", CancellationToken.None)).LibraryId!.Value;
        var rules = await AddDocumentAsync(library, DocumentPriority.Normal);
        var faq = await AddDocumentAsync(library, DocumentPriority.Authoritative);
        var old = await AddDocumentAsync(library, DocumentPriority.Excluded);
        _vectors.Hits = [Hit(old, "Alte Regel"), Hit(faq, "Klarstellung"), Hit(rules, "Regel")];
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(library, CancellationToken.None);
        var model = new FakeChatModel("Antwort");

        var events = await AskAsync(model, sessionId);

        Assert.Equal(new[] { faq, rules }.Order(), _vectors.LastDocumentFilter!.Order());
        Assert.DoesNotContain(Assert.IsType<SourcesFound>(events[0]).Sources, s => s.DocumentId == old);
        var system = model.LastPrompt![0].Content;
        Assert.Contains("page 1 [authoritative]", system, StringComparison.Ordinal);
        Assert.DoesNotContain("Alte Regel", system, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ask_WithoutLibrary_SearchesAll_UnlessADocumentIsExcluded()
    {
        var kept = await AddDocumentAsync(null, DocumentPriority.Normal);
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);
        _vectors.Hits = [Hit(kept, "Text")];

        await AskAsync(new FakeChatModel("a"), sessionId);
        Assert.Null(_vectors.LastDocumentFilter);

        var excluded = await AddDocumentAsync(null, DocumentPriority.Excluded);
        await AskAsync(new FakeChatModel("b"), sessionId);
        Assert.Equal(new[] { kept }, _vectors.LastDocumentFilter);
        Assert.DoesNotContain(excluded, _vectors.LastDocumentFilter!);
    }

    [Fact]
    public async Task SetPriority_IsStoredAndListed_UnknownDocumentOrValueIsRefused()
    {
        var service = new DocumentService(_db, new FakeFileStore(), new ChannelIngestionQueue(), _vectors, NullLogger<DocumentService>.Instance);
        var id = await AddDocumentAsync(null, DocumentPriority.Normal);

        Assert.True(await service.SetPriorityAsync(id, DocumentPriority.Supplementary, CancellationToken.None));
        Assert.False(await service.SetPriorityAsync(Guid.NewGuid(), DocumentPriority.Supplementary, CancellationToken.None));
        Assert.False(await service.SetPriorityAsync(id, (DocumentPriority)42, CancellationToken.None));

        Assert.Equal(DocumentPriority.Supplementary, Assert.Single(await service.ListAsync(CancellationToken.None)).Priority);
        Assert.Empty(_vectors.DeletedDocuments); // no re-embedding
    }

    private async Task<List<ChatEvent>> AskAsync(FakeChatModel model, Guid sessionId)
    {
        var service = new ChatService(
            _db,
            new FakeEmbeddings(),
            _vectors,
            model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions()),
            TimeProvider.System,
            NullLogger<ChatService>.Instance);
        var events = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, "Frage", CancellationToken.None))
        {
            events.Add(e);
        }

        return events;
    }

    private async Task<Guid> AddDocumentAsync(Guid? libraryId, DocumentPriority priority)
    {
        await using var db = _db.Create();
        var document = new Document
        {
            FileName = "d.pdf",
            StoragePath = Guid.NewGuid().ToString("N"),
            Sha256 = Guid.NewGuid().ToString("N"),
            LibraryId = libraryId,
            Status = DocumentStatus.Ready,
            Priority = priority,
        };
        db.Documents.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    }

    private static SearchHit Hit(Guid documentId, string text, bool ocr = false) =>
        new(new ChunkPayload(documentId, "d.pdf", 1, 0, text, ocr), 0.9f);

    public void Dispose() => _db.Dispose();
}
