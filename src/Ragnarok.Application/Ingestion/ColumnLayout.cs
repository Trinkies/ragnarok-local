namespace Ragnarok.Application.Ingestion;

/// <summary>
/// Puts multi-column pages back into reading order. <c>pdftotext -layout</c> keeps the page geometry, so the
/// left and right column of a rulebook end up on the same lines ("…durch den Spiel- Spielmaterial bereit.
/// aufbau und…"). Chunks then mix two topics, and lists that run through a column are torn apart.
/// Here a vertical gutter of spaces is searched; each block of lines between full-width lines is emitted
/// left column first, then right column. Narrow tables are left alone.
/// </summary>
public static class ColumnLayout
{
    /// <summary>Part of the index profile: bump when the reordering changes, so documents are re-indexed.</summary>
    public const int Version = 5;

    private const int MinGutterWidth = 2;

    /// <summary>
    /// Narrowest column. Boxes in rulebooks (four expansions side by side, a material list next to the setup steps)
    /// have columns of 15–25 characters, so this is well below a usual text column.
    /// </summary>
    private const int MinColumnWidth = 12;

    /// <summary>Average length of a column's line parts, so that table cells ("3", "Gold", "12 €") do not count as columns.</summary>
    private const int MinProseLength = 12;

    /// <summary>Share of letters in a column; number tables ("1,8 l", "1450 W") stay together.</summary>
    private const double MinLetterShare = 0.6;
    private const int MinLines = 6;
    private const int MinTwoSidedLines = 3;

    /// <summary>
    /// Share of the shorter column's lines that must have text on both sides. Measured against the shorter column,
    /// not the whole page: a setup list running down one column beside a short paragraph and a picture is still
    /// two columns, although most of its lines have nothing on the other side.
    /// </summary>
    private const double MinTwoSidedShare = 0.25;

    /// <summary>Lines that may run through the gutter, e.g. full-width headings or a long title.</summary>
    private const double MaxCrossingShare = 0.15;

    private const int MaxDepth = 3;

    public static string Reorder(string pageText)
    {
        var lines = pageText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\t', ' ').Split('\n');
        return string.Join('\n', Reorder(lines, depth: 0));
    }

    private static List<string> Reorder(IReadOnlyList<string> lines, int depth)
    {
        if (depth >= MaxDepth || FindGutter(lines) is not { } gutter)
        {
            return [.. lines];
        }

        var output = new List<string>();
        var left = new List<string>();
        var right = new List<string>();

        void Flush()
        {
            output.AddRange(Reorder(left, depth + 1));
            output.AddRange(Reorder(right, depth + 1));
            left.Clear();
            right.Clear();
        }

        int leftGap = 0, rightGap = 0;
        foreach (var line in lines)
        {
            if (Crosses(line, gutter.Start, gutter.End))
            {
                Flush();
                leftGap = rightGap = 0;
                output.Add(line);
                continue;
            }

            var leftPart = line.Length > gutter.Start ? line[..gutter.Start].TrimEnd() : line.TrimEnd();
            var rightPart = line.Length > gutter.End ? line[gutter.End..].TrimEnd() : string.Empty;

            // A blank line ends a paragraph in both columns; text on one side leaves no gap in the other, unless the
            // other side stayed empty for several lines: that is vertical space on the page (above a heading, around
            // a box) and stays one blank line, so a heading is still told from a label inside a list.
            Add(left, leftPart, ref leftGap, rightPart.Length == 0);
            Add(right, rightPart, ref rightGap, leftPart.Length == 0);
        }

        Flush();
        return output;

        static void Add(List<string> column, string part, ref int gap, bool otherEmpty)
        {
            if (part.Length == 0 && !otherEmpty)
            {
                gap++; // empty here while the other column has text
                return;
            }

            if (part.Length > 0 && gap >= MinVerticalGap && column.Count > 0 && column[^1].Length > 0)
            {
                column.Add(string.Empty);
            }

            gap = 0;
            column.Add(part);
        }
    }

    /// <summary>Empty lines in one column, beside text in the other, that count as vertical space.</summary>
    private const int MinVerticalGap = 2;

    /// <summary>The widest-supported run of character positions that is blank on almost every line, or null.</summary>
    internal static (int Start, int End)? FindGutter(IReadOnlyList<string> lines)
    {
        var text = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (text.Count < MinLines)
        {
            return null;
        }

        var width = text.Max(l => l.Length);
        var blank = new int[width];
        foreach (var line in text)
        {
            for (var x = 0; x < width; x++)
            {
                if (x >= line.Length || line[x] == ' ')
                {
                    blank[x]++;
                }
            }
        }

        var needed = text.Count * (1 - MaxCrossingShare);
        (int Start, int End)? best = null;
        var bestTwoSided = 0;
        for (var runStart = MinColumnWidth; runStart < width - MinColumnWidth; runStart++)
        {
            var start = runStart;
            if (blank[runStart] < needed || blank[runStart - 1] >= needed)
            {
                continue; // only runs that begin here
            }

            var end = runStart;
            while (end < width && blank[end] >= needed)
            {
                end++;
            }

            // Ragged left columns make the run start early; the gutter itself is its blankest stretch.
            (start, end) = BlankestStretch(text, blank, start, end, tolerance: Math.Max(1, text.Count / 20));
            if (end - start < MinGutterWidth || width - end < MinColumnWidth)
            {
                continue;
            }

            var twoSided = TwoSidedLines(text, start, end);
            if (twoSided.Count >= Math.Max(MinTwoSidedLines, ShorterColumn(text, start, end) * MinTwoSidedShare)
                && !SplitsListMarkers(twoSided, start)
                && IsProse(twoSided.Select(l => l[..start]))
                && IsProse(twoSided.Select(l => l[end..]))
                && twoSided.Count > bestTwoSided)
            {
                best = (start, end);
                bestTwoSided = twoSided.Count;
            }
        }

        return best;
    }

