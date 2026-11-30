namespace Ragnarok.E2ETests;

/// <summary>
/// Runs only when E2E_BASE_URL points to a running stack (see tests/e2e/docker-compose.e2e.yml).
/// A plain `dotnet test` skips these tests, so the fast suite never needs Docker or a browser.
/// </summary>
public sealed class E2EFactAttribute : FactAttribute
{
    public E2EFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("E2E_BASE_URL")))
        {
            Skip = "Set E2E_BASE_URL (e.g. http://localhost:8080) to run browser tests.";
        }
    }
}

/// <summary>One Chromium instance for all tests; every test gets its own context with tracing.</summary>
public sealed class BrowserFixture : IAsyncLifetime
{
    private IPlaywright? _playwright;

    public IBrowser Browser { get; private set; } = null!;

    public static string BaseUrl => (Environment.GetEnvironmentVariable("E2E_BASE_URL") ?? "http://localhost:8080").TrimEnd('/');

    /// <summary>Trace archives land here; CI uploads the folder as an artifact.</summary>
    public static string ArtifactDirectory { get; } = Path.Combine(RepositoryRoot(), "TestResults", "playwright");

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("E2E_BASE_URL")))
        {
            return;
        }

        Directory.CreateDirectory(ArtifactDirectory);
        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async Task<IPage> NewPageAsync(string testName)
    {
        var context = await Browser.NewContextAsync(new() { BaseURL = BaseUrl, Locale = "de-DE" });
        context.SetDefaultTimeout(15_000);
        await context.Tracing.StartAsync(new() { Title = testName, Screenshots = true, Snapshots = true });
        return await context.NewPageAsync();
    }

    /// <summary>Saves the trace (open with `pwsh playwright.ps1 show-trace file.zip`) and closes the context.</summary>
    public static async Task CloseAsync(IPage page, string testName)
    {
        await page.Context.Tracing.StopAsync(new() { Path = Path.Combine(ArtifactDirectory, testName + ".zip") });
        await page.Context.CloseAsync();
    }

    public async Task DisposeAsync()
    {
        if (_playwright is null)
        {
            return;
        }

        await Browser.CloseAsync();
        _playwright.Dispose();
    }

    public static string SamplePath(string fileName) => Path.Combine(RepositoryRoot(), "samples", fileName);

    internal static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ragnarok-local.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (ragnarok-local.slnx) not found.");
    }
}

[CollectionDefinition(Name)]
public sealed class BrowserCollection : ICollectionFixture<BrowserFixture>
{
    public const string Name = "browser";
}
