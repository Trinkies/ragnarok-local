using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Options;
using Ragnarok.Domain;

namespace Ragnarok.Application.Ingestion;

/// <summary>
/// Turns one uploaded PDF into searchable vectors:
/// text per page (Poppler) → OCR fallback for scanned pages → chunking → embeddings → Qdrant.
/// Re-running it for the same document replaces the previous vectors.
/// </summary>
public sealed class IngestionService(
    IAppDbContextFactory dbFactory,
    IDocumentFileStore fileStore,
    IPdfTextExtractor pdf,
    IEnumerable<IOcrEngine> ocrEngines,
    IEmbeddingModel embeddings,
    IVectorStore vectorStore,
    IOptions<RagOptions> options,
    TimeProvider clock,
    ILogger<IngestionService> logger)
{
    private const int UpsertBatchSize = 64;
    private readonly RagOptions _options = options.Value;
    private readonly IReadOnlyList<IOcrEngine> _ocrEngines = ocrEngines.ToList();

    public async Task IngestAsync(Guid documentId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
        {
            logger.LogWarning("Document {DocumentId} no longer exists, skipping ingestion", documentId);
            return;
        }

        document.MarkProcessing();
        await db.SaveChangesAsync(ct);

        try
        {
            var result = await ProcessAsync(document, ct);
            document.MarkReady(result.PageCount, result.OcrPageCount, result.ChunkCount, clock.GetUtcNow().UtcDateTime);
            logger.LogInformation(
                "Ingested {FileName}: {Pages} pages ({OcrPages} via OCR), {Chunks} chunks",
                document.FileName, result.PageCount, result.OcrPageCount, result.ChunkCount);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ingestion of {FileName} failed", document.FileName);
            document.MarkFailed(ex.Message, clock.GetUtcNow().UtcDateTime);
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<IngestionResult> ProcessAsync(Document document, CancellationToken ct)
    {
        var path = fileStore.GetAbsolutePath(document.StoragePath);
        var pages = await pdf.ExtractPagesAsync(path, ct);

        // Idempotent re-ingestion: drop vectors from a previous run first.
        await vectorStore.DeleteByDocumentAsync(document.Id, ct);

        var batch = new List<VectorRecord>(UpsertBatchSize);
        var collectionReady = false;
        var chunkIndex = 0;
        var ocrPages = 0;

        for (var i = 0; i < pages.Count; i++)
        {
            var pageNumber = i + 1;
            var text = pages[i];
            var isOcr = false;

            if (text.Trim().Length < _options.OcrMinCharsPerPage)
            {
                var ocrText = await RecognizePageAsync(path, pageNumber, ct);
                if (ocrText is not null)
                {
                    text = ocrText;
                    isOcr = true;
                    ocrPages++;
                }
            }

            foreach (var chunk in TextChunker.Split(text, _options.ChunkSize, _options.ChunkOverlap, _options.MinChunkLength))
            {
                var vector = await embeddings.EmbedAsync(chunk, EmbeddingKind.Document, ct);
                if (!collectionReady)
                {
                    await vectorStore.EnsureCollectionAsync(vector.Length, ct);
                    collectionReady = true;
                }

                var payload = new ChunkPayload(document.Id, document.FileName, pageNumber, chunkIndex++, chunk, isOcr);
                batch.Add(new VectorRecord(Guid.NewGuid(), vector, payload));

                if (batch.Count == UpsertBatchSize)
                {
                    await vectorStore.UpsertAsync(batch.ToList(), ct);
                    batch.Clear();
                }
            }
        }

        if (batch.Count > 0)
        {
            await vectorStore.UpsertAsync(batch.ToList(), ct);
        }

        if (chunkIndex == 0)
        {
            throw new InvalidOperationException(
                "No text could be extracted from this PDF, not even with OCR. Is an OCR engine running?");
        }

        return new IngestionResult(pages.Count, ocrPages, chunkIndex);
    }

    /// <summary>Tries each configured OCR engine in order and returns the first usable result.</summary>
    private async Task<string?> RecognizePageAsync(string pdfPath, int pageNumber, CancellationToken ct)
    {
        if (_ocrEngines.Count == 0)
        {
            return null;
        }

        var image = await pdf.RenderPageAsync(pdfPath, pageNumber, ct);
        try
        {
            foreach (var engine in _ocrEngines)
            {
                try
                {
                    var text = await engine.RecognizeAsync(image, ct);
                    if (text.Trim().Length >= _options.OcrMinCharsPerPage)
                    {
                        return text;
                    }

                    logger.LogDebug("{Engine} returned too little text for page {Page}", engine.Name, pageNumber);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One engine being down must not stop the fallback chain.
                    logger.LogWarning(ex, "{Engine} failed on page {Page}, trying next engine", engine.Name, pageNumber);
                }
            }

            return null;
        }
        finally
        {
            TryDelete(image);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Temp file cleanup is best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Temp file cleanup is best effort.
        }
    }

    private sealed record IngestionResult(int PageCount, int OcrPageCount, int ChunkCount);
}
