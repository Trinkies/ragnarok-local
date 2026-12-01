using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Relative cut-off for search hits. With documents on different topics the best hit for an on-topic
/// question scores clearly higher than chunks from unrelated documents, while absolute scores vary by
/// model and language. Keeping only hits close to the best one adapts the number of sources to the question.
/// </summary>
public static class RelevanceFilter
{
    public static IReadOnlyList<SearchHit> Apply(IReadOnlyList<SearchHit> hits, float maxScoreGap)
    {
        if (hits.Count == 0 || maxScoreGap <= 0)
        {
            return hits;
        }

        var best = hits.Max(h => h.Score);
        return hits.Where(h => h.Score >= best - maxScoreGap).OrderByDescending(h => h.Score).ToList();
    }
}
