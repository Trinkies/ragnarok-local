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

/// <param name="ForbiddenSources">Documents on other topics that must not even be retrieved for this question.</param>
/// <param name="ExpectedPage">If set, the cited source must also be this page (catches citing a table of contents).</param>
/// <param name="PreviousQuestions">Asked first in the same conversation, so <paramref name="Question"/> is a follow-up; only its answer is rated.</param>
public sealed record EvalCase(
    string Question,
    string? ExpectedSource,
    IReadOnlyList<string> AnswerContainsAny,
    IReadOnlyList<string>? ForbiddenSources = null,
    int? ExpectedPage = null,
    IReadOnlyList<string>? PreviousQuestions = null);

/// <param name="Sources">Cited sources shown under the answer.</param>
/// <param name="Searched">Every chunk retrieval put into the prompt ("durchsucht").</param>
public sealed record EvalResult(EvalCase Case, string Answer, IReadOnlyList<string> Sources, IReadOnlyList<string> Searched, TimeSpan Duration)
{
    /// <summary>
    /// The answer cites the expected document; for questions that must be refused it cites nothing.
    /// Sources are the ones shown in the UI, i.e. actually used by the answer, not all search hits.
    /// </summary>
    public bool RetrievalHit => Case.ExpectedSource is null
        ? Sources.Count == 0
        : Sources.Any(s => s.Contains(Case.ExpectedSource, StringComparison.Ordinal) &&
                           (Case.ExpectedPage is not { } page || s.EndsWith($"S. {page}", StringComparison.Ordinal)));

    public bool AnswerCorrect => Case.AnswerContainsAny.Any(a => Answer.Contains(a, StringComparison.OrdinalIgnoreCase));

    /// <summary>Topic purity: no chunk from a document about another topic was retrieved. Null if not checked.</summary>
    public bool? TopicPure => Case.ForbiddenSources is not { Count: > 0 } forbidden
        ? null
        : !Searched.Any(s => forbidden.Any(f => s.Contains(f, StringComparison.Ordinal)));

    public int ForbiddenHits => Case.ForbiddenSources is not { Count: > 0 } forbidden
        ? 0
        : Searched.Count(s => forbidden.Any(f => s.Contains(f, StringComparison.Ordinal)));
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
            await EnsureSamplesIngestedAsync(page, Manual, Scan, Garden, Rules, TwoColumnRules, MissionStormCoast, MissionStarTower);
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

        var retrievalRate = results.Count(r => r.RetrievalHit) / (double)results.Count;
        var answerRate = results.Count(r => r.AnswerCorrect) / (double)results.Count;
        var purityCases = results.Where(r => r.TopicPure is not null).ToList();
        var purityRate = purityCases.Count == 0 ? 1.0 : purityCases.Count(r => r.TopicPure == true) / (double)purityCases.Count;

        Assert.True(retrievalRate >= Threshold("E2E_MIN_RETRIEVAL", 0.8), $"Retrieval hit rate {retrievalRate:P0} below threshold. See eval-report.md.");
        Assert.True(answerRate >= Threshold("E2E_MIN_ANSWER", 0.6), $"Answer accuracy {answerRate:P0} below threshold. See eval-report.md.");
        Assert.True(purityRate >= Threshold("E2E_MIN_PURITY", 0.8), $"Topic purity {purityRate:P0} below threshold. See eval-report.md.");
    }

    private static async Task<EvalResult> AskAndCollectAsync(IPage page, EvalCase evalCase)
    {
        await OpenNewConversationAsync(page);

        // Done when the stored answer has replaced the streaming bubble. Waiting for the send
        // button instead races: it is still visible before the server has rendered the busy state.
        var answers = page.Locator("article.message.assistant[data-streaming=false]");
        var previous = evalCase.PreviousQuestions ?? [];
        for (var i = 0; i < previous.Count; i++)
        {
            await AskAsync(page, previous[i]);
            await Expect(answers).ToHaveCountAsync(i + 1, new() { Timeout = (float)AnswerTimeout.TotalMilliseconds });
        }

        var started = DateTime.UtcNow;
        await AskAsync(page, evalCase.Question);
        await Expect(answers).ToHaveCountAsync(previous.Count + 1, new() { Timeout = (float)AnswerTimeout.TotalMilliseconds });
        var answer = answers.Last;
        var text = (await answer.Locator(".text").TextContentAsync() ?? string.Empty).Trim();
        var sources = await answer.Locator(".source-title").AllTextContentsAsync();
        var searched = await answer.Locator(".searched-item").AllTextContentsAsync();
        return new EvalResult(evalCase, text, sources, searched, DateTime.UtcNow - started);
    }

    private static IReadOnlyList<EvalCase> LoadCases()
    {
        var path = Path.Combine(BrowserFixture.RepositoryRoot(), "tests", "e2e", "eval-set.json");
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<EvalCase>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("eval-set.json is empty.");
    }

    private static string PurityMark(EvalResult r) => r.TopicPure switch
    {
        null => "–",
        true => "✅",
        false => $"❌ {r.ForbiddenHits}",
    };

    private static double Threshold(string variable, double fallback) =>
        double.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    private static async Task<string> WriteReportAsync(IReadOnlyList<EvalResult> results)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## RAG-Evaluation mit echten Modellen");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Chat-Modell: `{Environment.GetEnvironmentVariable("CHAT_MODEL") ?? "llama3.2"}`, Embedding-Modell: `{Environment.GetEnvironmentVariable("EMBEDDING_MODEL") ?? "bge-m3"}`");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Richtige Quelle zitiert (bei Ablehnung: keine): **{results.Count(r => r.RetrievalHit)}/{results.Count}**");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Antwortgenauigkeit: **{results.Count(r => r.AnswerCorrect)}/{results.Count}**");
        var pure = results.Where(r => r.TopicPure is not null).ToList();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Themenreinheit (kein fremdes Dokument durchsucht): **{pure.Count(r => r.TopicPure == true)}/{pure.Count}**, fremde Abschnitte gesamt: **{pure.Sum(r => r.ForbiddenHits)}** von {pure.Sum(r => r.Searched.Count)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Durchsuchte Abschnitte pro Frage: **{results.Average(r => r.Searched.Count):0.0}**");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Mittlere Antwortzeit: **{results.Average(r => r.Duration.TotalSeconds):0.0} s**");
        sb.AppendLine();
        sb.AppendLine("| Frage | erwartete Quelle | Quelle | Antwort | Thema rein | Zeit | zitierte Quellen | durchsucht | Antwort (gekürzt) |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            var retrievalMark = r.RetrievalHit ? "✅" : "❌";
            var answer = r.Answer.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
            if (answer.Length > 140)
            {
                answer = answer[..140] + "…";
            }

            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {r.Case.Question} | {(r.Case.ExpectedSource is null ? "(keine, Ablehnung erwartet)" : r.Case.ExpectedSource + (r.Case.ExpectedPage is { } p ? $", S. {p}" : string.Empty))} | {retrievalMark} | {(r.AnswerCorrect ? "✅" : "❌")} | {PurityMark(r)} | {r.Duration.TotalSeconds:0} s | {string.Join("; ", r.Sources)} | {string.Join("; ", r.Searched)} | {answer} |");
        }

        Directory.CreateDirectory(BrowserFixture.ArtifactDirectory);
        var report = sb.ToString();
        await File.WriteAllTextAsync(Path.Combine(BrowserFixture.ArtifactDirectory, "eval-report.md"), report);
        return report;
    }
}
