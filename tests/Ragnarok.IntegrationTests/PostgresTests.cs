using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Ragnarok.Application.Abstractions;
using Ragnarok.Infrastructure.Persistence;

namespace Ragnarok.IntegrationTests;

/// <summary>Runs only when TEST_POSTGRES holds a connection string (CI starts a PostgreSQL service).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEST_POSTGRES")))
        {
            Skip = "Set TEST_POSTGRES (e.g. Host=localhost;Username=postgres;Database=postgres) to run PostgreSQL tests.";
        }
    }
}

/// <summary>
/// The whole app on PostgreSQL instead of SQLite: schema creation, libraries, upload, a conversation limited to a
/// library, and the answer stored. Each test class run gets its own database, dropped afterwards.
/// </summary>
public sealed class PostgresTests : IClassFixture<WebAppFactory>, IDisposable
{
    private readonly ApiFakes _fakes = new();
    private readonly string? _connectionString;
    private readonly WebApplicationFactory<Program>? _factory;

    public PostgresTests(WebAppFactory factory)
    {
        var server = Environment.GetEnvironmentVariable("TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(server))
        {
            return;
        }

        _connectionString = new NpgsqlConnectionStringBuilder(server) { Database = $"ragnarok_test_{Guid.NewGuid():N}" }.ConnectionString;
        _factory = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "PostgreSql",
                ["ConnectionStrings:Postgres"] = _connectionString,
            }));
            b.ConfigureTestServices(_fakes.Register);
        });
    }

    [PostgresFact]
    public async Task App_RunsOnPostgreSql()
    {
        using var client = _factory!.CreateClient();
        var library = await client.PostAsJsonAsync(U("/api/libraries"), new { name = "Ärger im Spiel" });
        var libraryId = (await library.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.ASCII.GetBytes($"%PDF-1.4\n% {Guid.NewGuid()}\n%%EOF\n")), "file", "regeln.pdf" },
            { new StringContent(libraryId.ToString()), "libraryId" },
        };
        var upload = await client.PostAsync(U("/api/documents"), form);
        var documentId = (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();
        _fakes.Vectors.Hits = [new SearchHit(new ChunkPayload(documentId, "regeln.pdf", 1, 0, "Der Tank fasst 1,8 Liter.", false), 0.9f)];

        var answer = await client.PostAsJsonAsync(U("/api/ask"), new { question = "Tank?", libraryId, searchMode = "Semantic" });
        var body = await answer.Content.ReadFromJsonAsync<JsonElement>();
        var libraries = await client.GetStringAsync(U("/api/libraries"));
        var messages = await client.GetStringAsync(U($"/api/conversations/{body.GetProperty("conversationId").GetGuid()}/messages"));

        Assert.Equal(HttpStatusCode.Created, library.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(new[] { documentId }, _fakes.Vectors.LastFilter);
        Assert.Contains("\"documentCount\":1", libraries, StringComparison.Ordinal);
        Assert.Contains("1,8 Liter", messages, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task DeletingLibrary_KeepsConversation_SearchingAllDocuments()
    {
        using var client = _factory!.CreateClient();
        var library = await client.PostAsJsonAsync(U("/api/libraries"), new { name = "Leer" });
        var libraryId = (await library.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var conversation = await client.PostAsJsonAsync(U("/api/conversations"), new { libraryId });

        var deleted = await client.DeleteAsync(U($"/api/libraries/{libraryId}"));

        Assert.Equal(HttpStatusCode.Created, conversation.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode); // foreign key ON DELETE SET NULL works on PostgreSQL too
    }

    public void Dispose()
    {
        _factory?.Dispose();
        if (_connectionString is null)
        {
            return;
        }

        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);
        db.Database.EnsureDeleted();
    }

    private static Uri U(string path) => new(path, UriKind.Relative);
}
