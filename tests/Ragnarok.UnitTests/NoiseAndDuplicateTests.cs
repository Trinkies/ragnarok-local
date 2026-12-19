using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Ingestion;

namespace Ragnarok.UnitTests;

public sealed class PageNoiseTests
{
    [Fact]
    public void Clean_RemovesDotLeadersInsideLinesAndLinesOfOnlyLeaders()
    {
        // Real case: a contents page in two columns that the contents filter does not recognise,
        // and a form page with blank lines to fill in.
        const string page = """
            2. Konfliktmodus .................................... 4
            Abhandeln besonderer Ereignisse…………… 19
            • ............................................. Fraktion(en)
            • ..................................................
            ......................................... 12
            """;

        var lines = PageNoise.Clean(page).Split('\n');

        Assert.Equal(["2. Konfliktmodus 4", "Abhandeln besonderer Ereignisse 19", "• Fraktion(en)"], lines);
    }

    [Theory]
    [InlineData("Er zögerte ... und ging.")]
    [InlineData("Das war's…")]
    [InlineData("Wenn a > b, gewinnt der Angreifer.")]
    [InlineData("Stärke>5 zählt doppelt")]
    [InlineData("Version 2.1.3 ist aktuell.")]
    public void Clean_LeavesOrdinaryTextAlone(string line) => Assert.Equal(line, PageNoise.Clean(line));

    [Theory]
    [InlineData("Erhalte 10 Gold> 3 BuildMat> 1 Valuable>", "Erhalte 10 [Gold] 3 [BuildMat] 1 [Valuable]")]
    [InlineData("„Luftwesen beschwören“ mit <SpellPower> 2.", "„Luftwesen beschwören“ mit [SpellPower] 2.")]
    [InlineData("2 UnitBronze> -Einheiten", "2 [UnitBronze] -Einheiten")]
    [InlineData("Werft jeweils 2 <ReDie>.", "Werft jeweils 2 [ReDie].")]
    public void Clean_TurnsIconFontPlaceholdersIntoSymbols(string line, string expected) =>
        Assert.Equal(expected, PageNoise.Clean(line));

    [Theory]
    [InlineData("Einheiten unter dem Kom-\nmando von Kapitänen.", "Einheiten unter dem Kommando\nvon Kapitänen.")]
    [InlineData("Fraktion: Naturverbunde-\nne Einheiten unter der", "Fraktion: Naturverbundene\nEinheiten unter der")]
    [InlineData("die Expertenef-\nfekte", "die Experteneffekte\n")]
    public void Clean_JoinsWordsHyphenatedAtTheLineBreak(string text, string expected) =>
        Assert.Equal(expected, PageNoise.Clean(text));

    [Theory]
    [InlineData("Ein-\nund Ausgang")]                       // the hyphen stands for "-gang"
    [InlineData("Enthält die Moorbund-\nFraktion: Dämonen")] // upper case: maybe a compound, maybe another block
    [InlineData("Der Kraftfeld-\nein Zauber")]              // a word of its own, from the next text block
    [InlineData("Bau-, Bevölkerungs- oder\nZauberbuchmarker")]
    [InlineData("Seite 3 -\nweiter")]
    public void Clean_KeepsOtherHyphensAtTheLineEnd(string text) => Assert.Equal(text, PageNoise.Clean(text));

    [Fact]
    public void IndexProfile_ContainsNoiseVersion() =>
        Assert.Contains($"noise-v{PageNoise.Version}", new Ragnarok.Application.Options.RagOptions().IndexProfile(), StringComparison.Ordinal);
}

public sealed class NearDuplicatesTests
{
    private const string Boilerplate =
        "Dieser Modus erfordert mindestens eine Erweiterung und 4 Fraktionen, um jeweils eine Allianz von 2 Fraktionen gegen die anderen 2 Fraktionen zu bilden.";

