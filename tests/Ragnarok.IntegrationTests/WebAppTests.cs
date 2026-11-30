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
        // Development loads static web assets (blazor.web.js) from the build output, like `dotnet run`.
        builder.UseEnvironment("Development");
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

    /// <summary>
    /// Without blazor.web.js the page renders but nothing is clickable. In .NET 10 the script is
    /// fingerprinted, so a hard-coded path returns 404; every script the page references must load.
    /// </summary>
    [Fact]
    public async Task Page_ReferencesBlazorScriptThatLoads()
    {
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync(new Uri("/chat", UriKind.Relative));

        var scripts = System.Text.RegularExpressions.Regex.Matches(html, "<script[^>]+src=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.Contains(scripts, s => s.Contains("blazor.web", StringComparison.Ordinal));
        foreach (var src in scripts)
        {
            var response = await client.GetAsync(new Uri("/" + src.TrimStart('/'), UriKind.Relative));
            Assert.True(response.IsSuccessStatusCode, $"{src} returned {(int)response.StatusCode}");
        }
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
