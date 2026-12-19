using System.Text.RegularExpressions;

namespace Ragnarok.Application.Ingestion;

/// <summary>
/// Removes layout noise from extracted page text before chunking. Noise costs twice: it fills chunks
/// with characters that carry no meaning, and it pulls such chunks up in the search because their few
/// real words ("Fraktion(en)") match many questions.
/// <list type="bullet">
/// <item>Dot leaders ("Konfliktmodus ......... 4") outside a recognised contents page, e.g. a contents
/// page in two columns or a form with blank lines to fill in. Lines that consist only of leaders go.</item>
/// <item>Placeholders that icon fonts leave in the text layer ("10 Gold>", "&lt;SpellPower&gt; 2") become
/// "[Gold]", so the model reads them as a symbol instead of broken markup.</item>
/// <item>Words hyphenated at a line break are joined ("Kom-" / "mando" → "Kommando"). Narrow rulebook columns
/// break every few lines; the halves match neither a keyword nor the meaning of the word. Only a lower-case rest
/// is joined: an upper-case one may be the second noun of a compound ("Moorbund-" / "Fraktion"), but just as
/// often belongs to another text block that pdftotext put on the next line.</item>
/// </list>
/// </summary>
public static partial class PageNoise
{
    /// <summary>Part of the index profile: bump when the cleaning changes, so documents are re-indexed.</summary>
    public const int Version = 2;

    public static string Clean(string pageText)
    {
        var lines = pageText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var cleaned = IconPlaceholder().Replace(line, m => $"[{m.Groups["name"].Value}]");
            var withoutLeaders = Leaders().Replace(cleaned, " ");
            if (withoutLeaders.Length != cleaned.Length && !withoutLeaders.Any(char.IsLetter))
            {
                continue; // only leaders, bullets and page numbers were on this line
            }

            kept.Add(withoutLeaders.TrimEnd());
        }

        return string.Join('\n', JoinHyphenated(kept));
    }

    /// <summary>Moves the rest of a word hyphenated at the end of a line up to that line.</summary>
    internal static List<string> JoinHyphenated(List<string> lines)
    {
        for (var i = 0; i + 1 < lines.Count; i++)
        {
            var line = lines[i].TrimEnd();
            var next = lines[i + 1].TrimStart();
            if (line.Length < 3 || line[^1] != '-' || !char.IsLetter(line[^2]) || next.Length == 0 || !char.IsLower(next[0]))
            {
                continue;
            }

            var length = next.IndexOf(' ', StringComparison.Ordinal) is var space and >= 0 ? space : next.Length;
            var rest = next[..length];
            if (Conjunctions.Contains(rest.TrimEnd(',', '.', ';', ':')))
            {
                continue; // "Ein- und Ausgang": the hyphen stands for a word that follows
            }

            lines[i] = line[..^1] + rest;
            lines[i + 1] = next[length..].TrimStart();
        }

        return lines;
    }

    /// <summary>
    /// Words that stand on their own after a hyphen: "Ein- und Ausgang", or the next line of another text block
    /// ("Kraftfeld-" / "ein …"). Syllables such as "den" or "ne" are not in the list.
    /// </summary>
    private static readonly HashSet<string> Conjunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "und", "oder", "bis", "sowie", "als", "wie", "and", "or", "to", "nor",
        "ein", "eine", "einen", "einem", "einer", "der", "die", "das", "dem", "sie", "er", "es", "the", "a",
    };

    // Four or more dots, or two or more ellipsis characters, optionally separated by single spaces.
    // A normal ellipsis ("..." or "…") stays.
    [GeneratedRegex(@"[ \t]*(?:(?:\.[ ]?){4,}|(?:…[ ]?){2,}|(?:·[ ]?){4,})[ \t]*")]
    private static partial Regex Leaders();

    // "Gold>", "<SpellPower>", "UnitBronze>": a capitalised ASCII identifier glued to a closing angle bracket,
    // at a word start and not followed by a letter or digit. "a > b" and "x>5" do not match.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])<?(?<name>[A-Z][A-Za-z0-9]*[a-z][A-Za-z0-9]*)>(?![\p{L}\p{N}])")]
    private static partial Regex IconPlaceholder();
}
