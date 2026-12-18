using System.Net.Http.Json;
using Ragnarok.Application.Abstractions;

namespace Ragnarok.Infrastructure.Reranking;

public sealed class RerankerOptions
{
    public const string SectionName = "Reranker";

    /// <summary>Base URL of the reranker sidecar (services/reranker). Empty = no re-ranking.</summary>
    public Uri? Url { get; set; }

    /// <summary>The first request after a start waits until the model is loaded.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// Calls the reranker sidecar (services/reranker), which runs the multilingual cross-encoder bge-reranker-v2-m3
/// on the CPU. Python only because the model runtime is, so it lives in its own container like PaddleOCR.
/// </summary>
public sealed class HttpReranker(HttpClient http) : IReranker
{
    public async Task<IReadOnlyList<float>> ScoreAsync(string query, IReadOnlyList<string> passages, CancellationToken ct)
    {
        if (passages.Count == 0)
        {
            return [];
        }

        using var response = await http.PostAsJsonAsync("rerank", new RerankRequest(query, passages), ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<RerankResponse>(ct);
        var scores = result?.Scores ?? [];
        if (scores.Count != passages.Count)
        {
            throw new InvalidOperationException($"The reranker returned {scores.Count} scores for {passages.Count} passages.");
        }

        return scores;
    }

    private sealed record RerankRequest(string Query, IReadOnlyList<string> Passages);

    private sealed record RerankResponse(List<float>? Scores);
}
