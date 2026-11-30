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
    DateTime? ProcessedAtUtc);

public enum UploadOutcome
{
    Queued,
    Duplicate,
    NotAPdf,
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

    public async Task<IReadOnlyList<DocumentDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.Documents
            .AsNoTracking()
            .OrderByDescending(d => d.UploadedAtUtc)
            .Select(d => new DocumentDto(
                d.Id, d.FileName, d.SizeBytes, d.Status, d.PageCount, d.OcrPageCount,
                d.ChunkCount, d.Error, d.UploadedAtUtc, d.ProcessedAtUtc))
            .ToListAsync(ct);
    }

    public async Task<UploadResult> UploadAsync(string fileName, Stream content, CancellationToken ct)
    {
        var safeName = Path.GetFileName(fileName);
        if (!await LooksLikePdfAsync(content, ct))
        {
            return new UploadResult(UploadOutcome.NotAPdf, null, $"{safeName} ist keine PDF-Datei.");
        }

        var stored = await fileStore.SaveAsync(safeName, content, ct);

        await using var db = await dbFactory.CreateAsync(ct);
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
