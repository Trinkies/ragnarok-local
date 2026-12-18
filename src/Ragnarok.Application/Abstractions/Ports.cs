using Microsoft.EntityFrameworkCore;
using Ragnarok.Domain;

namespace Ragnarok.Application.Abstractions;

/// <summary>Streams a chat completion from a locally hosted language model.</summary>
public interface IChatModel
{
    IAsyncEnumerable<string> StreamAsync(IReadOnlyList<PromptMessage> messages, CancellationToken ct);
}

/// <summary>
/// Whether a text is a search query or a stored document chunk. Asymmetric embedding models
/// (e.g. nomic-embed-text) need different task prefixes for the two, otherwise topics blur together.
/// </summary>
public enum EmbeddingKind
{
    Query,
    Document,
}

/// <summary>Turns text into a dense vector for semantic search.</summary>
public interface IEmbeddingModel
{
    Task<float[]> EmbedAsync(string text, EmbeddingKind kind, CancellationToken ct);
}

/// <summary>
/// Cross-encoder that reads the query together with each passage and scores how well the passage answers it.
/// Slower than vector search but far more exact, so it only re-orders the candidates the search found.
/// </summary>
public interface IReranker
{
    /// <returns>One score per passage, in the order given, between 0 (unrelated) and 1 (answers the query).</returns>
    Task<IReadOnlyList<float>> ScoreAsync(string query, IReadOnlyList<string> passages, CancellationToken ct);
}

/// <summary>Stores chunk vectors and finds the most similar ones for a query vector.</summary>
public interface IVectorStore
{
    Task EnsureCollectionAsync(int vectorSize, CancellationToken ct);

    Task UpsertAsync(IReadOnlyList<VectorRecord> records, CancellationToken ct);

    /// <summary>
    /// Returns the most similar chunks. <paramref name="documentIds"/> restricts the search to these
    /// documents (a library); null searches everything.
    /// </summary>
    Task<IReadOnlyList<SearchHit>> SearchAsync(
        float[] queryVector, int topK, float minScore, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct);

    /// <summary>
    /// Lexical search over the keyword vectors (see <c>KeywordEncoder</c>). Scores are not comparable with
    /// cosine scores; only the order counts.
    /// </summary>
    Task<IReadOnlyList<SearchHit>> SearchKeywordsAsync(
        SparseVector query, int topK, IReadOnlyCollection<Guid>? documentIds, CancellationToken ct);

    Task DeleteByDocumentAsync(Guid documentId, CancellationToken ct);

    /// <summary>Stored chunks of one document by their chunk index, in any order; missing indices are left out.</summary>
    Task<IReadOnlyList<ChunkPayload>> GetChunksAsync(Guid documentId, IReadOnlyCollection<int> chunkIndices, CancellationToken ct);

    /// <summary>
    /// False when the collection for the current embedding profile does not exist yet, e.g. after the
    /// embedding model or its prefixes changed. Then every document has to be embedded again.
    /// </summary>
    Task<bool> CollectionExistsAsync(CancellationToken ct);

    /// <summary>Removes collections of earlier embedding profiles; their vectors cannot be compared with new ones.</summary>
    Task DeleteStaleCollectionsAsync(CancellationToken ct);
}

/// <summary>Reads text and renders page images from PDF files.</summary>
public interface IPdfTextExtractor
{
    /// <summary>Returns the embedded text of every page, in page order.</summary>
    Task<IReadOnlyList<string>> ExtractPagesAsync(string pdfPath, CancellationToken ct);

    /// <summary>Renders one page (1-based) to a PNG file and returns its path. The caller deletes it.</summary>
    Task<string> RenderPageAsync(string pdfPath, int pageNumber, CancellationToken ct);

    /// <summary>Creation date from the PDF metadata, or null if it has none or it cannot be read. Never throws for a bad date.</summary>
    Task<DateOnly?> ReadCreationDateAsync(string pdfPath, CancellationToken ct);
}

/// <summary>Recognises text in a rendered page image.</summary>
public interface IOcrEngine
{
    string Name { get; }

    Task<string> RecognizeAsync(string imagePath, CancellationToken ct);
}

/// <summary>Resolves a document's storage path to an absolute file path.</summary>
public interface IDocumentFileStore
{
    string GetAbsolutePath(string storagePath);

    Task<StoredFile> SaveAsync(string originalFileName, Stream content, CancellationToken ct);

    void Delete(string storagePath);
}

/// <summary>Hands documents to the background ingestion worker.</summary>
public interface IIngestionQueue
{
    ValueTask EnqueueAsync(Guid documentId, CancellationToken ct);
}

public interface IAppDbContext : IAsyncDisposable
{
    DbSet<Document> Documents { get; }

    DbSet<Library> Libraries { get; }

    DbSet<ChatSession> ChatSessions { get; }

    DbSet<ChatMessage> ChatMessages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Creates short-lived database contexts. Blazor Server circuits live long, so services
/// open one context per operation instead of holding a scoped one.
/// </summary>
public interface IAppDbContextFactory
{
    Task<IAppDbContext> CreateAsync(CancellationToken ct);
}
