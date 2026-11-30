using Microsoft.EntityFrameworkCore;
using Ragnarok.Domain;

namespace Ragnarok.Application.Abstractions;

/// <summary>Streams a chat completion from a locally hosted language model.</summary>
public interface IChatModel
{
    IAsyncEnumerable<string> StreamAsync(IReadOnlyList<PromptMessage> messages, CancellationToken ct);
}

/// <summary>Turns text into a dense vector for semantic search.</summary>
public interface IEmbeddingModel
{
    Task<float[]> EmbedAsync(string text, CancellationToken ct);
}

/// <summary>Stores chunk vectors and finds the most similar ones for a query vector.</summary>
public interface IVectorStore
{
    Task EnsureCollectionAsync(int vectorSize, CancellationToken ct);

    Task UpsertAsync(IReadOnlyList<VectorRecord> records, CancellationToken ct);

    Task<IReadOnlyList<SearchHit>> SearchAsync(float[] queryVector, int topK, float minScore, CancellationToken ct);

    Task DeleteByDocumentAsync(Guid documentId, CancellationToken ct);
}

/// <summary>Reads text and renders page images from PDF files.</summary>
public interface IPdfTextExtractor
{
    /// <summary>Returns the embedded text of every page, in page order.</summary>
    Task<IReadOnlyList<string>> ExtractPagesAsync(string pdfPath, CancellationToken ct);

    /// <summary>Renders one page (1-based) to a PNG file and returns its path. The caller deletes it.</summary>
    Task<string> RenderPageAsync(string pdfPath, int pageNumber, CancellationToken ct);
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
