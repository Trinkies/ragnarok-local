using static Ragnarok.E2ETests.UiHelpers;

namespace Ragnarok.E2ETests;

/// <summary>Runs only when E2E_SCREENSHOT_DIR is set (workflow "Update screenshots").</summary>
public sealed class ScreenshotFactAttribute : FactAttribute
{
    public ScreenshotFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("E2E_BASE_URL")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR")))
        {
            Skip = "Set E2E_BASE_URL and E2E_SCREENSHOT_DIR to capture README screenshots.";
        }
    }
}

/// <summary>
/// Produces the README screenshots from the running stack, so they can be regenerated after every
/// UI change instead of being taken by hand. Uses the self-written demo PDFs only.
/// </summary>
[Collection(BrowserCollection.Name)]
public sealed class ScreenshotTests(BrowserFixture fixture)
{
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(8);

    [ScreenshotFact]
    public async Task CaptureReadmeScreenshots()
    {
        var target = Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR")!;
        Directory.CreateDirectory(target);

        var page = await fixture.NewPageAsync(nameof(CaptureReadmeScreenshots));
        try
        {
            await page.SetViewportSizeAsync(1366, 860);

            await EnsureSamplesIngestedAsync(page, Manual, Scan, Garden);
            await page.ScreenshotAsync(new() { Path = Path.Combine(target, "documents.png") });

            await OpenNewConversationAsync(page);
            await AskAndWaitAsync(page, "Wie oft muss der Nordlicht K3 entkalkt werden?");
            await AskAndWaitAsync(page, "Welcher Wasserhärtegrad wurde laut Wartungsprotokoll gemessen?");

            // Show what retrieval searched for the last answer, next to the cited source.
            await page.Locator("article.message.assistant").Last.Locator("details.searched summary").ClickAsync();
            await page.ScreenshotAsync(new() { Path = Path.Combine(target, "chat.png") });
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(CaptureReadmeScreenshots));
        }
    }

    private static async Task AskAndWaitAsync(IPage page, string question)
    {
        var answered = await page.Locator("article.message.assistant[data-streaming=false]").CountAsync();
        await AskAsync(page, question);
        await Expect(page.Locator("article.message.assistant[data-streaming=false]"))
            .ToHaveCountAsync(answered + 1, new() { Timeout = (float)AnswerTimeout.TotalMilliseconds });
    }
}
