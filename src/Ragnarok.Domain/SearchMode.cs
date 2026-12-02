namespace Ragnarok.Domain;

/// <summary>How a conversation searches the documents.</summary>
public enum SearchMode
{
    /// <summary>Meaning and keywords combined (default): semantic relevance, exact terms move up.</summary>
    Hybrid,

    /// <summary>Only by meaning (embeddings): finds paraphrases, but misses rare exact terms more easily.</summary>
    Semantic,

    /// <summary>Only by keywords: exact terms such as card names or rule numbers; no topic cut-off.</summary>
    Keyword,
}
