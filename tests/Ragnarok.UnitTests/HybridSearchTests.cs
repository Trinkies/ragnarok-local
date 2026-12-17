using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Options;
using Ragnarok.Domain;

namespace Ragnarok.UnitTests;

public sealed class KeywordEncoderTests
{
    [Fact]
    public void Words_FoldCaseAndAccents_DropStopWordsAndSingleLetters()
    {
        var words = KeywordEncoder.Words("Welcher Härtegrad wurde für die Straße gemessen? 18 °dH, K3 a").ToList();

        Assert.Equal(new[] { "hartegrad", "strasse", "gemessen", "18", "dh", "k3" }, words);
    }

    [Fact]
    public void Words_DropQuestionWordsThatSayNothingAboutTheTopic() =>
        Assert.Equal(new[] { "fraktionen" }, KeywordEncoder.Words("Wie viele Fraktionen gibt es insgesamt?"));

    [Fact]
    public void Document_HeaderTermsWeighMore()
    {
        // A section named after the question's topic beats a chunk that mentions the word once in passing.
        var section = KeywordEncoder.EncodeDocument("Regel › FRAKTIONEN\nSturmküste und Glutberg.");
        var passing = KeywordEncoder.EncodeDocument("Regel › AUFBAU\nJede Fraktionen-Mappe liegt bereit.");
        var term = KeywordEncoder.EncodeQuery("fraktionen").Indices[0];

        float Weight(SparseVector v) => v.Values[v.Indices.ToList().IndexOf(term)];
        Assert.True(Weight(section) > Weight(passing));
    }

    [Fact]
    public void Query_FindsCompoundThroughFourLetterPieces()
    {
        var query = KeywordEncoder.EncodeQuery("Wann wurde die K3 zuletzt gewartet?");
        var protocol = KeywordEncoder.EncodeDocument("WARTUNGSPROTOKOLL – Seite 2");
        var manual = KeywordEncoder.EncodeDocument("Leeren Sie die Tresterschale täglich.");

        // "gewartet" and "wartungsprotokoll" share the piece "wart"; the manual shares nothing.
        Assert.NotEmpty(query.Indices.Intersect(protocol.Indices));
        Assert.Empty(query.Indices.Intersect(manual.Indices));
    }

    [Fact]
    public void Document_SaturatesRepeatedTerms_AndIsSortedAndDistinct()
    {
        var once = KeywordEncoder.EncodeDocument("Garantie");
        var often = KeywordEncoder.EncodeDocument("Garantie Garantie Garantie Garantie");
        var word = KeywordEncoder.Hash("garantie");

        var weightOnce = once.Values[once.Indices.ToList().IndexOf(word)];
        var weightOften = often.Values[often.Indices.ToList().IndexOf(word)];
        Assert.True(weightOften > weightOnce);
        Assert.True(weightOften < 4 * weightOnce, "BM25 saturation: four times the word is not four times the weight");
        Assert.Equal(often.Indices.OrderBy(i => i), often.Indices);
        Assert.Equal(often.Indices.Distinct().Count(), often.Indices.Count);
    }

    [Fact]
    public void OnlyStopWords_GivesEmptyQuery() =>
        Assert.True(KeywordEncoder.EncodeQuery("Was ist das?").IsEmpty);

    [Fact]
    public void Hash_IsStable() =>
        Assert.Equal(KeywordEncoder.Hash("wart"), KeywordEncoder.Hash("wart"));
}

public sealed class HybridRankerTests
{
    private static readonly Guid Manual = Guid.NewGuid();
    private static readonly Guid Protocol = Guid.NewGuid();
    private static readonly Guid Garden = Guid.NewGuid();

    [Fact]
    public void Fuse_KeywordMatchMovesToTheFront()
    {
        // Real case: the protocol page with the answer was the 6th of 6 semantic hits.
        var semantic = new[] { Hit(Manual, 0, 0.47f), Hit(Manual, 1, 0.46f), Hit(Protocol, 0, 0.45f), Hit(Protocol, 1, 0.41f) };
        var keyword = new[] { Hit(Protocol, 1, 7.1f), Hit(Protocol, 0, 6.3f) };

        var fused = HybridRanker.Fuse(semantic, keyword, maxScoreGap: 0.1f, rescue: 2, topK: 6);

        Assert.Equal(new[] { (Protocol, 1), (Protocol, 0), (Manual, 0), (Manual, 1) }, fused.Select(Key));
        Assert.Equal(0.41f, fused[0].Score); // cosine score stays for display
    }

    [Fact]
    public void Fuse_RescuesTopKeywordHitDroppedByCutOff_ButNotOneBelowMinimum()
    {
        var semantic = new[] { Hit(Garden, 0, 0.70f), Hit(Garden, 1, 0.55f) };   // 0.55 is below the 0.1 cut-off
        var keyword = new[] { Hit(Garden, 1, 5f), Hit(Manual, 3, 4f) };           // manual chunk is not in the semantic hits at all

        var fused = HybridRanker.Fuse(semantic, keyword, maxScoreGap: 0.1f, rescue: 2, topK: 6);

        Assert.Equal(new[] { (Garden, 1), (Garden, 0) }, fused.Select(Key).OrderByDescending(k => k.Item2));
        Assert.DoesNotContain(fused, h => h.Payload.DocumentId == Manual);
    }

