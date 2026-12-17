using System.Text.RegularExpressions;

namespace Ragnarok.Application.Ingestion;

/// <summary>
/// Recognises contents pages and removes their entries before chunking. A contents page names almost every
/// topic of a document but answers none of them; indexed, it wins keyword searches ("End of the Game and
/// Scoring ..... 4") and the model cites the contents instead of the rule. Rulebooks almost always have one.
/// </summary>
public static partial class TableOfContents
{
    /// <summary>Part of the index profile: bump when detection changes, so documents are re-indexed.</summary>
    public const int Version = 2;

    private const int MinEntries = 4;
    private const double MinShareOfLines = 0.5;

    /// <summary>
    /// Returns the page without its contents entries if it is a contents page, otherwise unchanged.
    /// Other lines on the page (title, notes) stay.
    /// </summary>
    public static string RemoveEntries(string pageText)
    {
        var lines = pageText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var nonEmpty = lines.Count(l => !string.IsNullOrWhiteSpace(l));
        var perLine = lines.Select(ParseLine).ToList();
        var middle = lines.Max(l => l.Length) / 2;

        // Two columns of entries share their lines ("Einleitung ..... 5      Bot-Regeln ..... 48"): the page
        // numbers rise down each column, so the left column is checked first, then the right one.
        var entries = perLine.SelectMany(e => e).Where(e => e.Offset < middle)
            .Concat(perLine.SelectMany(e => e).Where(e => e.Offset >= middle))
            .Select(e => (e.Title, e.Page))
            .ToList();

        if (!IsContentsPage(entries, nonEmpty))
        {
            return pageText;
        }

        var kept = lines.Where((l, i) => perLine[i].Count == 0 && !ContentsHeading().IsMatch(l.Trim()));
        return string.Join('\n', kept);
    }

    /// <summary>All entries on one line with the column where each starts; a wide gap after a page number starts the next.</summary>
    internal static IReadOnlyList<(string Title, int Page, int Offset)> ParseLine(string line)
    {
        var entries = new List<(string Title, int Page, int Offset)>();
        var start = 0;
        foreach (var end in EntryGap().Matches(line).Select(m => m.Index).Append(line.Length))
        {
            if (Parse(line[start..end]) is { } entry)
            {
                entries.Add((entry.Title, entry.Page, start + (line[start..end].Length - line[start..end].TrimStart().Length)));
            }

            start = end;
        }

        return entries;
    }

    /// <summary>
    /// At least four entries, at least half of the lines, and page numbers that do not go backwards –
    /// a table of numbers ("Stufe 3 ... 120") rarely has all three.
    /// </summary>
    internal static bool IsContentsPage(IReadOnlyList<(string Title, int Page)> entries, int nonEmptyLines)
    {
        if (entries.Count < MinEntries || entries.Count < nonEmptyLines * MinShareOfLines)
        {
            return false;
        }

        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i].Page < entries[i - 1].Page)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>"Setup ........ 2", "3.2 Aktionsphase …… 14", "Scoring     22" → title and page.</summary>
    internal static (string Title, int Page)? Parse(string line)
    {
        var match = Entry().Match(line.Trim());
        return match.Success ? (match.Groups["title"].Value.Trim(), int.Parse(match.Groups["page"].Value, System.Globalization.CultureInfo.InvariantCulture)) : null;
    }

    // Title with at least one letter, then dot leaders (. · …) or a wide gap, then a page number at the end.
    [GeneratedRegex(@"^(?<title>(?=.*\p{L}).{2,80}?)\s*(?:[.·…]{3,}|\s{3,})\s*(?<page>\d{1,4})$")]
    private static partial Regex Entry();

    // Where a second entry starts on the same line: a gap after a page number, or a very wide gap before a word
    // (the left entry wraps: "Platzieren von Orts-            Städte ........ 76").
    [GeneratedRegex(@"(?<=\d)\s{3,}(?=\S)|\s{6,}(?=\p{L})")]
    private static partial Regex EntryGap();

    [GeneratedRegex(@"^(contents|table of contents|inhalt|inhaltsverzeichnis|sommaire|índice|indice)$", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsHeading();
}
