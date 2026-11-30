using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Ragnarok.IntegrationTests;

/// <summary>
/// Boots the real web app (SQLite in a temp folder) without Ollama, Qdrant or PaddleOCR running.
/// Verifies wiring, startup and the server-rendered pages.
/// </summary>
public sealed class WebAppFactory : WebApplicationFactory<Program>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ragnarok-it-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:DataDirectory"] = _dataDirectory,
            // Unroutable ports: dependencies are "down" in this test.
            ["Ollama:BaseUrl"] = "http://127.0.0.1:1",
            ["Qdrant:BaseUrl"] = "http://127.0.0.1:1",
            ["Ocr:PaddleOcrUrl"] = "http://127.0.0.1:1",
        }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file on some platforms.
        }
    }
}

public sealed class WebAppTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    [Fact]
    public async Task Liveness_ReturnsHealthy()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readiness_ReportsDependenciesAsDown()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("\"ollama\"", body, StringComparison.Ordinal);
        Assert.Contains("\"qdrant\"", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/chat", "Neue Unterhaltung")]
    [InlineData("/admin/documents", "PDFs hochladen")]
    public async Task Pages_RenderOnServer(string path, string expectedText)
    {
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri(path, UriKind.Relative));

        Assert.Contains(expectedText, html, StringComparison.Ordinal);
    }
}
