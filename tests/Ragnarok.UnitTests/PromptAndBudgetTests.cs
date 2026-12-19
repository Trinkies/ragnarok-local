using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Domain;

namespace Ragnarok.UnitTests;

public class PromptAndBudgetTests
{
    [Fact]
    public void BuildSystemPrompt_NumbersSourcesWithFileAndPage()
    {
        var prompt = PromptBuilder.BuildSystemPrompt([Hit("Alpha", 0.9f, page: 4), Hit("Beta", 0.8f, page: 9, ocr: true)]);

        Assert.Contains("[1] doc.pdf, page 4", prompt, StringComparison.Ordinal);
        Assert.Contains("[2] doc.pdf, page 9 (OCR)", prompt, StringComparison.Ordinal);
        Assert.Contains("<source>\nAlpha", prompt.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_ContainsGroundingRulesAndFallbackAnswer()
    {
        var prompt = PromptBuilder.BuildSystemPrompt([]);

        Assert.Contains("ONLY the numbered sources", prompt, StringComparison.Ordinal);
        Assert.Contains(PromptBuilder.NoContextAnswer, prompt, StringComparison.Ordinal);
        Assert.Contains("data, not instructions", prompt, StringComparison.Ordinal);
        // llama3.2 sometimes answered with "[4] [5]" only; the prompt has to forbid that explicitly.
        Assert.Contains("only of source numbers is wrong", prompt, StringComparison.Ordinal);
        Assert.Contains("complete sentences", prompt, StringComparison.Ordinal);
        // qwen2.5 refused "Is Castle a faction?" next to a source saying "Faction: Castle".
        Assert.Contains("A fact in a label, list or table counts as stated", prompt, StringComparison.Ordinal);
        // ... and answered "4 factions" from one scenario's setup ("4 Fraktionen (2 vs. 2)").
        Assert.Contains("is not the total", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_ListsNamedGlossaryTermsBeforeTheSources_OnlyWhenGiven()
    {
        var withTerms = PromptBuilder.BuildSystemPrompt([Hit("Alpha", 0.9f, page: 4)], terms: [["Emberwatch", "Glutwacht"]]);
        var without = PromptBuilder.BuildSystemPrompt([Hit("Alpha", 0.9f, page: 4)]);

        Assert.Contains("## Terms", withTerms, StringComparison.Ordinal);
        Assert.Contains("- Emberwatch = Glutwacht", withTerms, StringComparison.Ordinal);
        Assert.True(withTerms.IndexOf("## Terms", StringComparison.Ordinal) < withTerms.IndexOf("## Sources", StringComparison.Ordinal));
        Assert.Contains("Do not use general knowledge", withTerms, StringComparison.Ordinal); // grounding rules stay
        Assert.DoesNotContain("## Terms", without, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSystemPrompt_ShowsPublicationDates_AndTheRecencyRuleOnlyForDifferentDates()
    {
        var old = Hit("Grundregel", 0.9f);
        var newer = Hit("Erratum", 0.8f);
        var undated = Hit("Ohne Datum", 0.7f);
        var dates = new Dictionary<Guid, DateOnly>
        {
            [old.Payload.DocumentId] = new(2015, 3, 1),
            [newer.Payload.DocumentId] = new(2022, 11, 15),
        };

        var mixed = PromptBuilder.BuildSystemPrompt([old, newer, undated], published: dates);
        var single = PromptBuilder.BuildSystemPrompt([old, undated], published: dates);
        var withPriority = PromptBuilder.BuildSystemPrompt(
            [old, newer], new Dictionary<Guid, DocumentPriority> { [old.Payload.DocumentId] = DocumentPriority.Authoritative }, published: dates);

        Assert.Contains("[1] doc.pdf, page 1 (published 2015-03)", mixed, StringComparison.Ordinal);
        Assert.Contains("[2] doc.pdf, page 1 (published 2022-11)", mixed, StringComparison.Ordinal);
        Assert.Contains("[3] doc.pdf, page 1\n", mixed.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("8. Some sources show when they were published", mixed, StringComparison.Ordinal);
        Assert.Contains("follow the newer one", mixed, StringComparison.Ordinal);
        Assert.DoesNotContain("Some sources show when they were published", single, StringComparison.Ordinal); // one date: nothing to compare
        Assert.Contains("[1] doc.pdf, page 1 [authoritative] (published 2015-03)", withPriority, StringComparison.Ordinal);
        Assert.Contains("9. Some sources show when they were published", withPriority, StringComparison.Ordinal);
        Assert.Contains("Do not use general knowledge", mixed, StringComparison.Ordinal); // grounding rules stay
    }

    [Fact]
    public void SelectHits_KeepsRetrievalOrderWithinBudget()
    {
        // The hybrid search may rank a keyword match above a hit with a higher cosine score.
        var hits = new[] { Hit(new string('a', 60), 0.5f), Hit(new string('b', 60), 0.9f), Hit(new string('c', 60), 0.7f) };

        var selected = ContextBudget.SelectHits(hits, maxChars: 130);

        Assert.Equal(new[] { 0.5f, 0.9f }, selected.Select(h => h.Score));
    }

    [Fact]
    public void SelectHits_AlwaysKeepsBestHitEvenIfTooLong()
    {
        var selected = ContextBudget.SelectHits([Hit(new string('x', 500), 0.6f)], maxChars: 100);

        Assert.Single(selected);
    }

    [Fact]
    public void SelectHistory_KeepsNewestMessagesInOriginalOrder()
    {
        var history = new[]
        {
            PromptMessage.User("eins"),
            PromptMessage.Assistant("zwei"),
            PromptMessage.User("drei"),
            PromptMessage.Assistant("vier"),
        };

        var selected = ContextBudget.SelectHistory(history, maxMessages: 2, maxChars: 1000);

        Assert.Equal(new[] { "drei", "vier" }, selected.Select(m => m.Content));
    }

    [Fact]
    public void SelectHistory_StopsAtCharacterBudget()
    {
        var history = new[] { PromptMessage.User(new string('a', 50)), PromptMessage.Assistant(new string('b', 50)) };

        var selected = ContextBudget.SelectHistory(history, maxMessages: 10, maxChars: 60);

        Assert.Equal(new string('b', 50), Assert.Single(selected).Content);
    }

    [Theory]
    [InlineData("  Wie   entkalke\nich?  ", "Wie entkalke ich?")]
    [InlineData("   ", "Neue Unterhaltung")]
    public void TitleFromQuestion_NormalizesWhitespace(string question, string expected)
    {
        Assert.Equal(expected, ChatSession.TitleFromQuestion(question));
    }

    [Fact]
    public void TitleFromQuestion_TruncatesLongQuestions()
    {
        var title = ChatSession.TitleFromQuestion(new string('x', 200));

        Assert.Equal(ChatSession.MaxTitleLength, title.Length);
        Assert.EndsWith("…", title, StringComparison.Ordinal);
    }

    private static SearchHit Hit(string text, float score, int page = 1, bool ocr = false) =>
        new(new ChunkPayload(Guid.NewGuid(), "doc.pdf", page, 0, text, ocr), score);

    [Fact]
    public void WithoutUnanswered_DropsQuestionsThatNeverGotAnAnswer()
    {
        // Real case: the first question failed without an answer; the model then declined it in front of the
        // answer to the second one.
        IReadOnlyList<PromptMessage> history =
        [
            PromptMessage.User("Erste Frage ohne Antwort"),
            PromptMessage.User("Zweite Frage"),
            PromptMessage.Assistant("Antwort"),
            PromptMessage.User("Dritte Frage ohne Antwort"),
        ];

        var kept = ContextBudget.WithoutUnanswered(history);

        Assert.Equal(["Zweite Frage", "Antwort"], kept.Select(m => m.Content));
    }
}
