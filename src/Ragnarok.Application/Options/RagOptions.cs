namespace Ragnarok.Application.Options;

/// <summary>Retrieval and chunking settings. Bound from the "Rag" configuration section.</summary>
public sealed class RagOptions
{
    public const string SectionName = "Rag";

    /// <summary>Maximum characters per chunk.</summary>
    public int ChunkSize { get; set; } = 1000;

    /// <summary>
    /// Everything that decides what is stored per chunk (boundaries, text, keyword vector);
    /// part of the embedding fingerprint, so a change re-indexes all documents.
    /// </summary>
    public string IndexProfile() =>
        $"sections-v{Ingestion.SectionSplitter.Version}/keywords-v{Ingestion.KeywordEncoder.Version}/toc-v{Ingestion.TableOfContents.Version}/columns-v{Ingestion.ColumnLayout.Version}/noise-v{Ingestion.PageNoise.Version}/{ChunkSize}/{ChunkOverlap}/{MinChunkLength}";

    /// <summary>Characters repeated between neighbouring chunks so sentences at the border are not lost.</summary>
    public int ChunkOverlap { get; set; } = 150;

    /// <summary>Chunks shorter than this are dropped (page numbers, footers, stray headings).</summary>
    public int MinChunkLength { get; set; } = 40;

    /// <summary>A page with less embedded text than this is treated as scanned and sent to OCR.</summary>
    public int OcrMinCharsPerPage { get; set; } = 40;

    /// <summary>How many chunks go into the prompt at most (the context budget may take fewer).</summary>
    public int TopK { get; set; } = 8;

    /// <summary>
    /// Most chunks from one document while other documents have relevant ones (0 = no limit). Keeps one long
    /// document from taking every slot of an overview question in a library of many booklets.
    /// </summary>
    public int MaxHitsPerDocument { get; set; } = 4;

    /// <summary>Cosine similarity below which a hit is ignored.</summary>
    public float MinScore { get; set; } = 0.35f;

    /// <summary>
    /// Keep only hits whose score is at most this far below the best hit (0 = off). An absolute threshold
    /// alone keeps off-topic chunks, because unrelated texts in the same language still score fairly high.
    /// </summary>
    public float MaxScoreGap { get; set; } = 0.1f;

    /// <summary>How many of the top keyword hits may come back after the relative cut-off (0 = keywords only re-order).</summary>
    public int KeywordRescue { get; set; } = 2;

    /// <summary>Upper bound for retrieved context plus history, in characters.</summary>
    public int MaxContextChars { get; set; } = 12000;

    /// <summary>How many previous messages of the conversation are sent to the model.</summary>
    public int HistoryMessages { get; set; } = 10;

    /// <summary>
    /// How many of the newest answers stay in the history sent to the model (all questions stay; -1 = all answers).
    /// Older answers are left out so a wrong answer is not repeated.
    /// </summary>
    public int HistoryAnswers { get; set; } = 1;

    /// <summary>
    /// How many of the best hits are joined with the neighbouring chunks of their section (0 = off), so a list
    /// that runs over several chunks reaches the model in one piece. See <see cref="Chat.SectionExpansion"/>.
    /// Three, because a list often runs over two pages (two sections): with two, the third hit, the second page,
    /// came as a single chunk and its later entries were missing.
    /// </summary>
    public int ExpandSections { get; set; } = 3;

    /// <summary>Longest text of a joined section, in characters.</summary>
    public int MaxSectionChars { get; set; } = 3000;

    /// <summary>
    /// How many candidates the reranker scores, when one is configured (Reranker:Url). More finds chunks the search
    /// ranked low, but each costs time on the CPU.
    /// </summary>
    public int RerankCandidates { get; set; } = 30;

    /// <summary>Reranker score (0–1) below which a candidate is ignored.</summary>
    public float RerankMinScore { get; set; } = 0.05f;

    /// <summary>
    /// When the question is written in another language than the documents found, translate the query with the
    /// chat model and search with both wordings (one extra, short call; only then).
    /// </summary>
    public bool TranslateQueries { get; set; } = true;

    /// <summary>Rewrite follow-up questions into standalone search queries with the chat model (one extra, short call).</summary>
    public bool RewriteFollowUps { get; set; } = true;
}
