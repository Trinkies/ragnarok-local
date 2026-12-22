using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Options;

namespace Ragnarok.UnitTests;

public sealed class SectionSplitterTests
{
    [Theory]
    [InlineData("3. Wände und Dach")]
    [InlineData("4. Pflege und Garantie")]
    [InlineData("2.1 Fundament vorbereiten")]
    [InlineData("2.1. Fundament vorbereiten")]
    [InlineData("WARTUNGSPROTOKOLL")]
    [InlineData("TECHNISCHE DATEN")]
    public void IsHeading_NumberedOrCapitalShortLines_True(string line) =>
        Assert.True(SectionSplitter.IsHeading(line));

    [Theory]
    [InlineData("")]
    [InlineData("14.03.2026 Entkalkt, Dichtung getauscht")]
    [InlineData("29. November 2026")]
    [InlineData("2 Personen und ein Akkuschrauber genügen.")]
    [InlineData("2 Personen und ein Akkuschrauber")]
    [InlineData("Die Garantie beträgt 10 Jahre auf das Holz.")]
    [InlineData("Hinweis:")]
    [InlineData("3. Dann die Dachplatten von unten nach oben auflegen und jede Platte verschrauben")]
    [InlineData("OK")]
    public void IsHeading_DatesSentencesAndFragments_False(string line) =>
        Assert.False(SectionSplitter.IsHeading(line));

