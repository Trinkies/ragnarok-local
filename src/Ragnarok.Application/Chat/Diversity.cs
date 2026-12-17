using Ragnarok.Application.Abstractions;

namespace Ragnarok.Application.Chat;

/// <summary>
/// Spreads the context over several documents. In a library of many booklets the scores of an overview
/// question ("Which factions are there?", "How is the game set up?") lie close together, and one long
/// document can take every slot although the official rulebook has the same topic on its own page.
/// </summary>
public static class Diversity
{
    /// <param name="hits">Candidates, best first.</param>
    /// <param name="maxPerDocument">Most hits from one document while others are left (0 = no limit).</param>
    /// <param name="topK">How many hits to return.</param>
    /// <returns>Up to <paramref name="topK"/> hits in their original order. Slots that no other document
    /// can fill go back to the skipped hits, so a library with a single document still gets <paramref name="topK"/>.</returns>
    public static IReadOnlyList<SearchHit> LimitPerDocument(IReadOnlyList<SearchHit> hits, int maxPerDocument, int topK)
    {
        if (maxPerDocument <= 0)
        {
            return hits.Take(topK).ToList();
        }

        var chosen = new List<int>();
        var skipped = new List<int>();
        var perDocument = new Dictionary<Guid, int>();
        for (var i = 0; i < hits.Count && chosen.Count < topK; i++)
        {
            var document = hits[i].Payload.DocumentId;
            var count = perDocument.GetValueOrDefault(document);
            if (count < maxPerDocument)
            {
                perDocument[document] = count + 1;
                chosen.Add(i);
            }
            else
            {
                skipped.Add(i);
            }
        }

        chosen.AddRange(skipped.Take(topK - chosen.Count));
        return chosen.Order().Select(i => hits[i]).ToList();
    }
}
