using System.Text;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Turns a follow-up question into a standalone search query. The search sees only the text it is given:
/// "Was ist mit Bay und Starspire?" after "Welche Fraktionen gibt es?" finds nothing about factions.
/// The local chat model rewrites it from the previous questions ("Welche Fraktionen gibt es in den
/// Erweiterungen Bay und Starspire?"); the answer is still generated for the original question.
/// Previous answers are not given to the rewriter: a wrong answer must not steer the next search.
/// </summary>
public static class QueryRewriter
{
    /// <summary>How many previous questions the rewriter sees.</summary>
    public const int MaxPreviousQuestions = 3;

    /// <summary>A longer reply is not a query but an answer or an explanation; the original question is used then.</summary>
    public const int MaxQueryLength = 300;

    /// <summary>The fake Ollama of the UI tests recognises the rewrite call by this first line.</summary>
    internal const string Instructions = """
        You rewrite a follow-up question into a standalone search query.
        Rules:
        1. Resolve references ("it", "they", "what about X", "und das andere?") using the previous questions.
        2. Keep all names and terms exactly as written, in the language of the follow-up question.
        3. If the follow-up question is already standalone, return it unchanged.
        4. Do not answer the question. Reply with the query only, one line, no quotes, no explanation.
        """;

    /// <param name="previousQuestions">Earlier questions of the conversation, oldest first.</param>
    /// <returns>The prompt, or null when there is nothing to resolve (first question).</returns>
    public static IReadOnlyList<PromptMessage>? BuildPrompt(IReadOnlyList<string> previousQuestions, string question)
    {
        if (previousQuestions.Count == 0)
        {
            return null;
        }

        var user = new StringBuilder("Previous questions:\n");
        foreach (var previous in previousQuestions.TakeLast(MaxPreviousQuestions))
        {
            user.Append("- ").AppendLine(OneLine(previous));
        }

        user.AppendLine().Append("Follow-up question: ").Append(OneLine(question));
        return [PromptMessage.System(Instructions), PromptMessage.User(user.ToString())];
    }

    /// <summary>The model's reply as a query, or the original question when the reply is unusable.</summary>
    public static string ParseReply(string reply, string question)
    {
        var line = reply.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        if (line.StartsWith("Query:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Suchanfrage:", StringComparison.OrdinalIgnoreCase))
        {
            line = line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
        }

        line = line.Trim('"', '„', '“', '”', '\'', '`', ' ');
        if (line.Length < 3 || line.Length > MaxQueryLength || line == PromptBuilder.NoContextAnswer)
        {
            return question;
        }

        return line;
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
