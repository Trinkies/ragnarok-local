using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Options;
using Ragnarok.Infrastructure;
using Ragnarok.Infrastructure.Reranking;

namespace Ragnarok.UnitTests;

public sealed class RerankingTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeEmbeddings _embeddings = new();
    private readonly FakeVectorStore _vectors = new();

    [Fact]
    public void Pool_JoinsListsInOrder_WithoutRepeatingAChunk_UpToTheMaximum()
    {
        var a = Hit("A", 0.9f);
        var b = Hit("B", 0.8f);
        var c = Hit("C", 0.7f);
        var d = Hit("D", 0.6f);

        var pool = Reranking.Pool(3, [a, b], [b, c], [d]);

        Assert.Equal(["A", "B", "C"], pool.Select(h => h.Payload.Text));
    }

    [Fact]
    public void Apply_OrdersByRerankerScore_ReplacesTheScore_AndDropsUnrelatedHits()
    {
        var pool = new[] { Hit("A", 0.9f), Hit("B", 0.8f), Hit("C", 0.7f), Hit("D", 0.6f) };

        var ranked = Reranking.Apply(pool, [0.2f, 0.01f, 0.9f, 0.2f], minScore: 0.05f);

        Assert.Equal(["C", "A", "D"], ranked.Select(h => h.Payload.Text)); // A before D: tie keeps the pool order
        Assert.Equal(0.9f, ranked[0].Score);
    }

    [Fact]
    public void Apply_WrongNumberOfScores_Throws()
    {
        Assert.Throws<ArgumentException>(() => Reranking.Apply([Hit("A", 0.9f)], [0.5f, 0.5f], 0.05f));
    }

    [Fact]
    public async Task AskAsync_RerankerBringsBackTheListThatTheSearchRankedLow()
    {
        // Real case: "Welche Fraktionen gibt es?" found pages that mention factions in passing; the page that lists
        // all expansions fell under the relative cut-off, and a keyword hit naming them was not plausible enough.
        var listPage = Hit("Erweiterungen: Sternenturm, Glutberg, Nebeltal.", 0.40f);
        var keywordOnly = Hit("Fraktionen im Grundspiel: Lichtorden, Schattenhof.", 1f);
        _vectors.Hits = [Hit("Wähle eine Fraktion.", 0.60f), Hit("Jede Fraktion hat Helden.", 0.58f), listPage];
        _vectors.KeywordHits = [keywordOnly];
        var reranker = new FakeReranker(new Dictionary<string, float>
        {
            [listPage.Payload.Text] = 0.92f,
            [keywordOnly.Payload.Text] = 0.88f,
            ["Wähle eine Fraktion."] = 0.30f,
            ["Jede Fraktion hat Helden."] = 0.02f,
        });

        var sources = await AskAsync(reranker, "Welche Fraktionen gibt es?");

        Assert.Equal(
            [listPage.Payload.Text, keywordOnly.Payload.Text, "Wähle eine Fraktion."],
            sources.Select(s => s.Text));
        Assert.Equal(0.92f, sources[0].Score);
        var call = Assert.Single(reranker.Calls);
        Assert.Equal("Welche Fraktionen gibt es?", call.Query);
        Assert.Equal(4, call.Passages.Count);
    }

    [Fact]
    public async Task AskAsync_FollowUp_OrdersTheHitsOfBothQueriesByTheirBetterRerankerScore()
    {
        // Real case: a chunk both searches kept with a low score (0,10) came first, ahead of chunks with 0,50,
        // because the rank fusion favours chunks found twice. Reranker scores can be compared directly.
        const string rewritten = "Wie viele Fraktionen gibt es insgesamt?";
        const string asked = "Ich hatte zehn in Erinnerung";
        _vectors.Hits = [Hit("Weak", 0.6f), Hit("ForRewrite", 0.59f), Hit("ForAsked", 0.58f)];
        var reranker = new FakeReranker(new Dictionary<string, float>())
        {
            ByQuery = (query, passage) => (query, passage) switch
            {
                (_, "Weak") => 0.10f,
                (rewritten, "ForRewrite") => 0.60f,
                (asked, "ForAsked") => 0.50f,
                _ => 0.01f,
            },
        };
        var model = new FakeChatModel("ok");
        var service = new ChatService(
            _db, _embeddings, _vectors, model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions { ExpandSections = 0 }),
            TimeProvider.System, NullLogger<ChatService>.Instance, reranker);
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);
        await foreach (var _ in service.AskAsync(sessionId, "Welche Fraktionen gibt es?", CancellationToken.None))
        {
        }

        model.RewriteReply = rewritten;
        var events = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, asked, CancellationToken.None))
        {
            events.Add(e);
        }

        var sources = Assert.IsType<SourcesFound>(events[0]).Sources;
        Assert.Equal(["ForRewrite", "ForAsked", "Weak"], sources.Select(s => s.Excerpt));
        Assert.Equal([0.60f, 0.50f, 0.10f], sources.Select(s => s.Score));
    }

    [Fact]
    public async Task AskAsync_FollowUp_WordingWithNothingRelated_AddsNoHitsInSearchOrder()
    {
        // Real case: "Ich dachte, es sind 10 mit den Erweiterungen" had no related chunk; its search order (cosine
        // scores 0,5–0,6) was fused with the re-ranked hits of the rewritten query and put a table of contents first.
        const string rewritten = "Wie viele Fraktionen gibt es mit allen Erweiterungen?";
        const string asked = "Ich dachte es sind 10";
        _vectors.Hits = [Hit("Inhaltsverzeichnis", 0.61f), Hit("Erweiterungen mit neuen Fraktionen", 0.55f)];
        var reranker = new FakeReranker(new Dictionary<string, float>())
        {
            ByQuery = (query, passage) => (query, passage) switch
            {
                (rewritten, "Erweiterungen mit neuen Fraktionen") => 0.55f,
                _ => 0.01f,
            },
        };
        var model = new FakeChatModel("ok");
        var service = new ChatService(
            _db, _embeddings, _vectors, model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions { ExpandSections = 0 }),
            TimeProvider.System, NullLogger<ChatService>.Instance, reranker);
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);
        await foreach (var _ in service.AskAsync(sessionId, "Wie viele Fraktionen gibt es?", CancellationToken.None))
        {
        }

        model.RewriteReply = rewritten;
        var events = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, asked, CancellationToken.None))
        {
            events.Add(e);
        }

        var source = Assert.Single(Assert.IsType<SourcesFound>(events[0]).Sources);
        Assert.Equal("Erweiterungen mit neuen Fraktionen", source.Excerpt);
    }

    [Theory]
    [InlineData("Wie viele Fraktionen gibt es insgesamt?", "Welche Fraktionen gibt es insgesamt?")]
    [InlineData("Wieviele Fraktionen gibt es?", "Welche Fraktionen gibt es?")]
    [InlineData("How many factions are there?", "Which factions are there?")]
    [InlineData("Welche Fraktionen gibt es?", null)]
    [InlineData("Wie viele", null)]
    public void CountQuestion_IsAlsoAskedAsAListQuestion(string question, string? list)
    {
        Assert.Equal(list, CountQuestion.AsListQuestion(question));
    }

    [Fact]
    public async Task AskAsync_CountQuestion_FindsTheListThatNeverStatesTheNumber()
    {
        // Real case: "Wie viele Fraktionen gibt es insgesamt?" rated the page listing seven expansions too low to
        // appear; "Welche Fraktionen gibt es?" rated it high.
        const string list = "Erweiterungen: Sternenturm, Glutberg, Nebeltal.";
        _vectors.Hits = [Hit("Jede Fraktion hat 7 Einheiten.", 0.6f), Hit(list, 0.5f)];
        var reranker = new FakeReranker(new Dictionary<string, float>())
        {
            ByQuery = (query, passage) => (query.StartsWith("Welche", StringComparison.Ordinal), passage) switch
            {
                (true, list) => 0.9f,
                (_, "Jede Fraktion hat 7 Einheiten.") => 0.3f,
                _ => 0.01f,
            },
        };

        var sources = await AskAsync(reranker, "Wie viele Fraktionen gibt es insgesamt?");

        Assert.Equal([list, "Jede Fraktion hat 7 Einheiten."], sources.Select(s => s.Text));
        Assert.Contains(reranker.Calls, c => c.Query == "Welche Fraktionen gibt es insgesamt?");
    }

    [Fact]
    public void MergeOrKeepTheClearlyBetter_DropsTheWordingWhoseBestHitIsFarWorse()
    {
        var list = Hit("Erweiterungen", 0.14f);
        IReadOnlyList<SearchHit> asked = [Hit("Grundspiel", 0.70f), Hit("Aufbau", 0.27f), list];
        IReadOnlyList<SearchHit> rewritten = [Hit("Allianz", 0.17f), Hit("Szenario", 0.16f), Hit("Runde", 0.15f)];

        Assert.Same(asked, Reranking.MergeOrKeepTheClearlyBetter(rewritten, asked));
        Assert.Same(asked, Reranking.MergeOrKeepTheClearlyBetter(asked, rewritten));
        Assert.Equal(4, Reranking.MergeOrKeepTheClearlyBetter(asked, [Hit("Allianz", 0.30f)]).Count); // not 3 times better: merged
    }

    [Fact]
    public async Task AskAsync_NewTopicRewrittenWithTheOldOne_KeepsTheHitsOfTheQuestionAsked()
    {
        // Real case: after a question about turns, "Welche Fraktionen gibt es und wie heißen sie?" was rewritten into
        // "… gibt es in einem Zug …". Its weak hits (0,17–0,14) were merged by score and pushed the list page,
        // ranked 0,14 for the question as asked, out of the sources.
        const string rewritten = "Welche Fraktionen gibt es in einem Zug?";
        const string asked = "Welche Fraktionen gibt es?";
        string[] weak = ["Allianz A", "Allianz B", "Runde", "Szenario", "Aufbau", "Karte", "Ziel", "Bonus"];
        _vectors.Hits = [Hit("Grundspiel", 0.6f), .. weak.Select(w => Hit(w, 0.5f)), Hit("Erweiterungen", 0.4f)];
        var reranker = new FakeReranker(new Dictionary<string, float>())
        {
            ByQuery = (query, passage) => (query, passage) switch
            {
                (asked, "Grundspiel") => 0.70f,
                (asked, "Erweiterungen") => 0.14f,
                (rewritten, _) when weak.Contains(passage) => 0.17f,
                _ => 0.01f,
            },
        };
        var model = new FakeChatModel("ok");
        var service = new ChatService(
            _db, _embeddings, _vectors, model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions { ExpandSections = 0 }),
            TimeProvider.System, NullLogger<ChatService>.Instance, reranker);
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);
        await foreach (var _ in service.AskAsync(sessionId, "Wie läuft ein Zug ab?", CancellationToken.None))
        {
        }

        model.RewriteReply = rewritten;
        var events = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, asked, CancellationToken.None))
        {
            events.Add(e);
        }

        var sources = Assert.IsType<SourcesFound>(events[0]).Sources;
        Assert.Equal(["Grundspiel", "Erweiterungen"], sources.Select(s => s.Excerpt));
    }

    [Fact]
    public void MergeByScore_KeepsEachChunkOnceWithItsBetterScore()
    {
        var a = Hit("A", 0.2f);
        var b = Hit("B", 0.7f);

        var merged = Reranking.MergeByScore([a, b], [a with { Score = 0.9f }]);

        Assert.Equal(["A", "B"], merged.Select(h => h.Payload.Text));
        Assert.Equal(0.9f, merged[0].Score);
    }

    [Fact]
    public async Task AskAsync_RerankerFails_UsesTheSearchOrder()
    {
        _vectors.Hits = [Hit("Erster", 0.7f), Hit("Zweiter", 0.68f)];
        var reranker = new FakeReranker(new Dictionary<string, float>()) { Fail = true };

        var sources = await AskAsync(reranker, "Frage");

        Assert.Equal(["Erster", "Zweiter"], sources.Select(s => s.Text));
    }

    [Fact]
    public async Task AskAsync_RerankerTimesOut_UsesTheSearchOrder()
    {
        // HttpClient's timeout surfaces as TaskCanceledException; it must not end the answer like a closed tab.
        _vectors.Hits = [Hit("Erster", 0.7f), Hit("Zweiter", 0.68f)];
        var reranker = new FakeReranker(new Dictionary<string, float>()) { TimeOut = true };

        var sources = await AskAsync(reranker, "Frage");

        Assert.Equal(["Erster", "Zweiter"], sources.Select(s => s.Text));
    }

    [Fact]
    public async Task AskAsync_RerankerRatesEverythingUnrelated_UsesTheSearchOrder()
    {
        _vectors.Hits = [Hit("Erster", 0.7f), Hit("Zweiter", 0.68f)];
        var reranker = new FakeReranker(new Dictionary<string, float> { ["Erster"] = 0.01f, ["Zweiter"] = 0.02f });

        var sources = await AskAsync(reranker, "Frage");

        Assert.Equal(["Erster", "Zweiter"], sources.Select(s => s.Text));
    }

    [Fact]
    public async Task HttpReranker_PostsQueryAndPassages_AndReadsTheScores()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"scores":[0.9,0.1]}"""));
        var reranker = new HttpReranker(new HttpClient(handler) { BaseAddress = new Uri("http://reranker:8867") });

        var scores = await reranker.ScoreAsync("Welche Fraktionen?", ["Liste", "Kampf"], CancellationToken.None);

        Assert.Equal([0.9f, 0.1f], scores);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/rerank", request.Path);
        Assert.Contains("\"query\":\"Welche Fraktionen?\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"passages\":[\"Liste\",\"Kampf\"]", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpReranker_WrongNumberOfScores_Throws()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("""{"scores":[0.9]}"""));
        var reranker = new HttpReranker(new HttpClient(handler) { BaseAddress = new Uri("http://reranker:8867") });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reranker.ScoreAsync("Frage", ["A", "B"], CancellationToken.None));
    }

    [Fact]
    public async Task HttpReranker_ServerError_Throws()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var reranker = new HttpReranker(new HttpClient(handler) { BaseAddress = new Uri("http://reranker:8867") });

        await Assert.ThrowsAsync<HttpRequestException>(() => reranker.ScoreAsync("Frage", ["A"], CancellationToken.None));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("http://reranker:8867", true)]
    public void AddInfrastructure_RegistersTheRerankerOnlyWithAUrl(string? url, bool registered)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Reranker:Url"] = url })
            .Build();
        using var provider = new ServiceCollection().AddLogging().AddInfrastructure(configuration).BuildServiceProvider();

        Assert.Equal(registered, provider.GetService<IReranker>() is HttpReranker);
    }

    private async Task<List<(string Text, float Score)>> AskAsync(IReranker reranker, string question)
    {
        var service = new ChatService(
            _db, _embeddings, _vectors, new FakeChatModel("ok"),
            Microsoft.Extensions.Options.Options.Create(new RagOptions { ExpandSections = 0 }),
            TimeProvider.System, NullLogger<ChatService>.Instance, reranker);
        var sessionId = await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);
        var model = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, question, CancellationToken.None))
        {
            model.Add(e);
        }

        return Assert.IsType<SourcesFound>(model[0]).Sources.Select(s => (s.Excerpt, s.Score)).ToList();
    }

    private static SearchHit Hit(string text, float score) =>
        new(new ChunkPayload(Guid.NewGuid(), "regel.pdf", 1, 0, text, IsOcr: false), score);

    public void Dispose() => _db.Dispose();
}
