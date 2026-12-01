using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Ingestion;
using Ragnarok.Domain;
using Ragnarok.Infrastructure.Ingestion;

namespace Ragnarok.UnitTests;

public class RelevanceFilterTests
{
    [Fact]
    public void Apply_KeepsHitsCloseToTheBest_SortedByScore()
    {
        var hits = new[] { Hit(0.60f), Hit(0.81f), Hit(0.74f), Hit(0.45f) };

        var kept = RelevanceFilter.Apply(hits, 0.1f);

        Assert.Equal(new[] { 0.81f, 0.74f }, kept.Select(h => h.Score));
    }

    [Fact]
    public void Apply_GapZero_KeepsEverything()
    {
        var hits = new[] { Hit(0.9f), Hit(0.1f) };

        Assert.Equal(2, RelevanceFilter.Apply(hits, 0f).Count);
    }

    [Fact]
    public void Apply_NoHits_ReturnsEmpty()
    {
        Assert.Empty(RelevanceFilter.Apply([], 0.1f));
    }

    private static SearchHit Hit(float score) =>
        new(new ChunkPayload(Guid.NewGuid(), "a.pdf", 1, 0, "text", false), score);
}

public sealed class ReindexTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeVectorStore _vectors = new();
    private readonly ChannelIngestionQueue _queue = new();

    [Fact]
    public async Task Reindex_CollectionExists_DoesNothing()
    {
        await AddAsync(DocumentStatus.Ready);

        var count = await CreateService().ReindexIfEmbeddingProfileChangedAsync(CancellationToken.None);

        Assert.Equal(0, count);
        Assert.Equal(0, _vectors.StaleCollectionDeletes);
    }

    [Fact]
    public async Task Reindex_NewEmbeddingProfile_QueuesProcessedDocumentsAndDropsOldCollections()
    {
        _vectors.CollectionExists = false;
        var ready = await AddAsync(DocumentStatus.Ready);
        var failed = await AddAsync(DocumentStatus.Failed);
        var processing = await AddAsync(DocumentStatus.Processing);

        var count = await CreateService().ReindexIfEmbeddingProfileChangedAsync(CancellationToken.None);

        Assert.Equal(2, count);
        Assert.Equal(1, _vectors.StaleCollectionDeletes);
        await using var db = _db.Create();
        Assert.Equal(DocumentStatus.Queued, (await db.Documents.FindAsync(ready))!.Status);
        Assert.Equal(DocumentStatus.Queued, (await db.Documents.FindAsync(failed))!.Status);
        Assert.Equal(DocumentStatus.Processing, (await db.Documents.FindAsync(processing))!.Status);
    }

    private DocumentService CreateService() =>
        new(_db, new FakeFileStore(), _queue, _vectors, NullLogger<DocumentService>.Instance);

    private async Task<Guid> AddAsync(DocumentStatus status)
    {
        await using var db = _db.Create();
        var doc = new Document { FileName = "a.pdf", StoragePath = "a.pdf", Sha256 = Guid.NewGuid().ToString("N"), Status = status };
        db.Documents.Add(doc);
        await db.SaveChangesAsync();
        return doc.Id;
    }

    public void Dispose() => _db.Dispose();
}
