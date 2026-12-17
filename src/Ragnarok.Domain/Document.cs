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

    /// <summary>Weight of the document when sources disagree; excluded documents are not searched.</summary>
    public DocumentPriority Priority { get; set; } = DocumentPriority.Normal;

    /// <summary>
    /// When this edition was published. When sources of equal standing disagree, the newer one wins
    /// (revised rules, errata, later expansions). Taken from the PDF metadata at ingestion if not set; null: unknown.
    /// </summary>
    public DateOnly? PublishedOn { get; set; }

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

/// <summary>
/// How an answer treats a document next to the others in its library. Changing it needs no re-embedding:
/// the search filters by document id and the prompt marks the sources.
/// </summary>
public enum DocumentPriority
{
    /// <summary>Kept, but left out of the search (e.g. an outdated edition).</summary>
    Excluded = 0,

    /// <summary>Explains, but yields when it disagrees with other sources (e.g. unofficial summaries).</summary>
    Supplementary = 1,

    Normal = 2,

    /// <summary>Wins when sources disagree (e.g. errata, FAQ, official clarifications).</summary>
    Authoritative = 3,
}
