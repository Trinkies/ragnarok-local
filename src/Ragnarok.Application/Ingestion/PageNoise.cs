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
/// </list>
/// </summary>
public static partial class PageNoise
{
    /// <summary>Part of the index profile: bump when the cleaning changes, so documents are re-indexed.</summary>
    public const int Version = 1;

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

        return string.Join('\n', kept);
    }

    // Four or more dots, or two or more ellipsis characters, optionally separated by single spaces.
    // A normal ellipsis ("..." or "…") stays.
    [GeneratedRegex(@"[ \t]*(?:(?:\.[ ]?){4,}|(?:…[ ]?){2,}|(?:·[ ]?){4,})[ \t]*")]
    private static partial Regex Leaders();

    // "Gold>", "<SpellPower>", "UnitBronze>": a capitalised ASCII identifier glued to a closing angle bracket,
    // at a word start and not followed by a letter or digit. "a > b" and "x>5" do not match.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])<?(?<name>[A-Z][A-Za-z0-9]*[a-z][A-Za-z0-9]*)>(?![\p{L}\p{N}])")]
    private static partial Regex IconPlaceholder();
}
