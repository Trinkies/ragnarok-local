using System.Text.RegularExpressions;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Drops search hits whose text is (almost) the same as a better hit. Series of booklets repeat boilerplate
/// ("This mode needs at least one expansion and 4 factions …" in every mission book); without this filter
/// such a sentence fills several of the few context slots and pushes the chunk with the answer out.
/// The context header ("Title › Heading", first line of a chunk) is ignored, because it is what differs.
/// </summary>
public static partial class NearDuplicates
{
    /// <summary>Share of common words (Jaccard) from which two bodies count as the same.</summary>
    public const double Threshold = 0.85;

    /// <param name="hits">Hits, best first.</param>
    /// <returns>The hits without near-duplicates of an earlier one, order unchanged.</returns>
    public static IReadOnlyList<SearchHit> Remove(IReadOnlyList<SearchHit> hits)
    {
        var kept = new List<SearchHit>(hits.Count);
        var keptWords = new List<HashSet<string>>(hits.Count);
        foreach (var hit in hits)
        {
            var words = Words(Body(hit.Payload.Text));
            if (words.Count > 0 && keptWords.Any(other => Similarity(words, other) >= Threshold))
            {
                continue;
            }

            kept.Add(hit);
            keptWords.Add(words);
        }

        return kept;
    }

    /// <summary>The chunk text without its context header line, if it has one.</summary>
    internal static string Body(string chunk)
    {
        var newline = chunk.IndexOf('\n', StringComparison.Ordinal);
        return newline >= 0 && chunk.AsSpan(0, newline).Contains(" › ", StringComparison.Ordinal) ? chunk[(newline + 1)..] : chunk;
    }

    internal static HashSet<string> Words(string text) =>
        Word().Matches(text).Select(m => m.Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

    internal static double Similarity(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0)
        {
            return 0;
        }

        var common = a.Count(b.Contains);
        return (double)common / (a.Count + b.Count - common);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
