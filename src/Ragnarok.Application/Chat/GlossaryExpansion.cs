using System.Text.RegularExpressions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Adds the other terms of a glossary group to a search query that names one of them:
/// "Was ist mit Emberwatch?" is searched as "Was ist mit Emberwatch? (Glutwacht)". Embeddings of a German
/// booklet hardly match the English name, and the keyword search cannot match it at all.
/// </summary>
public static class GlossaryExpansion
{
    /// <param name="groups">Groups of the library, see <see cref="Domain.Glossary.Parse"/>.</param>
    /// <returns>The expanded query and the groups the query named (for the prompt).</returns>
    public static (string Query, IReadOnlyList<IReadOnlyList<string>> Matched) Expand(
        string query, IReadOnlyList<IReadOnlyList<string>> groups)
    {
        var matched = groups.Where(g => g.Any(term => Contains(query, term))).ToList();
        var additions = matched.SelectMany(g => g).Where(term => !Contains(query, term)).ToList();
        return additions.Count == 0
            ? (query, matched)
            : ($"{query} ({string.Join(", ", additions)})", matched);
    }

    /// <summary>Whole words only and ignoring case: "Bay" must not match "Bayonet".</summary>
    private static bool Contains(string text, string term) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(term)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
