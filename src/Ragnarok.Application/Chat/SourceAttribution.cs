using System.Globalization;
using System.Text.RegularExpressions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Decides which retrieved chunks an answer actually used, so the UI shows sources, not search hits.
/// 1. Explicit citations: the prompt asks the model to mark statements with [n].
/// 2. Fallback for answers without markers (small local models forget them): a chunk counts as used
///    if it contains most of the answer's key terms (longer words and numbers).
/// A refusal never has sources.
/// </summary>
public static partial class SourceAttribution
{
    /// <summary>Share of the answer's key terms a chunk must contain to count as used.</summary>
    public const double MinTermOverlap = 0.5;

    public static IReadOnlySet<int> UsedSources(string answer, IReadOnlyList<string> sourceTexts)
    {
        if (string.IsNullOrWhiteSpace(answer) || answer.Contains(PromptBuilder.NoContextAnswer, StringComparison.OrdinalIgnoreCase))
        {
            return new HashSet<int>();
        }

        var cited = CitedNumbers(answer, sourceTexts.Count);
        if (cited.Count > 0)
        {
            return cited;
        }

        var answerTerms = KeyTerms(answer);
        if (answerTerms.Count == 0)
        {
            return new HashSet<int>();
        }

        var used = new HashSet<int>();
        for (var i = 0; i < sourceTexts.Count; i++)
        {
            var sourceTerms = KeyTerms(sourceTexts[i]);
            var overlap = answerTerms.Count(sourceTerms.Contains) / (double)answerTerms.Count;
            if (overlap >= MinTermOverlap)
            {
                used.Add(i + 1);
            }
        }

        return used;
    }

    /// <summary>Numbers in [n] markers that refer to an existing source; "[1][3]" and "[2, 4]" are both understood.</summary>
    internal static HashSet<int> CitedNumbers(string answer, int sourceCount)
    {
        var numbers = new HashSet<int>();
        foreach (Match marker in CitationMarker().Matches(answer))
        {
            foreach (Match number in Number().Matches(marker.Value))
            {
                if (int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= sourceCount)
                {
                    numbers.Add(n);
                }
            }
        }

        return numbers;
    }

    /// <summary>Lower-cased words of at least five letters and all numbers ("1,8", "18", "02.05.2026").</summary>
    internal static HashSet<string> KeyTerms(string text)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Term().Matches(text.ToLowerInvariant()))
        {
            var value = m.Value;
            if (char.IsDigit(value[0]) || value.Length >= 5)
            {
                terms.Add(value);
            }
        }

        return terms;
    }

    [GeneratedRegex(@"\[\s*\d{1,2}(\s*[,;]\s*\d{1,2})*\s*\]")]
    private static partial Regex CitationMarker();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    [GeneratedRegex(@"\d+(?:[.,]\d+)*|\p{L}+")]
    private static partial Regex Term();
}
