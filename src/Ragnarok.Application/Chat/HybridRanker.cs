using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Combines the semantic (vector) and the lexical (keyword) search.
/// <para>
/// The semantic hits decide what is relevant at all: the relative cut-off of <see cref="RelevanceFilter"/>
/// keeps documents on other topics out, which a keyword search alone would let in ("Garantie" occurs in
/// the coffee machine manual and in the garden house manual). The keyword search then
/// (1) re-orders these hits by reciprocal rank fusion, so an exact match moves to the front where small
/// models pay most attention, and (2) rescues its strongest hits that the cut-off dropped, as long as
/// they are still semantically plausible (above the absolute minimum score).
/// </para>
/// </summary>
public static class HybridRanker
{
    /// <summary>Usual constant of reciprocal rank fusion; dampens the difference between rank 1 and 2.</summary>
    public const int RrfK = 60;

    /// <param name="semantic">Vector hits above the minimum score, best first.</param>
    /// <param name="keyword">Keyword hits, best first.</param>
    /// <param name="maxScoreGap">Relative cut-off for semantic hits, see <see cref="RelevanceFilter"/>.</param>
    /// <param name="rescue">How many of the top keyword hits may come back after the cut-off.</param>
    /// <param name="topK">Maximum number of hits returned.</param>
    /// <returns>Hits with their cosine score, in fused order.</returns>
    public static IReadOnlyList<SearchHit> Fuse(
        IReadOnlyList<SearchHit> semantic, IReadOnlyList<SearchHit> keyword, float maxScoreGap, int rescue, int topK)
    {
        var passed = RelevanceFilter.Apply(semantic, maxScoreGap);
        var semanticRank = Ranks(semantic.OrderByDescending(h => h.Score));
        var keywordRank = Ranks(keyword);
        var byKey = semantic.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());

        var candidates = passed.ToDictionary(Key);
        foreach (var hit in keyword.Take(rescue))
        {
            if (byKey.TryGetValue(Key(hit), out var plausible))
            {
                candidates.TryAdd(Key(hit), plausible);
            }
        }

        return candidates.Values
            .Select(hit => (Hit: hit, Score: Rrf(semanticRank, Key(hit)) + Rrf(keywordRank, Key(hit))))
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Hit.Score)
            .Take(topK)
            .Select(x => x.Hit)
            .ToList();
    }

    private static (Guid DocumentId, int ChunkIndex) Key(SearchHit hit) => (hit.Payload.DocumentId, hit.Payload.ChunkIndex);

    private static Dictionary<(Guid, int), int> Ranks(IEnumerable<SearchHit> hits)
    {
        var ranks = new Dictionary<(Guid, int), int>();
        foreach (var hit in hits)
        {
            ranks.TryAdd(Key(hit), ranks.Count + 1);
        }

        return ranks;
    }

    private static double Rrf(Dictionary<(Guid, int), int> ranks, (Guid, int) key) =>
        ranks.TryGetValue(key, out var rank) ? 1.0 / (RrfK + rank) : 0;
}
