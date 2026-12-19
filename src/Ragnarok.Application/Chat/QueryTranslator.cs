using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Translates the search query into the language of the documents when the question is asked in another one
/// ("Wie läuft ein Zug ab?" against English rulebooks). Multilingual embeddings match across languages, but
/// weakly: a German word with several meanings ("Zug": turn, move, train) or a game term ("Feinde" for
/// "Enemies") finds the right English page far less reliably than the English words themselves, and the
/// keyword search finds nothing at all. Both wordings are searched; the answer stays in the user's language.
/// </summary>
public static class QueryTranslator
{
    /// <summary>The fake Ollama of the UI tests recognises the translation call by this first line.</summary>
    internal const string Instructions = """
        You translate a search query for a document search into another language.
        Rules:
        1. Translate the meaning, using the words a rulebook or manual in that language would use (e.g. "Zug" in a game is "turn").
        2. Keep names and proper nouns as written.
        3. Do not answer the query. Reply with the translated query only, one line, no quotes, no explanation.
        """;

    public static IReadOnlyList<PromptMessage> BuildPrompt(string query, string targetLanguage) =>
    [
        PromptMessage.System(Instructions),
        PromptMessage.User($"Target language: {targetLanguage}\nQuery: {string.Join(' ', query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}"),
    ];

    /// <summary>The translated query, or null when the reply is unusable or unchanged.</summary>
    public static string? ParseReply(string reply, string query)
    {
        var translated = QueryRewriter.ParseReply(reply, query);
        return string.Equals(translated, query, StringComparison.OrdinalIgnoreCase) ? null : translated;
    }
}