    [Fact]
    public void Remove_KeepsOnlyTheBestOfTheSameSentenceFromSeveralBooklets()
    {
        // Real case: four of six context slots held this sentence from four mission books.
        var hits = new[]
        {
            Hit("FESTUNG › ALLIANZMODUS\n" + Boilerplate, 0.62f),
            Hit("STERNENTURM › ALLIANZMODUS\n" + Boilerplate, 0.62f),
            Hit("ANLEITUNG › ERWEITERUNGEN\nDie Erweiterungen bringen neue Fraktionen: Moorbund, Glutwacht, Buchten und Sternenturm.", 0.61f),
            Hit("BURG › ALLIANZMODUS\n" + Boilerplate.Replace("2 Fraktionen zu bilden", "2 Fraktionen zu bilden (siehe S. 4)", StringComparison.Ordinal), 0.60f),
        };

        var kept = NearDuplicates.Remove(hits);

        Assert.Equal(2, kept.Count);
        Assert.StartsWith("FESTUNG", kept[0].Payload.Text, StringComparison.Ordinal);
        Assert.StartsWith("ANLEITUNG", kept[1].Payload.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Remove_KeepsSimilarButDifferentRules()
    {
        var hits = new[]
        {
            Hit("A › STARTRESSOURCEN\nJede Fraktion erhält 10 Gold, 3 Baumaterial und 1 Wertgegenstand.", 0.6f),
            Hit("B › STARTRESSOURCEN\nJede Fraktion erhält 15 Gold, 2 Baumaterial und 2 Wertgegenstände, dazu eine Zauberkarte.", 0.6f),
        };

        Assert.Equal(2, NearDuplicates.Remove(hits).Count);
    }

    [Fact]
    public void Body_IgnoresTheContextHeaderOnly()
    {
        Assert.Equal("Text", NearDuplicates.Body("Titel › Kapitel\nText"));
        Assert.Equal("Erste Zeile\nText", NearDuplicates.Body("Erste Zeile\nText"));
    }

    private static SearchHit Hit(string text, float score) =>
        new(new ChunkPayload(Guid.NewGuid(), "heft.pdf", 1, 0, text, false), score);
}

public sealed class QueryRewriterTests
{
    [Fact]
    public void BuildPrompt_FirstQuestion_IsNull() => Assert.Null(QueryRewriter.BuildPrompt([], "Welche Fraktionen gibt es?"));

    [Fact]
    public void BuildPrompt_ListsOnlyTheLastPreviousQuestions()
    {
        var prompt = QueryRewriter.BuildPrompt(["F1", "F2", "F3", "F4\nmit Umbruch"], "Und das?")!;

        Assert.Equal("system", prompt[0].Role);
        Assert.Equal("Previous questions:\n- F2\n- F3\n- F4 mit Umbruch\n\nFollow-up question: Und das?", prompt[1].Content.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Welche Fraktionen gibt es in Bay?", "Welche Fraktionen gibt es in Bay?")]
    [InlineData("  \"Fraktionen in Starspire\"  ", "Fraktionen in Starspire")]
    [InlineData("Query: Fraktionen in Starspire\nThis resolves 'it'.", "Fraktionen in Starspire")]
    [InlineData("", "Original?")]
    [InlineData("Dazu finde ich in den hochgeladenen Dokumenten keine Information.", "Original?")]
    public void ParseReply_ExtractsTheQueryOrFallsBack(string reply, string expected) =>
        Assert.Equal(expected, QueryRewriter.ParseReply(reply, "Original?"));

    [Fact]
    public void ParseReply_LongReplyIsAnAnswer_FallsBack() =>
        Assert.Equal("Original?", QueryRewriter.ParseReply(new string('x', QueryRewriter.MaxQueryLength + 1), "Original?"));
}

public sealed class DiversityTests
{
    private static readonly Guid FanGuide = Guid.NewGuid();
    private static readonly Guid Rulebook = Guid.NewGuid();

    [Fact]
    public void LimitPerDocument_LeavesRoomForOtherDocuments_KeepsOrder()
    {
        // Real case: "Wie wird das Spiel aufgebaut?" filled all six slots from the fan guide,
        // the setup page of the official rulebook was left out.
        var hits = Enumerable.Range(0, 6).Select(i => Hit(FanGuide, i)).Append(Hit(Rulebook, 7)).ToList();

        var chosen = Diversity.LimitPerDocument(hits, maxPerDocument: 4, topK: 6);

        // Four from the fan guide, then the rulebook, then the fifth fan guide chunk fills the last slot; original order.
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 7 }, chosen.Select(h => h.Payload.ChunkIndex));
    }

    [Fact]
    public void LimitPerDocument_SingleDocument_StillFillsAllSlots()
    {
        var hits = Enumerable.Range(0, 8).Select(i => Hit(FanGuide, i)).ToList();

        Assert.Equal(6, Diversity.LimitPerDocument(hits, maxPerDocument: 4, topK: 6).Count);
    }

    [Fact]
    public void LimitPerDocument_ZeroIsNoLimit() =>
        Assert.All(Diversity.LimitPerDocument(Enumerable.Range(0, 8).Select(i => Hit(FanGuide, i)).Append(Hit(Rulebook, 9)).ToList(), 0, 6),
            h => Assert.Equal(FanGuide, h.Payload.DocumentId));

    private static SearchHit Hit(Guid document, int chunk) =>
        new(new ChunkPayload(document, "heft.pdf", 1, chunk, $"Text {chunk}", false), 0.6f);
}

public sealed class GlossaryTests
{
    [Fact]
    public void Parse_AcceptsEqualsCommaAndSemicolon_IgnoresSingleTerms()
    {
        var groups = Ragnarok.Domain.Glossary.Parse("Emberwatch = Glutwacht\nBay, Buchten; Bucht\n\nSternenturm\nstarspire = Sternenturm");

        Assert.Equal(3, groups.Count);
        Assert.Equal(["Bay", "Buchten", "Bucht"], groups[1]);
        Assert.Equal(["starspire", "Sternenturm"], groups[2]);
    }

    [Fact]
    public void Expand_AddsTheOtherTermsOfNamedGroups_WholeWordsOnly()
    {
        var groups = Ragnarok.Domain.Glossary.Parse("Bay = Buchten\nStarspire = Sternenturm\nEmberwatch = Glutwacht");

        var (query, matched) = GlossaryExpansion.Expand("Was ist mit bay und Starspire?", groups);
        var (unchanged, none) = GlossaryExpansion.Expand("Was ist ein Bayonet?", groups);
        var (already, _) = GlossaryExpansion.Expand("Emberwatch oder Glutwacht?", groups);

        Assert.Equal("Was ist mit bay und Starspire? (Buchten, Sternenturm)", query);
        Assert.Equal(2, matched.Count);
        Assert.Equal("Was ist ein Bayonet?", unchanged);
        Assert.Empty(none);
        Assert.Equal("Emberwatch oder Glutwacht?", already);
    }
}
