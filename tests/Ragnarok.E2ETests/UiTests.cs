using System.Text.RegularExpressions;

namespace Ragnarok.E2ETests;

/// <summary>
/// Browser tests against the running stack. They prove what server-side tests cannot:
/// that the Blazor circuit connects and the UI actually reacts to clicks, uploads and streaming.
/// </summary>
[Collection(BrowserCollection.Name)]
public sealed partial class UiTests(BrowserFixture fixture)
{
    private const string Manual = "nordlicht-k3-handbuch.pdf";
    private const string Scan = "wartungsprotokoll-scan.pdf";
    private static readonly TimeSpan IngestTimeout = TimeSpan.FromMinutes(4);

    [E2EFact]
    public async Task NewConversation_CanBeCreatedAndDeleted()
    {
        var page = await fixture.NewPageAsync(nameof(NewConversation_CanBeCreatedAndDeleted));
        try
        {
            await OpenNewConversationAsync(page);
            var active = page.Locator(".sessions li.active");
            await Expect(active).ToContainTextAsync("Neue Unterhaltung");

            var url = page.Url;
            await active.GetByTitle("Unterhaltung löschen").ClickAsync();

            await Expect(page).Not.ToHaveURLAsync(url);
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(NewConversation_CanBeCreatedAndDeleted));
        }
    }

    [E2EFact]
    public async Task Upload_SamplePdfs_AreIngestedIncludingOcrOfScannedPages()
    {
        var page = await fixture.NewPageAsync(nameof(Upload_SamplePdfs_AreIngestedIncludingOcrOfScannedPages));
        try
        {
            await EnsureSamplesIngestedAsync(page);

            var manual = DocumentRow(page, Manual);
            var scan = DocumentRow(page, Scan);
            await Expect(manual.Locator("td").Nth(2)).ToHaveTextAsync("4");   // pages
            await Expect(manual.Locator("td").Nth(3)).ToHaveTextAsync("0");   // via OCR
            await Expect(scan.Locator("td").Nth(2)).ToHaveTextAsync("2");
            await Expect(scan.Locator("td").Nth(3)).ToHaveTextAsync("2");     // both pages needed OCR
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(Upload_SamplePdfs_AreIngestedIncludingOcrOfScannedPages));
        }
    }

    [E2EFact]
    public async Task Upload_SameFileTwice_IsReportedAsDuplicate()
    {
        var page = await fixture.NewPageAsync(nameof(Upload_SameFileTwice_IsReportedAsDuplicate));
        try
        {
            await EnsureSamplesIngestedAsync(page);

            await page.Locator("input[type=file]").SetInputFilesAsync(BrowserFixture.SamplePath(Manual));

            await Expect(page.Locator(".alert")).ToContainTextAsync("bereits");
            await Expect(page.Locator("table.documents tbody tr").Filter(new() { HasText = Manual })).ToHaveCountAsync(1);
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(Upload_SameFileTwice_IsReportedAsDuplicate));
        }
    }

    [E2EFact]
    public async Task Ask_QuestionAnsweredOnlyInScan_StreamsAnswerWithCitedOcrSource()
    {
        var page = await fixture.NewPageAsync(nameof(Ask_QuestionAnsweredOnlyInScan_StreamsAnswerWithCitedOcrSource));
        try
        {
            await EnsureSamplesIngestedAsync(page);
            await OpenNewConversationAsync(page);

            await AskAsync(page, "Welcher Härtegrad wurde gemessen?");

            var answer = page.Locator("article.message.assistant").Last;
            await Expect(answer.Locator(".text")).ToContainTextAsync("Quelle [1]", new() { Timeout = 60_000 });
            await Expect(answer.Locator("details.sources")).ToContainTextAsync(Scan);
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Senden" })).ToBeVisibleAsync();

            // Title comes from the first question; answer and sources survive a reload.
            await Expect(page.Locator(".sessions li.active")).ToContainTextAsync("Welcher Härtegrad");
            await page.ReloadAsync();
            await Expect(page.Locator("article.message.assistant").Last.Locator("details.sources")).ToContainTextAsync(Scan);
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(Ask_QuestionAnsweredOnlyInScan_StreamsAnswerWithCitedOcrSource));
        }
    }

    [E2EFact]
    public async Task Ask_StopButton_CancelsStreamingAnswer()
    {
        var page = await fixture.NewPageAsync(nameof(Ask_StopButton_CancelsStreamingAnswer));
        try
        {
            await OpenNewConversationAsync(page);

            // "#langsam" makes the fake model stream slowly.
            await AskAsync(page, "Erkläre die Entkalkung ausführlich #langsam");
            var stop = page.GetByRole(AriaRole.Button, new() { Name = "Stopp" });
            await Expect(page.Locator("article.message.assistant").Last.Locator(".text")).Not.ToBeEmptyAsync();
            await stop.ClickAsync();

            await Expect(page.Locator(".alert.error")).ToContainTextAsync("abgebrochen");
            await Expect(stop).ToBeHiddenAsync();
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(Ask_StopButton_CancelsStreamingAnswer));
        }
    }

    /// <summary>
    /// Navigates and waits until the Blazor circuit is connected. Before that the page is only
    /// prerendered HTML and clicks are silently lost.
    /// </summary>
    private static async Task GotoAsync(IPage page, string path)
    {
        await page.GotoAsync(path);
        await Expect(page.Locator(".shell[data-interactive=true]")).ToBeAttachedAsync();
    }

    private static async Task OpenNewConversationAsync(IPage page)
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
    }

    private static async Task AskAsync(IPage page, string question)
    {
        await page.GetByLabel("Frage").FillAsync(question);
        await page.GetByRole(AriaRole.Button, new() { Name = "Senden" }).ClickAsync();
    }

    private static ILocator DocumentRow(IPage page, string fileName) =>
        page.Locator("table.documents tbody tr").Filter(new() { HasText = fileName });

    /// <summary>Uploads the samples unless they are already there, then waits until both are ready.</summary>
    private static async Task EnsureSamplesIngestedAsync(IPage page)
    {
        await GotoAsync(page, "/admin/documents");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Dokumente" })).ToBeVisibleAsync();

        var missing = new List<string>();
        foreach (var file in new[] { Manual, Scan })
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

        foreach (var file in new[] { Manual, Scan })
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
