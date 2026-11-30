using System.Text;

namespace Ragnarok.Application.Ingestion;

/// <summary>
/// Splits page text into overlapping chunks. Cuts prefer paragraph breaks, then sentence ends,
/// then whitespace, so a chunk rarely ends mid-word. Chunking per page keeps page citations exact.
/// </summary>
public static class TextChunker
{
    public static IReadOnlyList<string> Split(string text, int maxChars, int overlap, int minChunkLength = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 50);
        ArgumentOutOfRangeException.ThrowIfNegative(overlap);
        if (overlap >= maxChars / 2)
        {
            throw new ArgumentOutOfRangeException(nameof(overlap), "Overlap must be less than half the chunk size.");
        }

        var normalized = Normalize(text);
        var chunks = new List<string>();
        if (normalized.Length == 0)
        {
            return chunks;
        }

        var start = 0;
        while (start < normalized.Length)
        {
            var hardEnd = Math.Min(start + maxChars, normalized.Length);
            var end = hardEnd == normalized.Length ? hardEnd : FindCut(normalized, start, hardEnd);

            var chunk = normalized[start..end].Trim();
            if (chunk.Length >= minChunkLength)
            {
                chunks.Add(chunk);
            }

            if (end >= normalized.Length)
            {
                break;
            }

            // Step back by the overlap, but always make progress.
            var next = end - overlap;
            start = next > start ? Math.Min(AdvanceToWordStart(normalized, next), end) : end;
        }

        return chunks;
    }

    /// <summary>Collapses runs of spaces, keeps single line breaks and paragraph breaks.</summary>
    internal static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        var newlines = 0;
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            var ch = raw == '\t' || raw == ' ' ? ' ' : raw;
            if (ch == '\n')
            {
                newlines++;
                pendingSpace = false;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = true;
                continue;
            }

            if (sb.Length > 0)
            {
                if (newlines >= 2)
                {
                    sb.Append("\n\n");
                }
                else if (newlines == 1)
                {
                    sb.Append('\n');
                }
                else if (pendingSpace)
                {
                    sb.Append(' ');
                }
            }

            newlines = 0;
            pendingSpace = false;
            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static int FindCut(string text, int start, int hardEnd)
    {
        // Search only the last third of the window so chunks stay reasonably full.
        var windowStart = start + ((hardEnd - start) * 2 / 3);

        var paragraph = text.LastIndexOf("\n\n", hardEnd - 1, hardEnd - windowStart, StringComparison.Ordinal);
        if (paragraph > start)
        {
            return paragraph;
        }

        for (var i = hardEnd - 1; i > windowStart; i--)
        {
            if (IsSentenceEnd(text, i))
            {
                return i + 1;
            }
        }

        for (var i = hardEnd - 1; i > windowStart; i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }

        return hardEnd;
    }

    private static bool IsSentenceEnd(string text, int i)
    {
        var ch = text[i];
        if (ch is not ('.' or '!' or '?' or ':'))
        {
            return false;
        }

        return i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]);
    }

    private static int AdvanceToWordStart(string text, int position)
    {
        var i = position;
        while (i < text.Length && i > 0 && !char.IsWhiteSpace(text[i - 1]))
        {
            i++;
        }

        return i;
    }
}
