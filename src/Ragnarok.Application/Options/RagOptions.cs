namespace Ragnarok.Application.Options;

/// <summary>Retrieval and chunking settings. Bound from the "Rag" configuration section.</summary>
public sealed class RagOptions
{
    public const string SectionName = "Rag";

    /// <summary>Maximum characters per chunk.</summary>
    public int ChunkSize { get; set; } = 1000;

    /// <summary>Characters repeated between neighbouring chunks so sentences at the border are not lost.</summary>
    /// <summary>Everything that decides chunk boundaries and chunk text; part of the embedding fingerprint.</summary>
    public string ChunkingProfile() =>
        $"sections-v{Ingestion.SectionSplitter.Version}/{ChunkSize}/{ChunkOverlap}/{MinChunkLength}";

    public int ChunkOverlap { get; set; } = 150;

    /// <summary>Chunks shorter than this are dropped (page numbers, footers, stray headings).</summary>
    public int MinChunkLength { get; set; } = 40;

    /// <summary>A page with less embedded text than this is treated as scanned and sent to OCR.</summary>
    public int OcrMinCharsPerPage { get; set; } = 40;

    public int TopK { get; set; } = 6;

    /// <summary>Cosine similarity below which a hit is ignored.</summary>
    public float MinScore { get; set; } = 0.35f;

    /// <summary>
    /// Keep only hits whose score is at most this far below the best hit (0 = off). An absolute threshold
    /// alone keeps off-topic chunks, because unrelated texts in the same language still score fairly high.
    /// </summary>
    public float MaxScoreGap { get; set; } = 0.1f;

    /// <summary>Upper bound for retrieved context plus history, in characters.</summary>
    public int MaxContextChars { get; set; } = 12000;

    /// <summary>How many previous messages of the conversation are sent to the model.</summary>
    public int HistoryMessages { get; set; } = 10;
}
