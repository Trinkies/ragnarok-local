using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ragnarok.Application.Abstractions;
using Ragnarok.Domain;

namespace Ragnarok.Application.Ingestion;

public sealed record DocumentDto(
    Guid Id,
    string FileName,
    long SizeBytes,
    DocumentStatus Status,
    int PageCount,
    int OcrPageCount,
    int ChunkCount,
    string? Error,
    DateTime UploadedAtUtc,
    DateTime? ProcessedAtUtc,
    Guid? LibraryId = null,
    DocumentPriority Priority = DocumentPriority.Normal,
    DateOnly? PublishedOn = null);

public enum UploadOutcome
{
    Queued,
    Duplicate,
    NotAPdf,
    UnknownLibrary,
}

public sealed record UploadResult(UploadOutcome Outcome, Guid? DocumentId, string Message);

/// <summary>Use cases of the admin area: upload, list, re-ingest and delete documents.</summary>
public sealed class DocumentService(
    IAppDbContextFactory dbFactory,
    IDocumentFileStore fileStore,
    IIngestionQueue queue,
    IVectorStore vectorStore,
    ILogger<DocumentService> logger)
{
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();

    public Task<IReadOnlyList<DocumentDto>> ListAsync(CancellationToken ct) => ListAsync(libraryId: null, ct);

    /// <param name="libraryId">Only documents of this library; null lists all.</param>
    public async Task<IReadOnlyList<DocumentDto>> ListAsync(Guid? libraryId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.Documents
            .AsNoTracking()
            .Where(d => libraryId == null || d.LibraryId == libraryId)
            .OrderByDescending(d => d.UploadedAtUtc)
            .Select(d => new DocumentDto(
                d.Id, d.FileName, d.SizeBytes, d.Status, d.PageCount, d.OcrPageCount,
                d.ChunkCount, d.Error, d.UploadedAtUtc, d.ProcessedAtUtc, d.LibraryId, d.Priority, d.PublishedOn))
            .ToListAsync(ct);
    }

    public Task<UploadResult> UploadAsync(string fileName, Stream content, CancellationToken ct) =>
        UploadAsync(fileName, content, libraryId: null, ct);

    /// <param name="libraryId">Library to put the new document in; null for none.</param>
    public async Task<UploadResult> UploadAsync(string fileName, Stream content, Guid? libraryId, CancellationToken ct)
    {
        var safeName = Path.GetFileName(fileName);
        if (!await LooksLikePdfAsync(content, ct))
        {
            return new UploadResult(UploadOutcome.NotAPdf, null, $"{safeName} ist keine PDF-Datei.");
        }

        await using var db = await dbFactory.CreateAsync(ct);
        if (libraryId is not null && !await db.Libraries.AnyAsync(l => l.Id == libraryId, ct))
        {
            return new UploadResult(UploadOutcome.UnknownLibrary, null, "Die gewählte Sammlung gibt es nicht.");
        }

        var stored = await fileStore.SaveAsync(safeName, content, ct);

        var duplicate = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Sha256 == stored.Sha256, ct);
        if (duplicate is not null)
        {
            fileStore.Delete(stored.StoragePath);
            return new UploadResult(UploadOutcome.Duplicate, duplicate.Id, $"{safeName} ist bereits als {duplicate.FileName} vorhanden.");
        }

        var document = new Document
        {
            FileName = safeName,
            StoragePath = stored.StoragePath,
            Sha256 = stored.Sha256,
            SizeBytes = stored.SizeBytes,
            LibraryId = libraryId,
        };
        db.Documents.Add(document);
        await db.SaveChangesAsync(ct);

        await queue.EnqueueAsync(document.Id, ct);
        return new UploadResult(UploadOutcome.Queued, document.Id, $"{safeName} wird verarbeitet.");
    }

    public async Task ReingestAsync(Guid documentId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
        {
            return;
        }

        document.Status = DocumentStatus.Queued;
        document.Error = null;
        await db.SaveChangesAsync(ct);
        await queue.EnqueueAsync(documentId, ct);
    }

    /// <summary>
    /// Moves a document into a library (or out of all with null). Only the database changes:
    /// the search filters by the library's document ids, so no re-embedding is needed.
    /// </summary>
    public async Task<bool> AssignLibraryAsync(Guid documentId, Guid? libraryId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null || (libraryId is not null && !await db.Libraries.AnyAsync(l => l.Id == libraryId, ct)))
        {
            return false;
        }

        document.LibraryId = libraryId;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Sets how answers weigh the document. Like the library, only the database changes: no re-embedding.
    /// Returns false if the document does not exist or the value is not a defined priority.
    /// </summary>
    public async Task<bool> SetPriorityAsync(Guid documentId, DocumentPriority priority, CancellationToken ct)
    {
        if (!Enum.IsDefined(priority))
        {
            return false;
        }

        await using var db = await dbFactory.CreateAsync(ct);
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
        {
            return false;
        }

        document.Priority = priority;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Sets when the document was published (null: unknown; the next ingestion reads the PDF metadata again).
    /// Only the database changes: no re-embedding. False if the document does not exist or the date lies in the future.
    /// </summary>
    public async Task<bool> SetPublishedOnAsync(Guid documentId, DateOnly? publishedOn, DateOnly today, CancellationToken ct)
    {
        if (publishedOn > today)
        {
            return false;
        }

        await using var db = await dbFactory.CreateAsync(ct);
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
        {
            return false;
        }

        document.PublishedOn = publishedOn;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task DeleteAsync(Guid documentId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
        {
            return;
        }

        await vectorStore.DeleteByDocumentAsync(documentId, ct);
        fileStore.Delete(document.StoragePath);
        db.Documents.Remove(document);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Deleted document {FileName}", document.FileName);
    }

    /// <summary>
    /// Called at startup. If the vector collection for the current embedding profile is missing
    /// (new model or new prefixes), every processed document is queued again and old collections are dropped.
    /// Returns the number of re-queued documents. The caller's worker picks them up.
    /// </summary>
    public async Task<int> ReindexIfEmbeddingProfileChangedAsync(CancellationToken ct)
    {
        if (await vectorStore.CollectionExistsAsync(ct))
        {
            return 0;
        }

        await using var db = await dbFactory.CreateAsync(ct);
        var processed = await db.Documents
            .Where(d => d.Status == DocumentStatus.Ready || d.Status == DocumentStatus.Failed)
            .ToListAsync(ct);

        foreach (var document in processed)
        {
            document.Status = DocumentStatus.Queued;
            document.Error = null;
        }

        await db.SaveChangesAsync(ct);
        await vectorStore.DeleteStaleCollectionsAsync(ct);

        if (processed.Count > 0)
        {
            logger.LogInformation(
                "Embedding profile changed: re-indexing {Count} document(s) with the new model/prefixes", processed.Count);
        }

        return processed.Count;
    }

    private static async Task<bool> LooksLikePdfAsync(Stream content, CancellationToken ct)
    {
        if (!content.CanSeek)
        {
            throw new ArgumentException("Upload stream must be seekable.", nameof(content));
        }

        var header = new byte[PdfMagic.Length];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        content.Position = 0;
        return read == header.Length && header.AsSpan().SequenceEqual(PdfMagic);
    }
}
