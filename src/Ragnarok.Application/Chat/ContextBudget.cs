using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Keeps retrieved context and conversation history inside the model's context window.
/// Small local models degrade badly when the prompt is silently truncated, so we cut on purpose:
/// best sources first (in retrieval order), then the newest history messages.
/// </summary>
public static class ContextBudget
{
    /// <param name="hits">Best first; the order comes from the retrieval (it may differ from the score order).</param>
    public static IReadOnlyList<SearchHit> SelectHits(IReadOnlyList<SearchHit> hits, int maxChars)
    {
        var selected = new List<SearchHit>();
        var used = 0;
        foreach (var hit in hits)
        {
            var length = hit.Payload.Text.Length;
            if (selected.Count > 0 && used + length > maxChars)
            {
                break;
            }

            selected.Add(hit);
            used += length;
        }

        return selected;
    }

    /// <summary>
    /// Drops questions that never got an answer (the model or the connection failed). Right before the new
    /// question, such a question looks like a second one to answer: the model then declined it ("Dazu finde ich …")
    /// in front of the actual answer.
    /// </summary>
    public static IReadOnlyList<PromptMessage> WithoutUnanswered(IReadOnlyList<PromptMessage> history) =>
        history.Where((m, i) => m.Role != "user" || (i + 1 < history.Count && history[i + 1].Role == "assistant")).ToList();

    /// <summary>
    /// Keeps all questions but only the newest <paramref name="keepAnswers"/> answers. An old answer that was
    /// wrong ("there are four factions") is otherwise repeated by small models even when the new sources
    /// say otherwise, and its source numbers refer to sources of an earlier turn. Negative keeps all.
    /// </summary>
    public static IReadOnlyList<PromptMessage> WithoutOldAnswers(IReadOnlyList<PromptMessage> history, int keepAnswers)
    {
        if (keepAnswers < 0)
        {
            return history;
        }

        var answers = history.Count(m => m.Role == "assistant");
        var skip = answers - keepAnswers;
        var result = new List<PromptMessage>(history.Count);
        foreach (var message in history)
        {
            if (message.Role == "assistant" && skip-- > 0)
            {
                continue;
            }

            result.Add(message);
        }

        return result;
    }

    /// <summary>Returns the newest messages that fit into the remaining budget, oldest first.</summary>
    public static IReadOnlyList<PromptMessage> SelectHistory(
        IReadOnlyList<PromptMessage> history, int maxMessages, int maxChars)
    {
        var selected = new List<PromptMessage>();
        var used = 0;
        for (var i = history.Count - 1; i >= 0 && selected.Count < maxMessages; i--)
        {
            var length = history[i].Content.Length;
            if (used + length > maxChars)
            {
                break;
            }

            selected.Add(history[i]);
            used += length;
        }

        selected.Reverse();
        return selected;
    }
}
