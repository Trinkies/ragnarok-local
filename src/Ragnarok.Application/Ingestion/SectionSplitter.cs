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
    public const int Version = 4;

    private const int MaxHeadingLength = 90;
    private const int MaxHeadingWords = 8;

    /// <summary>How far a wrapped list item's second line may stand right of the item's text.</summary>
    private const int HangingIndentSlack = 4;

    /// <summary>
    /// Splits one page into sections. <paramref name="carriedHeading"/> is the last heading of the previous page:
    /// text at the top of a page usually continues that section.
    /// </summary>
    public static IReadOnlyList<Section> Split(string pageText, string? carriedHeading)
    {
        var sections = new List<Section>();
        var heading = carriedHeading;
        var body = new StringBuilder();

        var lines = Lines(pageText);
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsHeadingAt(lines, i))
            {
                Flush();
                heading = lines[i].Trim();
                continue;
            }

            body.AppendLine(lines[i]);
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
    public static string? LastHeading(string pageText, string? carriedHeading)
    {
        var lines = Lines(pageText);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (IsHeadingAt(lines, i))
            {
                return lines[i].Trim();
            }
        }

        return carriedHeading;
    }

    private static string[] Lines(string pageText) => pageText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>
    /// <see cref="IsHeading"/>, and for a numbered line also: the next line does not continue it. Rulebooks number
    /// their setup steps ("2. Wählt eure Fraktionen aus den zur Verfügung / stehenden aus."); a wrapped step would
    /// otherwise become a heading, cutting the step off its own text and splitting the list into tiny chunks.
    /// </summary>
    private static bool IsHeadingAt(string[] lines, int index)
    {
        var line = lines[index].Trim();
        if (!IsHeading(line))
        {
            return false;
        }

        var numbered = NumberedHeading().Match(line);
        if (!numbered.Success)
        {
            return true;
        }

        // Lines without letters or digits (an icon glyph between the step and its text) are skipped.
        var next = lines.Skip(index + 1).FirstOrDefault(l => l.Any(char.IsLetterOrDigit));
        return next is null || !ContinuesItem(lines[index], numbered.Length - 1, next);
    }

    /// <summary>
    /// The next line continues a numbered item when it starts in lower case or with a comma ("stehenden aus.",
    /// ", füge 1 Zauber …"), or is indented under the item's text, past the number (a hanging indent; pdftotext
    /// places it give or take a few characters). A heading's own text starts at the margin.
    /// </summary>
    /// <param name="numberLength">Characters from the number to the item's first letter ("3. " = 3).</param>
    private static bool ContinuesItem(string itemLine, int numberLength, string next)
    {
        var trimmedNext = next.TrimStart();
        if (char.IsLower(trimmedNext[0]) || trimmedNext[0] is ',' or ';')
        {
            return true;
        }

        var itemIndent = itemLine.Length - itemLine.TrimStart().Length;
        var nextIndent = next.Length - trimmedNext.Length;
        return nextIndent > itemIndent && nextIndent <= itemIndent + numberLength + HangingIndentSlack;
    }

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
            return !WrittenDate().IsMatch(line);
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
    // The match ends with the first letter of the text, so its length minus one is the width of the number.
    [GeneratedRegex(@"^(\d{1,2}\.|\d{1,2}(\.\d{1,2})+\.?)\s+\p{L}")]
    private static partial Regex NumberedHeading();

    // "29. November 2026", "1. März 2025": a date with the month written out, e.g. on a title page.
    [GeneratedRegex(@"^\d{1,2}\.\s+\p{L}+\s+\d{4}$")]
    private static partial Regex WrittenDate();
}