    [Fact]
    public void Split_TwoHeadingsOnOnePage_KeepsTopicsApart()
    {
        const string page = """
            Die Dachneigung beträgt 15 Grad.
            4. Pflege und Garantie
            Die Garantie beträgt 10 Jahre.
            """;

        var sections = SectionSplitter.Split("3. Wände und Dach\n" + page, carriedHeading: null);

        Assert.Equal(2, sections.Count);
        Assert.Equal("3. Wände und Dach", sections[0].Heading);
        Assert.Contains("15 Grad", sections[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Garantie", sections[0].Text, StringComparison.Ordinal);
        Assert.Equal("4. Pflege und Garantie", sections[1].Heading);
        Assert.Contains("10 Jahre", sections[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Split_WrappedSetupSteps_AreNoHeadings()
    {
        // Real case (text made up): every setup step of a rulebook became a heading, so "Im Grundspiel gibt es drei
        // Fraktionen" lost its step and the step list fell apart into chunks of two lines.
        const string page = """
            VORBEREITUNG
            1. Wählt ein Szenario aus dem Szenarioheft.
            2. Wählt eure Fraktionen aus den zur Verfügung
               stehenden aus. Im Grundspiel gibt es drei.
            3. Bestimmt einen eurer Fraktionshelden zu eurem
               Haupthelden.
            17. Teilt die neutralen Einheiten nach ihrem

                
                Rang in 4 Stapel auf.
            4. Spielablauf
            Gespielt wird im Uhrzeigersinn.
            """;

        var sections = SectionSplitter.Split(page, carriedHeading: null);

        Assert.Equal(["VORBEREITUNG", "4. Spielablauf"], sections.Select(s => s.Heading));
        Assert.Contains("2. Wählt eure Fraktionen aus den zur Verfügung\n   stehenden aus.", sections[0].Text, StringComparison.Ordinal);
        Assert.Contains("17. Teilt", sections[0].Text, StringComparison.Ordinal);
        Assert.Equal("4. Spielablauf", SectionSplitter.LastHeading(page, null));
        Assert.Equal("VORBEREITUNG", SectionSplitter.LastHeading(page[..page.IndexOf("4. Spielablauf", StringComparison.Ordinal)], null));
    }

    [Fact]
    public void Split_LabelBetweenTwoItemsOfAList_IsNoHeading()
    {
        // Real case (shape only, text made up): an expansion marker beside a list of round steps. As a heading it
        // cut the list in two, and an answer about the round stopped after the first half.
        const string page = """
            RUNDENABLAUF
            Ungerade Runden sind Erntrunden:
                 ▷ Alle erhalten Gold aus ihren Minen
                   und Dörfern.
                STURMKÜSTE-ERWEITERUNG

                 ▷ Zieht eine Sturmkarte.
            Gerade Runden sind Sternrunden.
            """;

        var section = Assert.Single(SectionSplitter.Split(page, null));

        Assert.Equal("RUNDENABLAUF", section.Heading);
        Assert.Contains("Gerade Runden sind Sternrunden.", section.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Split_HeadingWithSpaceAboveIt_BetweenTwoLists_StaysAHeading()
    {
        const string page = """
                •   Jede Partie hat zwei Teile.

                  KAMPAGNE
                •   Jede Kampagne hat drei Kapitel.
            """;

        Assert.Equal(["KAMPAGNE"], SectionSplitter.Split(page, "ÜBERSICHT").Skip(1).Select(s => s.Heading));
    }

    [Fact]
    public void Split_NumberedCalloutsOfAFigure_AreNoHeadings()
    {
        // Real case (shape only): the legend under a card illustration became the heading of the next page.
        const string page = """
            RUNDENABLAUF
            Zu Beginn jeder Runde dreht ihr alle Marker um.
                   1. Name                  3. Effekt
                   2. Hintergrund
            """;

        Assert.Equal("RUNDENABLAUF", Assert.Single(SectionSplitter.Split(page, null)).Heading);
        Assert.Equal("RUNDENABLAUF", SectionSplitter.LastHeading(page, null));
        Assert.Equal("3. Dach", SectionSplitter.LastHeading("2. Wände\nText.\n3. Dach\nText.", null));
    }

    [Fact]
    public void Split_TextBeforeFirstHeading_BelongsToCarriedHeading()
    {
        var sections = SectionSplitter.Split("Fortsetzung von Seite 1.\n5. Störungen\nText.", "4. Reinigung");

        Assert.Equal("4. Reinigung", sections[0].Heading);
        Assert.Equal("5. Störungen", sections[1].Heading);
    }

    [Fact]
    public void LastHeading_HeadingAsLastLine_IsCarriedToNextPage()
    {
        Assert.Equal("6. Garantie", SectionSplitter.LastHeading("Text.\n6. Garantie\n", "5. Störungen"));
        Assert.Equal("5. Störungen", SectionSplitter.LastHeading("Nur Text.", "5. Störungen"));
    }

    [Fact]
    public void DocumentTitle_FirstLineOrFileName()
    {
        Assert.Equal("Nordlicht K3 – Bedienungsanleitung",
            SectionSplitter.DocumentTitle("\n  Nordlicht K3 – Bedienungsanleitung\nText", "handbuch.pdf"));
        Assert.Equal("scan", SectionSplitter.DocumentTitle("Dies ist ein langer Satz am Anfang.", "scan.pdf"));
        Assert.Equal("scan", SectionSplitter.DocumentTitle("", "scan.pdf"));
    }

    [Fact]
    public void ContextHeader_CombinesTitleAndHeading()
    {
        Assert.Equal("Gartenhaus › 4. Pflege", SectionSplitter.ContextHeader("Gartenhaus", "4. Pflege"));
        Assert.Equal("Gartenhaus", SectionSplitter.ContextHeader("Gartenhaus", null));
        Assert.Equal("WARTUNGSPROTOKOLL", SectionSplitter.ContextHeader("WARTUNGSPROTOKOLL", "WARTUNGSPROTOKOLL"));
    }

    [Fact]
    public void IndexProfile_ChangesWithChunkSettings()
    {
        var baseline = new RagOptions().IndexProfile();

        Assert.Equal(baseline, new RagOptions().IndexProfile());
        Assert.NotEqual(baseline, new RagOptions { ChunkSize = 800 }.IndexProfile());
        Assert.Contains($"keywords-v{KeywordEncoder.Version}", baseline, StringComparison.Ordinal);
        Assert.Contains($"v{SectionSplitter.Version}", baseline, StringComparison.Ordinal);
    }

    [Fact]
    public void Split_ShortTitleAtTheTopOfAPage_ReplacesTheCarriedHeading()
    {
        // Real case (shape only, text made up): the previous page ended with a box label from its right column. The
        // next page starts with its own title in normal case, which was no heading, so the whole page ran under the
        // box label and a question about turns was answered from an example of a round.
        const string page = """
            Zugfolge

            Nach dem Rundenbeginn zieht jede Person reihum.
            Danach beginnt die nächste Runde.
            """;

        var sections = SectionSplitter.Split(page, carriedHeading: "KÜSTEN-ERWEITERUNG");

        Assert.Equal("Zugfolge", Assert.Single(sections).Heading);
        Assert.Equal("Zugfolge", SectionSplitter.LastHeading(page, "KÜSTEN-ERWEITERUNG"));
    }

    [Theory]
    [InlineData("Zugfolge\nNach dem Rundenbeginn zieht jede Person reihum.")] // no blank line after it
    [InlineData("Weiter geht es wie folgt.\n\nNach dem Rundenbeginn zieht jede Person reihum.")] // a sentence
    [InlineData("Text davor\nZugfolge\n\nNach dem Rundenbeginn zieht jede Person reihum.")] // not the first line
    public void Split_OtherLinesInNormalCase_KeepTheCarriedHeading(string page)
    {
        Assert.All(SectionSplitter.Split(page, "SPIELABLAUF"), s => Assert.Equal("SPIELABLAUF", s.Heading));
    }
}
