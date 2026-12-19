using System.Text.RegularExpressions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// A question for a total ("Wie viele Fraktionen gibt es insgesamt?") is often answered by a list that never states
/// the number: a page naming seven expansions. The reranker rates such a list low for a "how many" question but high
/// for "Welche Fraktionen gibt es insgesamt?". So a count question is also searched as the matching list question.
/// </summary>
public static partial class CountQuestion
{
    /// <returns>The list question, or null when the question does not start with "Wie viele" / "How many".</returns>
    public static string? AsListQuestion(string question)
    {
        var match = Leading().Match(question);
        if (!match.Success)
        {
            return null;
        }

        var list = match.Groups["de"].Success ? "Welche" : "Which";
        var rest = question[match.Length..].TrimStart();
        return rest.Length == 0 ? null : $"{list} {rest}";
    }

    [GeneratedRegex(@"^\s*(?:(?<de>wie\s*viele)|(?<en>how\s+many))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Leading();
}
