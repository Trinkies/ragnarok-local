using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Ingestion;
using Ragnarok.Domain;

namespace Ragnarok.Infrastructure.Ingestion;

/// <summary>In-process queue. Uploads return immediately; OCR and embedding run in the background.</summary>
public sealed class ChannelIngestionQueue : IIngestionQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(
        new UnboundedChannelOptions { SingleReader = true });

    public ChannelReader<Guid> Reader => _channel.Reader;

    public ValueTask EnqueueAsync(Guid documentId, CancellationToken ct) => _channel.Writer.WriteAsync(documentId, ct);
}

/// <summary>
/// Processes one document at a time: local models are the bottleneck, parallel ingestion would
/// only slow down chat answers. Documents left unfinished by a restart are picked up again.
/// </summary>
public sealed class IngestionWorker(
    ChannelIngestionQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<IngestionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ReindexIfEmbeddingProfileChangedAsync(stoppingToken);
        await RequeueUnfinishedAsync(stoppingToken);

        await foreach (var documentId in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var ingestion = scope.ServiceProvider.GetRequiredService<IngestionService>();
                await ingestion.IngestAsync(documentId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Keep the worker alive whatever happens to a single document.
                logger.LogError(ex, "Unexpected error while ingesting {DocumentId}", documentId);
            }
        }
    }

    private async Task ReindexIfEmbeddingProfileChangedAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DocumentService>().ReindexIfEmbeddingProfileChangedAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Qdrant may not be up yet; documents stay searchable in the old state until the next start.
            logger.LogWarning(ex, "Could not check the embedding profile");
        }
    }

    private async Task RequeueUnfinishedAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbFactory = scope.ServiceProvider.GetRequiredService<IAppDbContextFactory>();
            await using var db = await dbFactory.CreateAsync(ct);
            var pending = await db.Documents
                .Where(d => d.Status == DocumentStatus.Queued || d.Status == DocumentStatus.Processing)
                .Select(d => d.Id)
                .ToListAsync(ct);

            foreach (var id in pending)
            {
                await queue.EnqueueAsync(id, ct);
            }

            if (pending.Count > 0)
            {
                logger.LogInformation("Re-queued {Count} unfinished document(s)", pending.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not re-queue unfinished documents");
        }
    }
}
