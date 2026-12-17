using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Libraries;
using Ragnarok.Application.Options;
using Ragnarok.Domain;
using Ragnarok.Infrastructure.Ingestion;
using Ragnarok.Infrastructure.Persistence;

namespace Ragnarok.UnitTests;

public sealed class LibraryTests : IDisposable
{
    private static readonly byte[] Pdf = "%PDF-1.7 test"u8.ToArray();

    private readonly InMemoryDb _db = new();
    private readonly FakeVectorStore _vectors = new();
    private readonly FakeEmbeddings _embeddings = new();
    private readonly FakeChatModel _model = new("Antwort");
    private readonly FakeFileStore _files = new();

    [Theory]
    [InlineData("  Die   Siedler  ", "Die Siedler")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void NormalizeName_TrimsAndCollapsesWhitespace(string input, string? expected) =>
        Assert.Equal(expected, Library.NormalizeName(input));

    [Fact]
    public void NormalizeName_TooLong_IsInvalid() =>
        Assert.Null(Library.NormalizeName(new string('x', Library.MaxNameLength + 1)));

    [Fact]
    public async Task Create_DuplicateNameIgnoringCase_IsRejected()
    {
        var service = Libraries();

        var first = await service.CreateAsync("Gartenhaus", CancellationToken.None);
        var second = await service.CreateAsync("gartenhaus", CancellationToken.None);
        var invalid = await service.CreateAsync(" ", CancellationToken.None);

        Assert.Equal(LibraryOutcome.Created, first.Outcome);
        Assert.Equal(LibraryOutcome.Duplicate, second.Outcome);
        Assert.Equal(LibraryOutcome.InvalidName, invalid.Outcome);
        Assert.Single(await service.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task List_CountsDocumentsAndSortsByName()
    {
        var zug = await CreateLibraryAsync("Zug um Zug");
        await CreateLibraryAsync("Ärger");
        await AddDocumentAsync(zug);
        await AddDocumentAsync(zug);
        await AddDocumentAsync(null);

        var list = await Libraries().ListAsync(CancellationToken.None);

        Assert.Equal(new[] { "Ärger", "Zug um Zug" }, list.Select(l => l.Name));
        Assert.Equal(new[] { 0, 2 }, list.Select(l => l.DocumentCount));
    }

    [Fact]
    public async Task Delete_WithDocuments_IsRefused_EmptyLibraryIsDeletedAndSessionsSearchAll()
    {
        var full = await CreateLibraryAsync("Voll");
        var empty = await CreateLibraryAsync("Leer");
        await AddDocumentAsync(full);
        var sessionId = await Sessions().CreateAsync(empty, CancellationToken.None);

        var refused = await Libraries().DeleteAsync(full, CancellationToken.None);
        var deleted = await Libraries().DeleteAsync(empty, CancellationToken.None);
        var missing = await Libraries().DeleteAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(LibraryOutcome.NotEmpty, refused.Outcome);
        Assert.Equal(LibraryOutcome.Deleted, deleted.Outcome);
        Assert.Equal(LibraryOutcome.NotFound, missing.Outcome);
        Assert.Null((await Sessions().GetAsync(sessionId, CancellationToken.None))!.LibraryId);
    }

    [Fact]
    public async Task Upload_IntoLibrary_StoresLibrary_UnknownLibraryIsRejected()
    {
        var library = await CreateLibraryAsync("Spiel");
        var service = Documents();

        var ok = await service.UploadAsync("regeln.pdf", new MemoryStream(Pdf), library, CancellationToken.None);
        var unknown = await service.UploadAsync("andere.pdf", new MemoryStream(Pdf), Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(UploadOutcome.Queued, ok.Outcome);
        Assert.Equal(UploadOutcome.UnknownLibrary, unknown.Outcome);
        Assert.Equal(new[] { "regeln.pdf" }, _files.Saved);
        var listed = Assert.Single(await service.ListAsync(library, CancellationToken.None));
        Assert.Equal(library, listed.LibraryId);
    }

    [Fact]
    public async Task AssignLibrary_MovesDocument_WithoutTouchingVectors()
    {
        var library = await CreateLibraryAsync("Spiel");
        var documentId = await AddDocumentAsync(null);
        var service = Documents();

        Assert.True(await service.AssignLibraryAsync(documentId, library, CancellationToken.None));
        Assert.False(await service.AssignLibraryAsync(documentId, Guid.NewGuid(), CancellationToken.None));
        Assert.False(await service.AssignLibraryAsync(Guid.NewGuid(), library, CancellationToken.None));

        Assert.Equal(documentId, Assert.Single(await service.ListAsync(library, CancellationToken.None)).Id);
        Assert.Empty(_vectors.DeletedDocuments);
        Assert.True(await service.AssignLibraryAsync(documentId, null, CancellationToken.None));
        Assert.Empty(await service.ListAsync(library, CancellationToken.None));
    }

    [Fact]
    public async Task Glossary_IsNormalizedListedAndRemovable_UnknownLibraryRejected()
    {
        var library = await CreateLibraryAsync("HoMM");

        var set = await Libraries().SetGlossaryAsync(library, " Rampart =Schutzwall\r\n\nCove, Buchten\nnur ein Begriff ", CancellationToken.None);
        var listed = Assert.Single(await Libraries().ListAsync(CancellationToken.None)).Glossary;
        var unknown = await Libraries().SetGlossaryAsync(Guid.NewGuid(), "a = b", CancellationToken.None);
        var tooLong = await Libraries().SetGlossaryAsync(library, string.Concat(Enumerable.Repeat("Begriff = Wort\n", 400)), CancellationToken.None);
        await Libraries().SetGlossaryAsync(library, "  ", CancellationToken.None);

        Assert.Equal(LibraryOutcome.Updated, set.Outcome);
        Assert.Equal("Rampart = Schutzwall\nCove = Buchten", listed);
        Assert.Equal(LibraryOutcome.NotFound, unknown.Outcome);
        Assert.Equal(LibraryOutcome.TooLong, tooLong.Outcome);
        Assert.Null(Assert.Single(await Libraries().ListAsync(CancellationToken.None)).Glossary);
    }

    [Fact]
    public async Task Ask_InLibraryWithGlossary_SearchesBothNames_AndTellsTheModel()
    {
        // Real case: "Rampart", "Cove", "Conflux" (English edition) against German booklets (Schutzwall, Buchten, Konflux).
        var library = await CreateLibraryAsync("HoMM");
        await Libraries().SetGlossaryAsync(library, "Rampart = Schutzwall\nCove = Buchten\nInferno = Inferno-Erweiterung", CancellationToken.None);
        _vectors.Hits = [Hit(await AddDocumentAsync(library), "Schutzwall-Erweiterung", 0.9f)];
        var sessionId = await Sessions().CreateAsync(library, CancellationToken.None);

        await AskAsync(sessionId, "Was ist die Rampart-Fraktion?");

        Assert.Equal("Was ist die Rampart-Fraktion? (Schutzwall)", _embeddings.Inputs[^1]);
        Assert.Contains("- Rampart = Schutzwall", _model.LastPrompt![0].Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Buchten", _model.LastPrompt![0].Content, StringComparison.Ordinal);
        Assert.Equal("Was ist die Rampart-Fraktion?", _model.LastPrompt![^1].Content);
    }

    [Fact]
    public async Task Ask_InLibraryConversation_SearchesOnlyItsDocuments()
    {
        var library = await CreateLibraryAsync("Gartenhaus");
        var inLibrary = await AddDocumentAsync(library);
        var outside = await AddDocumentAsync(null);
        _vectors.Hits = [Hit(outside, "Garantie 24 Monate.", 0.9f), Hit(inLibrary, "Garantie 5 Jahre auf das Holz.", 0.8f)];
        var sessionId = await Sessions().CreateAsync(library, CancellationToken.None);

        var events = await AskAsync(sessionId, "Wie lange gilt die Garantie?");

        Assert.Equal(new[] { inLibrary }, _vectors.LastDocumentFilter);
        var sources = Assert.IsType<SourcesFound>(events[0]).Sources;
        Assert.Equal(inLibrary, Assert.Single(sources).DocumentId);
    }

    [Fact]
    public async Task Ask_WithoutLibrary_SearchesAllDocuments()
    {
        _vectors.Hits = [Hit(Guid.NewGuid(), "Text", 0.9f)];
        var sessionId = await Sessions().CreateAsync(CancellationToken.None);

        await AskAsync(sessionId, "Frage");

        Assert.Equal(1, _vectors.Searches);
        Assert.Null(_vectors.LastDocumentFilter);
    }

    [Fact]
    public async Task Ask_InEmptyLibrary_DoesNotSearchAndSendsNoSources()
    {
        var library = await CreateLibraryAsync("Leer");
        _vectors.Hits = [Hit(Guid.NewGuid(), "Text", 0.9f)];
        var sessionId = await Sessions().CreateAsync(library, CancellationToken.None);

        var events = await AskAsync(sessionId, "Frage");

        Assert.Equal(0, _vectors.Searches);
        Assert.Empty(Assert.IsType<SourcesFound>(events[0]).Sources);
    }

    [Fact]
    public async Task SetLibrary_ChangesScope_UnknownLibraryIsRejected()
    {
        var library = await CreateLibraryAsync("Spiel");
        var sessionId = await Sessions().CreateAsync(CancellationToken.None);

        Assert.True(await Sessions().SetLibraryAsync(sessionId, library, CancellationToken.None));
        Assert.False(await Sessions().SetLibraryAsync(sessionId, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(library, (await Sessions().GetAsync(sessionId, CancellationToken.None))!.LibraryId);
    }

    /// <summary>Databases of version 1 have no libraries; the upgrade adds them without losing data.</summary>
    [Fact]
    public async Task SchemaUpgrader_UpgradesVersion1Database_AndIsIdempotent()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE "Documents" ("Id" TEXT NOT NULL PRIMARY KEY, "FileName" TEXT NOT NULL, "StoragePath" TEXT NOT NULL,
                    "Sha256" TEXT NOT NULL, "SizeBytes" INTEGER NOT NULL, "Status" TEXT NOT NULL, "PageCount" INTEGER NOT NULL,
                    "OcrPageCount" INTEGER NOT NULL, "ChunkCount" INTEGER NOT NULL, "Error" TEXT NULL,
                    "UploadedAtUtc" TEXT NOT NULL, "ProcessedAtUtc" TEXT NULL);
                -- EF Core for SQLite stores GUIDs as upper-case text.
                CREATE TABLE "ChatSessions" ("Id" TEXT NOT NULL PRIMARY KEY, "Title" TEXT NOT NULL,
                    "CreatedAtUtc" TEXT NOT NULL, "UpdatedAtUtc" TEXT NOT NULL);
                INSERT INTO "Documents" VALUES ('8A6F3C1E-0000-0000-0000-000000000001', 'alt.pdf', 'x.pdf', 'abc', 1, 'Ready',
                    1, 0, 1, NULL, '2026-01-01 00:00:00', NULL);
                INSERT INTO "ChatSessions" VALUES ('8A6F3C1E-0000-0000-0000-000000000002', 'Alt', '2026-01-01 00:00:00', '2026-01-01 00:00:00');
                CREATE TABLE "ChatMessages" ("Id" TEXT NOT NULL PRIMARY KEY, "ChatSessionId" TEXT NOT NULL, "Role" TEXT NOT NULL,
                    "Content" TEXT NOT NULL, "SourcesJson" TEXT NULL, "CreatedAtUtc" TEXT NOT NULL);
                INSERT INTO "ChatMessages" VALUES ('8A6F3C1E-0000-0000-0000-000000000003', '8A6F3C1E-0000-0000-0000-000000000002',
                    'Assistant', 'Alte Antwort', NULL, '2026-01-01 00:00:00');
                """;
            await create.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);

        await SchemaUpgrader.UpgradeAsync(db, CancellationToken.None);
        await SchemaUpgrader.UpgradeAsync(db, CancellationToken.None);

        var library = new Library { Name = "Neu" };
        db.Libraries.Add(library);
        var document = await db.Documents.SingleAsync();
        document.LibraryId = library.Id;
        await db.SaveChangesAsync();
        Assert.Equal("alt.pdf", (await db.Documents.AsNoTracking().SingleAsync(d => d.LibraryId == library.Id)).FileName);
        var session = await db.ChatSessions.AsNoTracking().SingleAsync();
        Assert.Null(session.LibraryId);
        Assert.Equal(SearchMode.Hybrid, session.SearchMode); // version 3: existing conversations search combined
        var message = await db.ChatMessages.AsNoTracking().SingleAsync();
        Assert.Null(message.Rating); // version 4: feedback columns, existing answers unrated
        Assert.Equal(DocumentPriority.Normal, (await db.Documents.AsNoTracking().SingleAsync()).Priority); // version 5
        Assert.Null((await db.Libraries.AsNoTracking().SingleAsync()).Glossary); // version 6
        Assert.Null((await db.Documents.AsNoTracking().SingleAsync()).PublishedOn); // version 7
    }

    private LibraryService Libraries() => new(_db, TimeProvider.System);

    private ChatSessionService Sessions() => new(_db, TimeProvider.System);

    private DocumentService Documents() =>
        new(_db, _files, new ChannelIngestionQueue(), _vectors, NullLogger<DocumentService>.Instance);

    private async Task<Guid> CreateLibraryAsync(string name) =>
        (await Libraries().CreateAsync(name, CancellationToken.None)).LibraryId!.Value;

    private async Task<Guid> AddDocumentAsync(Guid? libraryId)
    {
        await using var db = _db.Create();
        var document = new Document
        {
            FileName = "d.pdf",
            StoragePath = Guid.NewGuid().ToString("N"),
            Sha256 = Guid.NewGuid().ToString("N"),
            LibraryId = libraryId,
            Status = DocumentStatus.Ready,
        };
        db.Documents.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    }

    private async Task<List<ChatEvent>> AskAsync(Guid sessionId, string question)
    {
        var service = new ChatService(
            _db,
            _embeddings,
            _vectors,
            _model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions()),
            TimeProvider.System,
            NullLogger<ChatService>.Instance);
        var events = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, question, CancellationToken.None))
        {
            events.Add(e);
        }

        return events;
    }

    private static SearchHit Hit(Guid documentId, string text, float score) =>
        new(new ChunkPayload(documentId, "d.pdf", 1, 0, text, IsOcr: false), score);

    public void Dispose() => _db.Dispose();
}
