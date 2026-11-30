using Ragnarok.Application.Ingestion;

namespace Ragnarok.UnitTests;

public class TextChunkerTests
{
    [Fact]
    public void Split_EmptyOrWhitespace_ReturnsNoChunks()
    {
        Assert.Empty(TextChunker.Split("", 200, 20));
        Assert.Empty(TextChunker.Split("  \n\t \f ", 200, 20));
    }

    [Fact]
    public void Split_ShortText_ReturnsSingleTrimmedChunk()
    {
        var chunks = TextChunker.Split("  Ein kurzer Satz.  ", 200, 20);

        Assert.Equal(new[] { "Ein kurzer Satz." }, chunks);
    }

    [Fact]
    public void Split_LongText_NoChunkExceedsMaximum()
    {
        var text = string.Join(' ', Enumerable.Range(1, 400).Select(i => $"Satz Nummer {i} endet hier."));

        var chunks = TextChunker.Split(text, 300, 50);

        Assert.True(chunks.Count > 5);
        Assert.All(chunks, c => Assert.True(c.Length <= 300, $"Chunk too long: {c.Length}"));
    }

    [Fact]
    public void Split_LongText_CutsAtSentenceEnd()
    {
        var text = string.Join(' ', Enumerable.Range(1, 100).Select(i => $"Das ist Satz {i}."));

        var chunks = TextChunker.Split(text, 200, 30);

        Assert.All(chunks.Take(chunks.Count - 1), c => Assert.EndsWith(".", c, StringComparison.Ordinal));
    }

    [Fact]
    public void Split_LongText_ConsecutiveChunksOverlap()
    {
        var text = string.Join(' ', Enumerable.Range(1, 100).Select(i => $"Wort{i}"));

        var chunks = TextChunker.Split(text, 120, 30);

        for (var i = 1; i < chunks.Count; i++)
        {
            var firstWordOfNext = chunks[i].Split(' ')[0];
            Assert.Contains(firstWordOfNext, chunks[i - 1], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Split_LongText_LosesNoWords()
    {
        var words = Enumerable.Range(1, 500).Select(i => $"w{i}").ToList();

        var chunks = TextChunker.Split(string.Join(' ', words), 150, 25);

        var seen = chunks.SelectMany(c => c.Split(' ')).ToHashSet();
        Assert.All(words, w => Assert.Contains(w, seen));
    }

    [Fact]
    public void Split_PrefersParagraphBreak()
    {
        var first = new string('a', 10) + " " + string.Join(' ', Enumerable.Repeat("erster", 20));
        var text = first + "\n\n" + string.Join(' ', Enumerable.Repeat("zweiter", 30));

        var chunks = TextChunker.Split(text, first.Length + 20, 10);

        Assert.Equal(first, chunks[0]);
    }

    [Fact]
    public void Split_DropsChunksShorterThanMinimum()
    {
        var chunks = TextChunker.Split("12", 200, 20, minChunkLength: 10);

        Assert.Empty(chunks);
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(200, 100)]
    [InlineData(200, -1)]
    public void Split_InvalidArguments_Throw(int maxChars, int overlap)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TextChunker.Split("text", maxChars, overlap));
    }

    [Fact]
    public void Normalize_CollapsesSpacesButKeepsParagraphs()
    {
        var normalized = TextChunker.Normalize("Titel\r\n\r\n\r\nErste   Zeile\n  zweite\tZeile ");

        Assert.Equal("Titel\n\nErste Zeile\nzweite Zeile", normalized);
    }
}
