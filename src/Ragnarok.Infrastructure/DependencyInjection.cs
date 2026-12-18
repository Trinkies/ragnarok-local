using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Options;
using Ragnarok.Infrastructure.Ingestion;
using Ragnarok.Infrastructure.Ocr;
using Ragnarok.Infrastructure.Ollama;
using Ragnarok.Infrastructure.Pdf;
using Ragnarok.Infrastructure.Persistence;
using Ragnarok.Infrastructure.Processes;
using Ragnarok.Infrastructure.Qdrant;
using Ragnarok.Infrastructure.Reranking;

namespace Ragnarok.Infrastructure;

public static class DependencyInjection
{
    public const string OllamaClientName = "ollama";
    public const string QdrantClientName = "qdrant";
    public const string PaddleOcrClientName = "paddleocr";
    public const string RerankerClientName = "reranker";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RagOptions>(configuration.GetSection(RagOptions.SectionName));
        services.Configure<OllamaOptions>(configuration.GetSection(OllamaOptions.SectionName));
        services.Configure<QdrantOptions>(configuration.GetSection(QdrantOptions.SectionName));
        services.AddOptions<QdrantOptions>()
            .PostConfigure<IOptions<OllamaOptions>, IOptions<RagOptions>>((qdrant, ollama, rag) =>
                qdrant.Fingerprint = ollama.Value.EmbeddingFingerprint(rag.Value.IndexProfile()));
        services.Configure<PopplerOptions>(configuration.GetSection(PopplerOptions.SectionName));
        services.Configure<OcrOptions>(configuration.GetSection(OcrOptions.SectionName));
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        services.Configure<RerankerOptions>(configuration.GetSection(RerankerOptions.SectionName));

        AddPersistence(services, configuration);

        // Local models can take minutes for the first token on CPU, so no short default timeout.
        services.AddHttpClient(OllamaClientName, (sp, c) =>
        {
            c.BaseAddress = sp.GetRequiredService<IOptions<OllamaOptions>>().Value.BaseUrl;
            c.Timeout = TimeSpan.FromMinutes(10);
        });
        services.AddHttpClient(QdrantClientName, (sp, c) =>
            c.BaseAddress = sp.GetRequiredService<IOptions<QdrantOptions>>().Value.BaseUrl);
        services.AddHttpClient(PaddleOcrClientName, (sp, c) =>
        {
            var ocr = sp.GetRequiredService<IOptions<OcrOptions>>().Value;
            c.BaseAddress = ocr.PaddleOcrUrl;
            c.Timeout = ocr.Timeout;
        });

        services.AddTransient(sp => new OllamaClient(Client(sp, OllamaClientName), sp.GetRequiredService<IOptions<OllamaOptions>>()));
        services.AddTransient<IChatModel>(sp => sp.GetRequiredService<OllamaClient>());
        services.AddTransient<IEmbeddingModel>(sp => sp.GetRequiredService<OllamaClient>());
        services.AddTransient<IVectorStore>(sp => ActivatorUtilities.CreateInstance<QdrantVectorStore>(sp, Client(sp, QdrantClientName)));

        AddReranker(services, configuration);

        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IPdfTextExtractor, PopplerPdfTextExtractor>();
        services.AddTransient<IEnumerable<IOcrEngine>>(CreateOcrChain);

        services.AddSingleton<ChannelIngestionQueue>();
        services.AddSingleton<IIngestionQueue>(sp => sp.GetRequiredService<ChannelIngestionQueue>());
        services.AddHostedService<IngestionWorker>();

        services.AddHealthChecks()
            .AddTypeActivatedCheck<HttpHealthCheck>("ollama", HealthStatus.Unhealthy, ["dependency"], OllamaClientName, "api/tags")
            .AddTypeActivatedCheck<HttpHealthCheck>("qdrant", HealthStatus.Unhealthy, ["dependency"], QdrantClientName, "healthz")
            // Tesseract still works without the sidecar, so a missing PaddleOCR only degrades.
            .AddTypeActivatedCheck<HttpHealthCheck>("paddleocr", HealthStatus.Degraded, ["dependency"], PaddleOcrClientName, "health");

        return services;
    }

    /// <summary>
    /// The reranker is optional: without Reranker:Url no <see cref="IReranker"/> is registered and the chat uses
    /// the search order. When configured, a missing sidecar only degrades (the chat falls back the same way).
    /// </summary>
    private static void AddReranker(IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration[$"{RerankerOptions.SectionName}:Url"]))
        {
            return;
        }

        services.AddHttpClient(RerankerClientName, (sp, c) =>
        {
            var reranker = sp.GetRequiredService<IOptions<RerankerOptions>>().Value;
            c.BaseAddress = reranker.Url;
            c.Timeout = reranker.Timeout;
        });
        services.AddTransient<IReranker>(sp => new HttpReranker(Client(sp, RerankerClientName)));
        services.AddHealthChecks()
            .AddTypeActivatedCheck<HttpHealthCheck>("reranker", HealthStatus.Degraded, ["dependency"], RerankerClientName, "health");
    }

    private static void AddPersistence(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));

        // Resolved lazily so test hosts and environment variables can override provider and data directory.
        services.AddPooledDbContextFactory<AppDbContext>((sp, o) =>
        {
            if (sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.Provider == DatabaseProvider.PostgreSql)
            {
                var postgres = configuration.GetConnectionString("Postgres")
                    ?? throw new InvalidOperationException("Database:Provider is PostgreSql, but ConnectionStrings:Postgres is not set.");
                o.UseNpgsql(postgres);
                return;
            }

            var dataDirectory = sp.GetRequiredService<IOptions<StorageOptions>>().Value.DataDirectory;
            var connectionString = configuration.GetConnectionString("Default")
                ?? $"Data Source={Path.Combine(dataDirectory, "ragnarok.db")}";
            o.UseSqlite(connectionString);
        });
        services.AddSingleton<IAppDbContextFactory, AppDbContextFactory>();
        services.AddSingleton<IDocumentFileStore, LocalDocumentFileStore>();
    }

    /// <summary>Builds the OCR fallback chain in the configured order.</summary>
    private static IEnumerable<IOcrEngine> CreateOcrChain(IServiceProvider sp)
    {
        var options = sp.GetRequiredService<IOptions<OcrOptions>>();
        IEnumerable<string> names = options.Value.Engines.Count > 0 ? options.Value.Engines : OcrOptions.DefaultEngines;
        var engines = new List<IOcrEngine>();
        foreach (var name in names)
        {
            engines.Add(name.ToUpperInvariant() switch
            {
                "PADDLEOCR" => new PaddleOcrEngine(Client(sp, PaddleOcrClientName)),
                "TESSERACT" => new TesseractOcrEngine(sp.GetRequiredService<IProcessRunner>(), options),
                _ => throw new InvalidOperationException($"Unknown OCR engine '{name}'. Use PaddleOcr or Tesseract."),
            });
        }

        return engines;
    }

    private static HttpClient Client(IServiceProvider sp, string name) =>
        sp.GetRequiredService<IHttpClientFactory>().CreateClient(name);
}
