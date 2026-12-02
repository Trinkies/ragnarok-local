namespace Ragnarok.Domain;

/// <summary>A PDF uploaded through the admin area and its ingestion state.</summary>
public sealed class Document
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string FileName { get; set; }

    /// <summary>Path of the stored PDF, relative to the configured data directory.</summary>
    public required string StoragePath { get; set; }

    public required string Sha256 { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>The library ("Sammlung") the document belongs to; null if it belongs to none.</summary>
    public Guid? LibraryId { get; set; }

    public DocumentStatus Status { get; set; } = DocumentStatus.Queued;

    public int PageCount { get; set; }

    public int OcrPageCount { get; set; }

    public int ChunkCount { get; set; }

    public string? Error { get; set; }

    /// <summary>UTC. Stored as <see cref="DateTime"/> because SQLite cannot order by DateTimeOffset.</summary>
    public DateTime UploadedAtUtc { get; init; } = DateTime.UtcNow;

    public DateTime? ProcessedAtUtc { get; set; }

    public void MarkProcessing()
    {
        Status = DocumentStatus.Processing;
        Error = null;
    }

    public void MarkReady(int pageCount, int ocrPageCount, int chunkCount, DateTime nowUtc)
    {
        Status = DocumentStatus.Ready;
        PageCount = pageCount;
        OcrPageCount = ocrPageCount;
        ChunkCount = chunkCount;
        ProcessedAtUtc = nowUtc;
        Error = null;
    }

    public void MarkFailed(string error, DateTime nowUtc)
    {
        Status = DocumentStatus.Failed;
        Error = error.Length > 2000 ? error[..2000] : error;
        ProcessedAtUtc = nowUtc;
    }
}

public enum DocumentStatus
{
    Queued = 0,
    Processing = 1,
    Ready = 2,
    Failed = 3,
}
