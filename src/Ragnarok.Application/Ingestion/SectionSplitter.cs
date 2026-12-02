using System.Text;
using System.Text.RegularExpressions;

namespace Ragnarok.Application.Ingestion;

/// <summary>A run of text under one heading. <see cref="Heading"/> is null before the first heading.</summary>
public sealed record Section(string? Heading, string Text);

/// <summary>
/// Splits page text at headings so a chunk never mixes two topics (e.g. "roof" and "warranty"),
/// and builds the context header ("Document title › Heading") that is stored and embedded with each chunk.
/// Without that header a chunk "4. Care and warranty" cannot tell which product it belongs to.
/// </summary>
public static partial class SectionSplitter
{
    /// <summary>Part of the embedding fingerprint: bump when chunk boundaries or headers change, so documents are re-indexed.</summary>
    public const int Version = 2;

    private const int MaxHeadingLength = 90;
    private const int MaxHeadingWords = 8;

    /// <summary>
    /// Splits one page into sections. <paramref name="carriedHeading"/> is the last heading of the previous page:
    /// text at the top of a page usually continues that section.
    /// </summary>
    public static IReadOnlyList<Section> Split(string pageText, string? carriedHeading)
    {
        var sections = new List<Section>();
        var heading = carriedHeading;
        var body = new StringBuilder();

        foreach (var raw in pageText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (IsHeading(line))
            {
                Flush();
                heading = line;
                continue;
            }

            body.AppendLine(raw);
        }

        Flush();
        return sections;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(body.ToString()))
            {
                sections.Add(new Section(heading, body.ToString()));
            }

            body.Clear();
        }
    }

    /// <summary>The heading in force at the end of the page, also when it is the last line and nothing followed it.</summary>
    public static string? LastHeading(string pageText, string? carriedHeading) =>
        pageText.Split('\n').Select(l => l.Trim()).LastOrDefault(IsHeading) ?? carriedHeading;

    /// <summary>
    /// A heading is a short line without closing punctuation that is either numbered ("3. Wände und Dach",
    /// "2.1. Fundament") or written in capitals ("WARTUNGSPROTOKOLL"). Dates ("14.03.2026 …") and wrapped
    /// sentence fragments ("2 Personen und …") are not headings.
    /// </summary>
    public static bool IsHeading(string line)
    {
        if (line.Length is < 3 or > MaxHeadingLength || line[^1] is '.' or ':' or ',' or ';')
        {
            return false;
        }

        if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxHeadingWords)
        {
            return false;
        }

        if (NumberedHeading().IsMatch(line))
        {
            return true;
        }

        var letters = line.Count(char.IsLetter);
        return letters >= 4 && line.Where(char.IsLetter).All(char.IsUpper);
    }

    /// <summary>First line of the first page if it looks like a title, else the file name without extension.</summary>
    public static string DocumentTitle(string firstPageText, string fileName)
    {
        var first = firstPageText
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (first is { Length: >= 3 and <= 100 } && first[^1] is not ('.' or ':' or ','))
        {
            return first;
        }

        return Path.GetFileNameWithoutExtension(fileName);
    }

    /// <summary>"Gartenhaus Fjordblick 2 – Aufbauanleitung › 4. Pflege und Garantie"</summary>
    public static string ContextHeader(string documentTitle, string? heading) =>
        heading is null || heading == documentTitle ? documentTitle : $"{documentTitle} › {heading}";

    // "3. Text" or "2.1 Text" / "2.1. Text"; not "2 Personen" and not dates like "14.03.2026 Text".
    [GeneratedRegex(@"^(\d{1,2}\.|\d{1,2}(\.\d{1,2})+\.?)\s+\p{L}")]
    private static partial Regex NumberedHeading();
}
