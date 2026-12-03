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