    [Fact]
    public void Fuse_WithoutRescue_KeepsTheCutOff()
    {
        var semantic = new[] { Hit(Garden, 0, 0.70f), Hit(Garden, 1, 0.55f) };
        var keyword = new[] { Hit(Garden, 1, 5f) };

        var fused = HybridRanker.Fuse(semantic, keyword, maxScoreGap: 0.1f, rescue: 0, topK: 6);

        Assert.Equal((Garden, 0), Key(Assert.Single(fused)));
    }

    [Fact]
    public void Fuse_WithoutKeywordHits_IsTheSemanticOrderAndRespectsTopK()
    {
        var semantic = Enumerable.Range(0, 8).Select(i => Hit(Manual, i, 0.8f - (i * 0.01f))).ToList();

        var fused = HybridRanker.Fuse(semantic, [], maxScoreGap: 0.1f, rescue: 2, topK: 6);

        Assert.Equal(Enumerable.Range(0, 6), fused.Select(h => h.Payload.ChunkIndex));
    }

    [Fact]
    public void MergeQueries_KeepsTheHitsOfTheQuestionAsAsked()
    {
        // Real case: "Wie sieht eine Spielrunde aus?" after two questions about factions was searched as a question
        // about factions; the page on the course of a round was missing although the question alone found it.
        var rewritten = new[] { Hit(Manual, 0, 0.56f), Hit(Manual, 1, 0.55f), Hit(Protocol, 0, 0.54f) };
        var asked = new[] { Hit(Garden, 4, 0.66f), Hit(Protocol, 0, 0.60f) };

        var merged = HybridRanker.MergeQueries(rewritten, asked);

        // Found by both first, then the lists alternate; the rewrite wins ties. Each hit appears once, with its best score.
        Assert.Equal(new[] { (Protocol, 0), (Manual, 0), (Garden, 4), (Manual, 1) }, merged.Select(Key));
        Assert.Equal(0.60f, merged[0].Score);
    }

    private static (Guid, int) Key(SearchHit hit) => (hit.Payload.DocumentId, hit.Payload.ChunkIndex);

    internal static SearchHit Hit(Guid documentId, int chunk, float score) =>
        new(new ChunkPayload(documentId, "d.pdf", 1, chunk, $"Text {chunk}", IsOcr: false), score);
}

public sealed class SearchModeTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeVectorStore _vectors = new();
    private readonly FakeEmbeddings _embeddings = new();

    [Fact]
    public async Task Hybrid_IsDefault_AndAsksBothSearches()
    {
        _vectors.Hits = [HybridRankerTests.Hit(Guid.NewGuid(), 0, 0.8f)];
        var sessionId = await Sessions().CreateAsync(CancellationToken.None);

        await AskAsync(sessionId, "Wann wurde die K3 gewartet?");

        Assert.Equal(1, _vectors.Searches);
        Assert.Equal(1, _vectors.KeywordSearches);
        Assert.False(_vectors.LastKeywordQuery!.IsEmpty);
    }

    [Fact]
    public async Task Semantic_SkipsKeywordSearch()
    {
        _vectors.Hits = [HybridRankerTests.Hit(Guid.NewGuid(), 0, 0.8f)];
        var sessionId = await Sessions().CreateAsync(null, SearchMode.Semantic, CancellationToken.None);

        await AskAsync(sessionId, "Frage zur Garantie");

        Assert.Equal(1, _vectors.Searches);
        Assert.Equal(0, _vectors.KeywordSearches);
    }

    [Fact]
    public async Task Keyword_UsesOnlyKeywordHits_WithoutEmbedding()
    {
        var doc = Guid.NewGuid();
        _vectors.KeywordHits = [HybridRankerTests.Hit(doc, 4, 9.5f)];
        var sessionId = await Sessions().CreateAsync(null, SearchMode.Keyword, CancellationToken.None);

        var events = await AskAsync(sessionId, "Aktionsphase");

        Assert.Equal(0, _vectors.Searches);
        Assert.Empty(_embeddings.Inputs);
        Assert.Equal(doc, Assert.Single(Assert.IsType<SourcesFound>(events[0]).Sources).DocumentId);
    }

    [Fact]
    public async Task SetSearchMode_IsStoredWithTheConversation()
    {
        var sessionId = await Sessions().CreateAsync(CancellationToken.None);

        Assert.True(await Sessions().SetSearchModeAsync(sessionId, SearchMode.Keyword, CancellationToken.None));
        Assert.False(await Sessions().SetSearchModeAsync(Guid.NewGuid(), SearchMode.Keyword, CancellationToken.None));
        Assert.Equal(SearchMode.Keyword, (await Sessions().GetAsync(sessionId, CancellationToken.None))!.SearchMode);
    }

    private ChatSessionService Sessions() => new(_db, TimeProvider.System);

    private async Task<List<ChatEvent>> AskAsync(Guid sessionId, string question)
    {
        var service = new ChatService(
            _db, _embeddings, _vectors, new FakeChatModel("Antwort [1]."),
            Microsoft.Extensions.Options.Options.Create(new RagOptions()), TimeProvider.System, NullLogger<ChatService>.Instance);
        var events = new List<ChatEvent>();
        await foreach (var e in service.AskAsync(sessionId, question, CancellationToken.None))
        {
            events.Add(e);
        }

        return events;
    }

    public void Dispose() => _db.Dispose();
}
