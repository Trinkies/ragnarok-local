using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;

namespace Ragnarok.UnitTests;

public sealed class SectionExpansionTests
{
    private static readonly Guid Doc = Guid.NewGuid();

    [Fact]
    public void Join_LeavesOutTheOverlapRepeatedByTheChunker()
    {
        Assert.Equal(
            "Erster Satz. Zweiter Satz mit etwas Text darin.\nDritter Satz.",
            SectionExpansion.Join("Erster Satz. Zweiter Satz mit etwas Text darin.", "Zweiter Satz mit etwas Text darin.\nDritter Satz."));
        Assert.Equal("Ende.\nAnfang ohne Überlappung.", SectionExpansion.Join("Ende.", "Anfang ohne Überlappung."));
    }

    [Fact]
    public void Merge_StopsAtTheCharacterLimit_NearestNeighboursFirst()
    {
        var hit = new SearchHit(Chunk(5, new string('b', 100)), 0.6f);
        var neighbours = new[] { Chunk(3, new string('x', 100)), Chunk(4, new string('a', 100)), Chunk(6, new string('c', 100)) };

        var (merged, covered) = SectionExpansion.Merge(hit, neighbours, maxChars: hit.Payload.Text.Length + 210);

        Assert.Equal([4, 5, 6], covered.Order());
        Assert.DoesNotContain("x", merged.Payload.Text, StringComparison.Ordinal);
        Assert.Equal(5, merged.Payload.ChunkIndex);
        Assert.Equal(0.6f, merged.Score);
    }

    [Fact]
    public void Merge_WithoutNeighboursOfTheSameSection_ReturnsTheHit()
    {
        var hit = new SearchHit(Chunk(5, "Text"), 0.6f);

        var (merged, covered) = SectionExpansion.Merge(hit, [Chunk(6, "Anderes", head: "Heft › ANDERS"), Chunk(4, "Vorseite", page: 69)], 3000);

        Assert.Same(hit, merged);
        Assert.Equal([5], covered);
    }

    [Fact]
    public void NeighbourIndices_StayAtOrAboveZero() =>
        Assert.Equal([0, 2, 3, 4], SectionExpansion.NeighbourIndices(new SearchHit(Chunk(1, "T"), 1f)));

    private static ChunkPayload Chunk(int index, string body, int page = 70, string head = "Heft › FRAKTIONEN") =>
        new(Doc, "heft.pdf", page, index, head + "\n" + body, false);
}