    /// <summary>
    /// The longest stretch within [start, end) whose positions are blank on (nearly) the most lines. The tolerance
    /// lets a full-width heading with a space at the gutter, or one long line, not narrow the gutter to nothing.
    /// Within that stretch the gutter then shrinks to the positions blank on the most lines, if they are still wide
    /// enough: justified text that reaches one or two characters into the gutter ("feuer-assoziierte") would
    /// otherwise count as a line across both columns and leave the rest of the block unsplit.
    /// If no stretch that wide is blank on the most lines (columns that only just do not touch, the left one ending
    /// a little later on some lines, the right one starting a little earlier on others), the gutter is the stretch
    /// that the fewest lines cross.
    /// </summary>
    private static (int Start, int End) BlankestStretch(List<string> lines, int[] blank, int start, int end, int tolerance)
    {
        var tolerant = LongestRun(blank, start, end, blank[start..end].Max() - tolerance);
        var strict = LongestRun(blank, tolerant.Start, tolerant.End, blank[tolerant.Start..tolerant.End].Max());
        if (strict.End - strict.Start >= MinGutterWidth)
        {
            return strict;
        }

        return tolerant.End - tolerant.Start > MinGutterWidth ? FewestCrossings(lines, tolerant.Start, tolerant.End) : tolerant;
    }

    /// <summary>
    /// The narrowest gutter within [start, end) that the fewest lines cross, widened as far as no further line
    /// crosses it.
    /// </summary>
    private static (int Start, int End) FewestCrossings(List<string> lines, int start, int end)
    {
        int CrossingLines(int from, int to) => lines.Count(l => Crosses(l, from, to));

        var best = (Start: start, End: start + MinGutterWidth);
        var fewest = CrossingLines(best.Start, best.End);
        for (var x = start + 1; x + MinGutterWidth <= end; x++)
        {
            var crossing = CrossingLines(x, x + MinGutterWidth);
            if (crossing < fewest)
            {
                (best, fewest) = ((x, x + MinGutterWidth), crossing);
            }
        }

        while (best.Start > start && CrossingLines(best.Start - 1, best.End) == fewest)
        {
            best.Start--;
        }

        while (best.End < end && CrossingLines(best.Start, best.End + 1) == fewest)
        {
            best.End++;
        }

        return best;
    }

    private static (int Start, int End) LongestRun(int[] blank, int start, int end, int peak)
    {
        (int Start, int End) best = (start, start);
        for (var x = start; x < end; x++)
        {
            if (blank[x] < peak)
            {
                continue;
            }

            var stop = x;
            while (stop < end && blank[stop] >= peak)
            {
                stop++;
            }

            if (stop - x > best.End - best.Start)
            {
                best = (x, stop);
            }

            x = stop;
        }

        return best;
    }

    /// <summary>
    /// A gap between a bullet and its text ("•   2 Einheiten …") is no gutter, although it is blank on every line of an
    /// indented list. Such a candidate leaves the marker as the last word of most left parts.
    /// </summary>
    private static bool SplitsListMarkers(List<string> twoSided, int start) =>
        twoSided.Count(l => IsListMarker(l[..start].TrimEnd().Split(' ')[^1])) * 2 >= twoSided.Count;

    private static bool IsListMarker(string word) => word.Length is > 0 and <= 3 && !word.Any(char.IsLetter);

    /// <summary>Lines with text left of the gutter or right of it, whichever side has fewer.</summary>
    private static int ShorterColumn(List<string> lines, int start, int end) =>
        Math.Min(
            lines.Count(l => !string.IsNullOrWhiteSpace(l.Length > start ? l[..start] : l)),
            lines.Count(l => l.Length > end && !string.IsNullOrWhiteSpace(l[end..])));

    private static List<string> TwoSidedLines(List<string> lines, int start, int end) =>
        lines.Where(l => l.Length > end && !Crosses(l, start, end)
                         && !string.IsNullOrWhiteSpace(l[..start]) && !string.IsNullOrWhiteSpace(l[end..]))
            .ToList();

    /// <summary>Text columns are filled and mostly letters; table cells ("3", "Gold", "12 €") are short or numeric.</summary>
    private static bool IsProse(IEnumerable<string> parts)
    {
        var trimmed = parts.Select(p => p.Trim()).ToList();
        var characters = trimmed.Sum(p => p.Count(c => !char.IsWhiteSpace(c)));
        return trimmed.Average(p => p.Length) >= MinProseLength
            && characters > 0
            && trimmed.Sum(p => p.Count(char.IsLetter)) >= characters * MinLetterShare;
    }

    private static bool Crosses(string line, int start, int end)
    {
        for (var x = start; x < end && x < line.Length; x++)
        {
            if (line[x] != ' ')
            {
                return true;
            }
        }

        return false;
    }
}
