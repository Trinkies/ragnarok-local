using static Ragnarok.E2ETests.UiHelpers;

namespace Ragnarok.E2ETests;

/// <summary>
/// Browser tests against the running stack. They prove what server-side tests cannot:
/// that the Blazor circuit connects and the UI actually reacts to clicks, uploads and streaming.
/// </summary>
[Collection(BrowserCollection.Name)]
public sealed class UiTests(BrowserFixture fixture)
{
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
            // Columns: file, library, status, pages, via OCR, …
            await Expect(manual.Locator("td").Nth(3)).ToHaveTextAsync("4");   // pages
            await Expect(manual.Locator("td").Nth(4)).ToHaveTextAsync("0");   // via OCR
            await Expect(scan.Locator("td").Nth(3)).ToHaveTextAsync("2");
            await Expect(scan.Locator("td").Nth(4)).ToHaveTextAsync("2");     // both pages needed OCR

            // "wird verarbeitet" notices disappear once everything is processed.
            await Expect(page.Locator(".alert").Filter(new() { HasText = "wird verarbeitet" })).ToHaveCountAsync(0);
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

            // Filter by text: notices of the initial upload may still be shown (strict-mode violation otherwise).
            await Expect(page.Locator(".alert").Filter(new() { HasText = "bereits" })).ToBeVisibleAsync();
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
    public async Task Feedback_RatedAnswerAppearsOnFeedbackPage()
    {
        var page = await fixture.NewPageAsync(nameof(Feedback_RatedAnswerAppearsOnFeedbackPage));
        try
        {
            await EnsureSamplesIngestedAsync(page);
            await OpenNewConversationAsync(page);
            var question = "Welcher Härtegrad wurde gemessen? (" + Guid.NewGuid().ToString("N")[..6] + ")";

            await AskAsync(page, question);
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Senden" })).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var helpful = page.Locator("article.message.assistant").Last.GetByRole(AriaRole.Button, new() { Name = "Hilfreich", Exact = true });
            await helpful.ClickAsync();
            await Expect(helpful).ToHaveAttributeAsync("aria-pressed", "true");

            await page.GetByRole(AriaRole.Link, new() { Name = "Feedback" }).ClickAsync();
            var row = page.Locator("table.feedback tr").Filter(new() { HasText = question });
            await Expect(row).ToContainTextAsync("hilfreich");
            await Expect(row).ToContainTextAsync(Scan);

            var download = await page.APIRequest.GetAsync(BrowserFixture.BaseUrl + "/admin/feedback/eval-cases.json");
            Assert.Contains(question, await download.TextAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(Feedback_RatedAnswerAppearsOnFeedbackPage));
        }
    }

    [E2EFact]
    public async Task Library_LimitsConversationToItsDocuments()
    {
        var page = await fixture.NewPageAsync(nameof(Library_LimitsConversationToItsDocuments));
        try
        {
            await EnsureSamplesIngestedAsync(page, Manual, Scan, Garden);
            var name = "Gartenhaus " + Guid.NewGuid().ToString("N")[..6];

            await CreateLibraryAsync(page, name);
            var library = page.Locator(".library-list li").Filter(new() { HasText = name });
            await Expect(library).ToContainTextAsync("0 Dokumente");
            await AssignLibraryAsync(page, Garden, name);
            await Expect(library).ToContainTextAsync("1 Dokument");

            await OpenNewConversationAsync(page);
            await page.GetByLabel("Durchsucht").SelectOptionAsync(new SelectOptionValue { Label = $"{name} (1)" });
            await Expect(page.Locator(".sessions li.active")).ToContainTextAsync(name);

            // Words of the question also occur in the manual ("dick", "muss"); only the garden house may answer.
            await AskAsync(page, "Wie dick muss die Betonplatte für das Gartenhaus sein?");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Senden" })).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var answer = page.Locator("article.message.assistant").Last;
            await Expect(answer.Locator("details.sources")).ToContainTextAsync(Garden);
            await Expect(answer).Not.ToContainTextAsync(Manual);
            await Expect(answer).Not.ToContainTextAsync(Scan);

            // The scope survives a reload.
            await page.ReloadAsync();
            await Expect(page.Locator(".shell[data-interactive=true]")).ToBeAttachedAsync();
            await Expect(page.GetByLabel("Durchsucht").Locator("option:checked")).ToHaveTextAsync($"{name} (1)");
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(Library_LimitsConversationToItsDocuments));
        }
    }

    [E2EFact]
    public async Task KeywordSearch_FindsExactTermWithoutEmbedding()
    {
        var page = await fixture.NewPageAsync(nameof(KeywordSearch_FindsExactTermWithoutEmbedding));
        try
        {
            await EnsureSamplesIngestedAsync(page, Manual, Scan);
            await OpenNewConversationAsync(page);
            var mode = page.GetByLabel("Suche");
            await mode.SelectOptionAsync(new SelectOptionValue { Label = "nach Stichwörtern" });

            // "Härtegrad" appears only in the scanned protocol (via OCR).
            await AskAsync(page, "Härtegrad gemessen");
            await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Senden" })).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var answer = page.Locator("article.message.assistant").Last;
            await Expect(answer.Locator("details.sources")).ToContainTextAsync(Scan);

            await page.ReloadAsync();
            await Expect(page.Locator(".shell[data-interactive=true]")).ToBeAttachedAsync();
            await Expect(mode.Locator("option:checked")).ToHaveTextAsync("nach Stichwörtern");
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(KeywordSearch_FindsExactTermWithoutEmbedding));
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
}
