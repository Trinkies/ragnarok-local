namespace Ragnarok.Application.Chat;

/// <summary>
/// Tells the language of a text from its most common short words. Enough to notice that a question and the
/// documents are written in different languages; no model and no dependency needed.
/// </summary>
public static class TextLanguage
{
    private static readonly Dictionary<string, HashSet<string>> CommonWords = new()
    {
        ["German"] = Set("der die das und ist ein eine einen einem einer nicht mit von zu den dem des im auf für sich es wie was wer gibt wird werden sind kann du ich wir ihr sie bei aus nach oder auch noch nur welche welcher wann warum muss darf"),
        ["English"] = Set("the and is are a an of to in on for with not it this that be can you your what which how who when why does do there their from or by as at may must each any"),
        ["French"] = Set("le la les et est se ne un une des du de en dans pour avec pas ce cette qui que quoi comment quand sur au aux il elle vous nous peut sont"),
        ["Spanish"] = Set("el la los las y es un una unos del de en para con no que qué cómo cuándo por se su sus puede son hay"),
    };

    /// <summary>How many common words a text needs before its language counts as known.</summary>
    private const int MinHits = 2;

    /// <returns>"German", "English", "French", "Spanish", or null when the text is too short or mixed.</returns>
    public static string? Detect(string text)
    {
        var words = text.ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', ';', ':', '?', '!', '"', '\'', '(', ')', '„', '“', '”', '¿', '¡'))
            .ToList();

        var counts = CommonWords
            .Select(language => (Language: language.Key, Hits: words.Count(language.Value.Contains)))
            .OrderByDescending(x => x.Hits)
            .ToList();

        var best = counts[0];
        return best.Hits >= MinHits && best.Hits > counts[1].Hits ? best.Language : null;
    }

    private static HashSet<string> Set(string words) => [.. words.Split(' ')];
}
