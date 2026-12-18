using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Pure part of re-ranking with a cross-encoder (<see cref="IReranker"/>).
/// <para>
/// Vector and keyword search compare the question with each chunk separately, so a chunk that lists the answer
/// without repeating the words of the question ("Welche Fraktionen gibt es?" against a page that names seven
/// expansions) can rank below chunks that only share its topic, or fall under the relative cut-off.
/// The cross-encoder reads question and chunk together. It scores a wider pool than the fused hits: the fused
/// hits first, then the semantic candidates the cut-off dropped, then the keyword candidates.
/// </para>
/// </summary>
public static class Reranking
{
    /// <summary>Joins the candidate lists in the given order without repeating a chunk, up to <paramref name="max"/> hits.</summary>
    public static IReadOnlyList<SearchHit> Pool(int max, params IReadOnlyList<SearchHit>[] lists)
    {
        var seen = new HashSet<(Guid, int)>();
        var pool = new List<SearchHit>();
        foreach (var hit in lists.SelectMany(l => l))
        {
            if (pool.Count >= max)
            {
                break;
            }

            if (seen.Add((hit.Payload.DocumentId, hit.Payload.ChunkIndex)))
            {
                pool.Add(hit);
            }
        }

        return pool;
    }

    /// <summary>
    /// Orders the pool by the cross-encoder's scores, which replace the search scores, and drops hits below
    /// <paramref name="minScore"/>. Equal scores keep the pool order.
    /// </summary>
    /// <returns>The re-ranked hits, or an empty list if none reaches the minimum.</returns>
    public static IReadOnlyList<SearchHit> Apply(IReadOnlyList<SearchHit> pool, IReadOnlyList<float> scores, float minScore)
    {
        if (scores.Count != pool.Count)
        {
            throw new ArgumentException($"Expected {pool.Count} scores, got {scores.Count}.", nameof(scores));
        }

        return pool
            .Select((hit, i) => hit with { Score = scores[i] })
            .Where(h => h.Score >= minScore)
            .OrderByDescending(h => h.Score) // stable: ties keep the pool order
            .ToList();
    }

    /// <summary>
    /// Merges the re-ranked hits of two queries for one question (the rewritten follow-up and the question as asked):
    /// each chunk once with its better score, best first; ties go to <paramref name="first"/>.
    /// </summary>
    public static IReadOnlyList<SearchHit> MergeByScore(IReadOnlyList<SearchHit> first, IReadOnlyList<SearchHit> second) =>
        first.Concat(second)
            .GroupBy(h => (h.Payload.DocumentId, h.Payload.ChunkIndex))
            .Select(g => g.MaxBy(h => h.Score)!)
            .OrderByDescending(h => h.Score) // stable: ties keep the order of first, then second
            .ToList();
}
