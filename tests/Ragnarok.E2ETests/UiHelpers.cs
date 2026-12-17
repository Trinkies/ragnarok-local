using System.Text.RegularExpressions;

namespace Ragnarok.E2ETests;

/// <summary>Page actions shared by the fake-model UI tests and the real-model evaluation.</summary>
internal static partial class UiHelpers
{
    public const string Manual = "nordlicht-k3-handbuch.pdf";
    public const string Scan = "wartungsprotokoll-scan.pdf";
    public const string Garden = "gartenhaus-fjordblick.pdf";
    public const string Rules = "fjordhaven-rules.pdf";
    public const string TwoColumnRules = "kronenfeld-regeln.pdf";
    public const string MissionStormCoast = "kronenfeld-mission-sturmkueste.pdf";
    public const string MissionStarTower = "kronenfeld-mission-sternenturm.pdf";

    /// <summary>OCR and embedding on CPU with real models take longer; E2E_INGEST_TIMEOUT_MINUTES raises the limit.</summary>
    private static readonly TimeSpan IngestTimeout = TimeSpan.FromMinutes(
        int.TryParse(Environment.GetEnvironmentVariable("E2E_INGEST_TIMEOUT_MINUTES"), out var minutes) ? minutes : 4);

    /// <summary>
    /// Navigates and waits until the Blazor circuit is connected. Before that the page is only
    /// prerendered HTML and clicks are silently lost.
    /// </summary>
    internal static async Task GotoAsync(IPage page, string path)
    {
        await page.GotoAsync(path);
        await Expect(page.Locator(".shell[data-interactive=true]")).ToBeAttachedAsync();
    }

    /// <summary>Creates a library on the documents page (or keeps an existing one) and returns its name.</summary>
    internal static async Task<string> CreateLibraryAsync(IPage page, string name)
    {
        await page.GetByLabel("Name der neuen Sammlung").FillAsync(name);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sammlung anlegen" }).ClickAsync();
        await Expect(page.Locator(".library-list li").Filter(new() { HasText = name })).ToBeVisibleAsync();
        return name;
    }

    internal static async Task AssignLibraryAsync(IPage page, string fileName, string libraryName)
    {
        var select = page.GetByLabel($"Sammlung für {fileName}");
        await select.SelectOptionAsync(new SelectOptionValue { Label = libraryName });
        await Expect(select.Locator("option:checked")).ToHaveTextAsync(libraryName);
    }

    internal static async Task OpenNewConversationAsync(IPage page)
    {
        await GotoAsync(page, "/chat");
        if (await page.Locator(".sessions li").CountAsync() > 0)
        {
            // /chat opens the most recent conversation; wait until that redirect has happened.
            await Expect(page).ToHaveURLAsync(SessionUrl());
        }

        var before = page.Url;

        await page.GetByRole(AriaRole.Button, new() { Name = "+ Neue Unterhaltung" }).ClickAsync();

        await Expect(page).Not.ToHaveURLAsync(before);
        await Expect(page).ToHaveURLAsync(SessionUrl());
        await Expect(page.Locator(".shell[data-interactive=true]")).ToBeAttachedAsync();

        // A new conversation keeps the library of the previous one; tests start from "all documents".
        var scope = page.GetByLabel("Durchsucht");
        if (await scope.CountAsync() > 0)
        {
            await scope.SelectOptionAsync(new SelectOptionValue { Label = "alle Dokumente" });
            await Expect(page.Locator(".sessions li.active .session-library")).ToHaveCountAsync(0);
        }

        await page.GetByLabel("Suche").SelectOptionAsync(new SelectOptionValue { Label = "kombiniert" });
    }

    internal static async Task AskAsync(IPage page, string question)
    {
        await page.GetByLabel("Frage").FillAsync(question);
        await page.GetByRole(AriaRole.Button, new() { Name = "Senden" }).ClickAsync();
    }

    internal static ILocator DocumentRow(IPage page, string fileName) =>
        page.Locator("table.documents tbody tr").Filter(new() { HasText = fileName });

    /// <summary>Uploads the samples unless they are already there, then waits until both are ready.</summary>
    internal static Task EnsureSamplesIngestedAsync(IPage page) => EnsureSamplesIngestedAsync(page, Manual, Scan);

    internal static async Task EnsureSamplesIngestedAsync(IPage page, params string[] files)
    {
        await GotoAsync(page, "/admin/documents");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Dokumente" })).ToBeVisibleAsync();

        var missing = new List<string>();
        foreach (var file in files)
        {
            if (await DocumentRow(page, file).CountAsync() == 0)
            {
                missing.Add(BrowserFixture.SamplePath(file));
            }
        }

        if (missing.Count > 0)
        {
            await page.Locator("input[type=file]").SetInputFilesAsync(missing);
        }

        foreach (var file in files)
        {
            var status = DocumentRow(page, file).Locator(".status");
            await Expect(status).ToHaveTextAsync(FinalStatus(), new() { Timeout = (float)IngestTimeout.TotalMilliseconds });
            var error = await DocumentRow(page, file).Locator(".error-text").AllTextContentsAsync();
            Assert.True(await status.TextContentAsync() == "Bereit", $"{file} failed to ingest: {string.Join(' ', error)}");
        }
    }

    [GeneratedRegex(@"/chat/[0-9a-f-]{36}$")]
    private static partial Regex SessionUrl();

    [GeneratedRegex("^(Bereit|Fehler)$")]
    private static partial Regex FinalStatus();
}
