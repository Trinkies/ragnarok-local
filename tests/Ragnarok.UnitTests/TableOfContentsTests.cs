using Ragnarok.Application.Ingestion;

namespace Ragnarok.UnitTests;

public sealed class TableOfContentsTests
{
    private const string ContentsPage = """
        Fjordhaven Traders – Rules of Play
        Fictional demo document for ragnarok-local.

        Contents
        Overview and Components ............................ 2
        Setup .............................................. 2
        Playing a Round .................................... 3
        End of the Game and Scoring ........................ 4
        Rules Clarifications ............................... 4
        """;

    [Theory]
    [InlineData("Setup ........ 2", "Setup", 2)]
    [InlineData("3.2 Aktionsphase ……… 14", "3.2 Aktionsphase", 14)]
    [InlineData("Scoring          22", "Scoring", 22)]
    [InlineData("Spielende ····· 9", "Spielende", 9)]
    public void Parse_RecognisesEntries(string line, string title, int page)
    {
        var entry = TableOfContents.Parse(line);

        Assert.NotNull(entry);
        Assert.Equal(page, entry.Value.Page);
        Assert.Equal(title, entry.Value.Title);
    }

    [Theory]
    [InlineData("Die Garantie beträgt 24 Monate.")]
    [InlineData("Kinder unter 8")]
    [InlineData("14.03.2026 Entkalkung durchgeführt")]
    [InlineData("........ 4")]
    public void Parse_IgnoresOrdinaryLines(string line) => Assert.Null(TableOfContents.Parse(line));

    [Fact]
    public void RemoveEntries_ContentsPage_KeepsTitleDropsEntriesAndHeading()
    {
        var cleaned = TableOfContents.RemoveEntries(ContentsPage);

        Assert.Contains("Fjordhaven Traders – Rules of Play", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("Scoring", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("Contents", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveEntries_TextPageWithAFewNumbers_IsUnchanged()
    {
        const string page = """
            2. Technische Daten
            Wassertank       1,8 l
            Bohnenbehälter   250 g
            Leistung         1450
            Der K3 fordert das Entkalken nach 200 Bezügen oder spätestens alle drei Monate.
            Bei sehr hartem Wasser empfehlen wir, alle 120 Bezüge zu entkalken.
            Die Tresterschale fasst Trester von etwa 12 Bezügen und wird täglich geleert.
            """;

        Assert.Equal(page, TableOfContents.RemoveEntries(page));
    }

    [Fact]
    public void IsContentsPage_NeedsPageNumbersThatDoNotGoBackwards()
    {
        var table = new[] { ("Stufe 1", 30), ("Stufe 2", 25), ("Stufe 3", 20), ("Stufe 4", 15) };
        var contents = new[] { ("Setup", 2), ("Round", 3), ("Actions", 3), ("Scoring", 4) };

        Assert.False(TableOfContents.IsContentsPage(table, nonEmptyLines: 4));
        Assert.True(TableOfContents.IsContentsPage(contents, nonEmptyLines: 6));
        Assert.False(TableOfContents.IsContentsPage(contents, nonEmptyLines: 20)); // entries are only a small part of the page
    }

    [Fact]
    public void RemoveEntries_TwoColumnsOfEntriesOnTheSameLines_IsAContentsPage()
    {
        // Real case (shape only, titles made up): the left and the right column share their lines, so no line was a
        // single entry; the page stayed in the index and its heading "INHALTSVERZEICHNIS" was carried to the next page.
        const string page = """
                                     INHALTSVERZEICHNIS

            Einleitung ..................... 5        Solo-Regeln ................... 48
                                                         Gegner im Solospiel ........ 48
            Material ....................... 6        Handel ........................ 52
            Szenarien ..................... 10
               Siegbedingungen ............ 11        Kampagne ...................... 53
            Spielaufbau ................... 12        Erweiterungen mit neuen
            Rundenablauf .................. 15           Völkern .................... 70
            Platzieren und Entdecken von Orts-           Städte ................... 76
                  markern ................. 35           Minen .................... 76
            """;

        var cleaned = TableOfContents.RemoveEntries(page);

        Assert.DoesNotContain("INHALTSVERZEICHNIS", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("Rundenablauf", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("Städte", cleaned, StringComparison.Ordinal);
    }
}
