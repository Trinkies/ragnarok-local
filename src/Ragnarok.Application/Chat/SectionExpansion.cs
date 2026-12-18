using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Joins a hit with the neighbouring chunks of its section. A list that runs over several chunks ("seven
/// expansions, each with its faction") is otherwise cut where the chunk ends: the search finds one or two of
/// the chunks and the model names only the factions it was shown. Neighbours count only when they are on the
/// same page and carry the same context header, i.e. the same section.
/// </summary>
public static class SectionExpansion
{
    /// <summary>How far to look on either side of a hit; a section on one page rarely has more chunks.</summary>
    public const int Radius = 3;

    /// <summary>Chunk indices to load for <paramref name="hit"/>.</summary>
    public static IReadOnlyList<int> NeighbourIndices(SearchHit hit) =>
        Enumerable.Range(hit.Payload.ChunkIndex - Radius, (2 * Radius) + 1)
            .Where(i => i >= 0 && i != hit.Payload.ChunkIndex)
            .ToList();

    /// <summary>
    /// The hit with its section's neighbours, nearest first, as long as the text stays within
    /// <paramref name="maxChars"/>. Returns the merged hit and the chunk indices it now covers.
    /// </summary>
    public static (SearchHit Hit, IReadOnlyList<int> Covered) Merge(SearchHit hit, IReadOnlyList<ChunkPayload> neighbours, int maxChars)
    {
        var header = Header(hit.Payload.Text);
        var section = neighbours
            .Where(c => c.DocumentId == hit.Payload.DocumentId && c.PageNumber == hit.Payload.PageNumber && Header(c.Text) == header)
            .Append(hit.Payload)
            .GroupBy(c => c.ChunkIndex)
            .ToDictionary(g => g.Key, g => g.First());

        var first = hit.Payload.ChunkIndex;
        var last = first;
        var length = hit.Payload.Text.Length;
        while (true)
        {
            var before = section.GetValueOrDefault(first - 1);
            var after = section.GetValueOrDefault(last + 1);
            var grew = false;
            if (after is not null && length + Body(after.Text).Length <= maxChars)
            {
                last++;
                length += Body(after.Text).Length;
                grew = true;
            }

            if (before is not null && length + Body(before.Text).Length <= maxChars)
            {
                first--;
                length += Body(before.Text).Length;
                grew = true;
            }

            if (!grew)
            {
                break;
            }
        }

        if (first == last)
        {
            return (hit, [hit.Payload.ChunkIndex]);
        }

        var text = Body(section[first].Text);
        for (var i = first + 1; i <= last; i++)
        {
            text = Join(text, Body(section[i].Text));
        }

        var merged = hit with { Payload = hit.Payload with { Text = header + "\n" + text } };
        return (merged, Enumerable.Range(first, last - first + 1).ToList());
    }

    /// <summary>Appends <paramref name="next"/>, leaving out the overlap that the chunker repeats at its start.</summary>
    internal static string Join(string text, string next)
    {
        var probe = next.TrimStart();
        for (var length = Math.Min(probe.Length, text.Length); length >= 20; length--)
        {
            if (text.EndsWith(probe[..length], StringComparison.Ordinal))
            {
                return text + probe[length..];
            }
        }

        var start = probe.Length >= 30 ? text.LastIndexOf(probe[..30], StringComparison.Ordinal) : -1;
        if (start >= 0 && probe.StartsWith(text[start..], StringComparison.Ordinal))
        {
            return text[..start] + probe;
        }

        return text.TrimEnd() + "\n" + probe;
    }

    /// <summary>Chunks with the same key belong to one section: same document, same page, same context header.</summary>
    public static (Guid DocumentId, int Page, string Header) SectionKey(SearchHit hit) =>
        (hit.Payload.DocumentId, hit.Payload.PageNumber, Header(hit.Payload.Text));

    private static string Header(string text) => text.Split('\n', 2)[0];

    private static string Body(string text) => text.Split('\n', 2) is [_, var body] ? body : string.Empty;
}
