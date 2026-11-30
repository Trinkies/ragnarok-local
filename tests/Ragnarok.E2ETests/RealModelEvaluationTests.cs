using System.Globalization;
using System.Text;
using System.Text.Json;
using static Ragnarok.E2ETests.UiHelpers;

namespace Ragnarok.E2ETests;

/// <summary>Runs only against a stack with real models (E2E_REAL_MODELS=1), e.g. the nightly workflow.</summary>
public sealed class RealModelFactAttribute : FactAttribute
{
    public RealModelFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("E2E_BASE_URL")) ||
            Environment.GetEnvironmentVariable("E2E_REAL_MODELS") != "1")
        {
            Skip = "Set E2E_BASE_URL and E2E_REAL_MODELS=1 to evaluate against real models.";
        }
    }
}

public sealed record EvalCase(string Question, string? ExpectedSource, IReadOnlyList<string> AnswerContainsAny);

public sealed record EvalResult(EvalCase Case, string Answer, IReadOnlyList<string> Sources, TimeSpan Duration)
{
    /// <summary>Retrieval is correct if the expected document is among the cited sources (not applicable for refusals).</summary>
    public bool? RetrievalHit => Case.ExpectedSource is null ? null : Sources.Any(s => s.Contains(Case.ExpectedSource, StringComparison.Ordinal));

    public bool AnswerCorrect => Case.AnswerContainsAny.Any(a => Answer.Contains(a, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// End-to-end evaluation with real Ollama models and real OCR: asks every question of
/// tests/e2e/eval-set.json through the browser and measures retrieval hit rate and answer accuracy.
/// Writes a Markdown report (also shown as GitHub job summary) and fails below the thresholds.
/// </summary>
[Collection(BrowserCollection.Name)]
public sealed class RealModelEvaluationTests(BrowserFixture fixture, ITestOutputHelper output)
{
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(8);

    [RealModelFact]
    public async Task EvaluationSet_MeetsQualityThresholds()
    {
        var cases = LoadCases();
        var results = new List<EvalResult>();
        var page = await fixture.NewPageAsync(nameof(EvaluationSet_MeetsQualityThresholds));
        try
        {
            await EnsureSamplesIngestedAsync(page);
            foreach (var evalCase in cases)
            {
                results.Add(await AskAndCollectAsync(page, evalCase));
            }
        }
        finally
        {
            await BrowserFixture.CloseAsync(page, nameof(EvaluationSet_MeetsQualityThresholds));
            if (results.Count > 0)
            {
                output.WriteLine(await WriteReportAsync(results));
            }
        }

        var retrievalCases = results.Where(r => r.RetrievalHit is not null).ToList();
        var retrievalRate = retrievalCases.Count == 0 ? 1.0 : retrievalCases.Count(r => r.RetrievalHit == true) / (double)retrievalCases.Count;
        var answerRate = results.Count(r => r.AnswerCorrect) / (double)results.Count;

        Assert.True(retrievalRate >= Threshold("E2E_MIN_RETRIEVAL", 0.8), $"Retrieval hit rate {retrievalRate:P0} below threshold. See eval-report.md.");
        Assert.True(answerRate >= Threshold("E2E_MIN_ANSWER", 0.6), $"Answer accuracy {answerRate:P0} below threshold. See eval-report.md.");
    }

    private static async Task<EvalResult> AskAndCollectAsync(IPage page, EvalCase evalCase)
    {
        await OpenNewConversationAsync(page);
        var started = DateTime.UtcNow;
        await AskAsync(page, evalCase.Question);

        // Done when the stored answer has replaced the streaming bubble. Waiting for the send
        // button instead races: it is still visible before the server has rendered the busy state.
        var answer = page.Locator("article.message.assistant[data-streaming=false]");
        await Expect(answer).ToHaveCountAsync(1, new() { Timeout = (float)AnswerTimeout.TotalMilliseconds });
        var text = (await answer.Locator(".text").TextContentAsync() ?? string.Empty).Trim();
        var sources = await answer.Locator(".source-title").AllTextContentsAsync();
        return new EvalResult(evalCase, text, sources, DateTime.UtcNow - started);
    }

    private static IReadOnlyList<EvalCase> LoadCases()
    {
        var path = Path.Combine(BrowserFixture.RepositoryRoot(), "tests", "e2e", "eval-set.json");
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<EvalCase>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("eval-set.json is empty.");
    }

    private static double Threshold(string variable, double fallback) =>
        double.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    private static async Task<string> WriteReportAsync(IReadOnlyList<EvalResult> results)
    {
        var retrieval = results.Where(r => r.RetrievalHit is not null).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("## RAG-Evaluation mit echten Modellen");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Chat-Modell: `{Environment.GetEnvironmentVariable("CHAT_MODEL") ?? "llama3.2"}`, Embedding-Modell: `{Environment.GetEnvironmentVariable("EMBEDDING_MODEL") ?? "nomic-embed-text"}`");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Retrieval-Trefferquote: **{retrieval.Count(r => r.RetrievalHit == true)}/{retrieval.Count}**");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Antwortgenauigkeit: **{results.Count(r => r.AnswerCorrect)}/{results.Count}**");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Mittlere Antwortzeit: **{results.Average(r => r.Duration.TotalSeconds):0.0} s**");
        sb.AppendLine();
        sb.AppendLine("| Frage | erwartete Quelle | Retrieval | Antwort | Zeit | gefundene Quellen | Antwort (gekürzt) |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            var retrievalMark = r.RetrievalHit switch { true => "✅", false => "❌", null => "–" };
            var answer = r.Answer.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
            if (answer.Length > 140)
            {
                answer = answer[..140] + "…";
            }

            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {r.Case.Question} | {r.Case.ExpectedSource ?? "(keine, Ablehnung erwartet)"} | {retrievalMark} | {(r.AnswerCorrect ? "✅" : "❌")} | {r.Duration.TotalSeconds:0} s | {string.Join("; ", r.Sources)} | {answer} |");
        }

        Directory.CreateDirectory(BrowserFixture.ArtifactDirectory);
        var report = sb.ToString();
        await File.WriteAllTextAsync(Path.Combine(BrowserFixture.ArtifactDirectory, "eval-report.md"), report);
        return report;
    }
}
