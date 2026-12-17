using System.Globalization;
using System.Text;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Ingestion;

/// <summary>
/// Turns text into a sparse keyword vector for the lexical half of the hybrid search.
/// Qdrant multiplies the values with the inverse document frequency (IDF modifier), so together
/// they give a BM25-like score without a separate search engine.
/// <para>
/// Terms are the words of the text plus, for longer words, their four-letter pieces. The pieces let
/// "gewartet" find "Wartungsprotokoll" and "Aktion" find "Aktionsphase" – German compounds would
/// otherwise never match a plain word search. Accents are removed and case is ignored, so
/// "Härtegrad" and "hartegrad" are the same term.
/// </para>
/// </summary>
public static class KeywordEncoder
{
    /// <summary>Part of the index profile: bump when terms or weights change, so documents are re-indexed.</summary>
    public const int Version = 2;

    private const int GramLength = 4;
    private const int MinWordLengthForGrams = 6;
    private const float GramWeight = 0.5f;

    // BM25 term-frequency saturation. Length normalisation is left out: chunks have similar sizes.
    private const float K1 = 1.2f;

    private static readonly HashSet<string> StopWords =
    [
        // German
        "der", "die", "das", "den", "dem", "des", "ein", "eine", "einen", "einem", "einer", "eines",
        "und", "oder", "aber", "ist", "sind", "war", "wird", "werden", "wurde", "wurden", "hat", "haben",
        "mit", "von", "vom", "zu", "zum", "zur", "im", "in", "an", "am", "auf", "aus", "bei", "fur", "nach",
        "es", "er", "sie", "wir", "ich", "du", "man", "sich", "nicht", "auch", "als", "wie", "so", "noch",
        "was", "wer", "wo", "wann", "welche", "welcher", "welches", "muss", "kann", "soll", "darf",
        // German question words that say nothing about the topic ("Wie viele … gibt es?", "Wie sieht … aus?")
        "viele", "viel", "gibt", "geben", "sieht", "heissen", "heisst", "insgesamt", "eigentlich", "denn", "mal",
        // English
        "the", "a", "an", "and", "or", "is", "are", "was", "were", "be", "to", "of", "in", "on", "at",
        "for", "with", "by", "it", "this", "that", "what", "which", "who", "when", "how", "do", "does", "can",
    ];

    /// <summary>
    /// Vector for a stored chunk: saturated term frequencies. Terms of the first line, the context header
    /// ("Rulebook › EXPANSIONS WITH NEW FACTIONS"), count <see cref="HeaderWeight"/> times: a section named
    /// after the topic of the question is a better match than any page that mentions the word in passing.
    /// </summary>
    public static SparseVector EncodeDocument(string text)
    {
        var header = text.Split('\n', 2)[0];
        var headerTerms = Terms(header).ToList();
        return Build(Terms(text).Concat(Enumerable.Repeat(headerTerms, HeaderWeight - 1).SelectMany(t => t)), tf => tf * (K1 + 1) / (tf + K1));
    }

    /// <summary>How often the terms of a chunk's context header count.</summary>
    private const int HeaderWeight = 2;

    /// <summary>Vector for a question: every term counts once.</summary>
    public static SparseVector EncodeQuery(string text) =>
        Build(Terms(text), _ => 1f);

    /// <summary>The terms with their weight factor (1 for words, <see cref="GramWeight"/> for pieces).</summary>
    public static IEnumerable<(string Term, float Weight)> Terms(string text)
    {
        foreach (var word in Words(text))
        {
            yield return (word, 1f);
            if (word.Length < MinWordLengthForGrams)
            {
                continue;
            }

            for (var i = 0; i + GramLength <= word.Length; i++)
            {
                // "#" keeps pieces apart from real words of the same letters ("wart" the piece vs. "wart" the word).
                yield return ("#" + word.Substring(i, GramLength), GramWeight);
            }
        }
    }

    /// <summary>Lower-case words without accents, at least two characters, without stop words.</summary>
    public static IEnumerable<string> Words(string text)
    {
        var current = new StringBuilder();
        foreach (var c in Fold(text))
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(c);
                continue;
            }

            if (Take(current) is { } word)
            {
                yield return word;
            }
        }

        if (Take(current) is { } last)
        {
            yield return last;
        }
    }

    private static string? Take(StringBuilder current)
    {
        var word = current.ToString();
        current.Clear();
        return word.Length >= 2 && !StopWords.Contains(word) ? word : null;
    }

    /// <summary>"Härtegrad" → "hartegrad", "Straße" → "strasse".</summary>
    private static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal).Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                folded.Append(c);
            }
        }

        return folded.ToString();
    }

    private static SparseVector Build(IEnumerable<(string Term, float Weight)> terms, Func<int, float> weightForCount)
    {
        var counts = new Dictionary<string, (int Count, float Weight)>(StringComparer.Ordinal);
        foreach (var (term, weight) in terms)
        {
            counts[term] = counts.TryGetValue(term, out var entry) ? (entry.Count + 1, weight) : (1, weight);
        }

        // Hash collisions are rare at 32 bit; colliding terms simply add up.
        var values = new SortedDictionary<uint, float>();
        foreach (var (term, (count, weight)) in counts)
        {
            var index = Hash(term);
            values[index] = values.GetValueOrDefault(index) + (weightForCount(count) * weight);
        }

        return new SparseVector(values.Keys.ToList(), values.Values.ToList());
    }

    /// <summary>FNV-1a, stable across processes and platforms (unlike string.GetHashCode).</summary>
    internal static uint Hash(string term)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(term))
        {
            hash = unchecked((hash ^ b) * 16777619u);
        }

        return hash;
    }
}
