using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Ragnarok.Infrastructure.Persistence;

namespace Ragnarok.Web;

internal static class DatabaseInitializer
{
    /// <summary>
    /// Creates the data directory and the SQLite schema.
    /// EnsureCreated keeps the demo at "one command"; switching to EF migrations is listed in the roadmap.
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, StorageOptions storage)
    {
        Directory.CreateDirectory(storage.DataDirectory);
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
    }
}

internal static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var body = new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => new { status = e.Value.Status.ToString(), e.Value.Description }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, Options));
    }
}
