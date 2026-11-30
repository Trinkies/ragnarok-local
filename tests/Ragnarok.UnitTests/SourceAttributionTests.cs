using Ragnarok.Application.Chat;

namespace Ragnarok.UnitTests;

public class SourceAttributionTests
{
    private static readonly string[] Sources =
    [
        "Der K3 fordert das Entkalken nach 200 Bezügen an. Das Programm dauert etwa 25 Minuten.",
        "Füllen Sie den Wassertank bis zur Markierung MAX (1,8 Liter) mit frischem Wasser.",
        "WARTUNGSPROTOKOLL Härtegrad gemessen: 18 °dH. 02.05.2026 Dichtung der Brühgruppe getauscht.",
    ];

    [Theory]
    [InlineData("Nach 200 Bezügen [1].", new[] { 1 })]
    [InlineData("Siehe [1][3].", new[] { 1, 3 })]
    [InlineData("Siehe [2, 3].", new[] { 2, 3 })]
    [InlineData("Quelle [7] gibt es nicht, [2] schon.", new[] { 2 })]
    public void UsedSources_ExplicitCitations_AreUsedAsIs(string answer, int[] expected)
    {
        Assert.Equal(expected.OrderBy(n => n), SourceAttribution.UsedSources(answer, Sources).OrderBy(n => n));
    }

    [Theory]
    [InlineData("Das Entkalkungsprogramm dauert etwa 25 Minuten.", 1)]
    [InlineData("Laut Wartungsprotokoll wurde ein Härtegrad von 18 °dH gemessen.", 3)]
    [InlineData("Die Dichtung der Brühgruppe wurde am 02.05.2026 getauscht.", 3)]
    public void UsedSources_WithoutMarkers_FindsChunkContainingTheAnswer(string answer, int expected)
    {
        Assert.Equal(new[] { expected }, SourceAttribution.UsedSources(answer, Sources));
    }

    [Fact]
    public void UsedSources_Refusal_HasNoSources()
    {
        Assert.Empty(SourceAttribution.UsedSources(PromptBuilder.NoContextAnswer + " [1]", Sources));
    }

    [Fact]
    public void UsedSources_UnrelatedAnswer_HasNoSources()
    {
        Assert.Empty(SourceAttribution.UsedSources("Die Kaffeemaschine wurde von Melitta Bentz erfunden.", Sources));
    }

    [Fact]
    public void KeyTerms_KeepsNumbersAndLongWordsOnly()
    {
        var terms = SourceAttribution.KeyTerms("Der Tank fasst 1,8 Liter am 02.05.2026.");

        Assert.Equal(new[] { "02.05.2026", "1,8", "fasst", "liter" }, terms.OrderBy(t => t, StringComparer.Ordinal));
    }
}
