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
}
