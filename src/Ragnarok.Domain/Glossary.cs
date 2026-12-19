namespace Ragnarok.Domain;

/// <summary>
/// Terms that mean the same in one library, one group per line: "Emberwatch = Glutwacht" or
/// "Bay, Buchten". People ask with the names they know (often the English edition), the documents use
/// others (the German edition); the search finds both once the group is known.
/// </summary>
public static class Glossary
{
    public const int MaxLength = 4000;

    private static readonly char[] Separators = ['=', ',', ';'];

    /// <summary>Groups with at least two different terms; lines with one term and empty lines are ignored.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var groups = new List<IReadOnlyList<string>>();
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var terms = line.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (terms.Count >= 2)
            {
                groups.Add(terms);
            }
        }

        return groups;
    }

    /// <summary>Stored form: one "a = b = c" line per group; null when there is no group.</summary>
    public static string? Normalize(string? text)
    {
        var groups = Parse(text);
        return groups.Count == 0 ? null : string.Join('\n', groups.Select(g => string.Join(" = ", g)));
    }
}
