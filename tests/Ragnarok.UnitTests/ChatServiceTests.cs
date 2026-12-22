using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Options;
using Ragnarok.Domain;

namespace Ragnarok.UnitTests;

public sealed class ChatServiceTests : IDisposable
{
    private readonly InMemoryDb _db = new();
    private readonly FakeEmbeddings _embeddings = new();
    private readonly FakeVectorStore _vectors = new();

    [Fact]
    public async Task AskAsync_EmitsSourcesBeforeTokensAndCompletes()
    {
        _vectors.Hits = [Hit("Entkalken alle 200 Bezüge.", page: 7, score: 0.8f)];
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel("Alle ", "200 Bezüge [1]."));

        var events = await CollectAsync(service.AskAsync(sessionId, "Wann entkalken?", CancellationToken.None));

        var sources = Assert.IsType<SourcesFound>(events[0]);
        Assert.Equal(7, Assert.Single(sources.Sources).PageNumber);
        Assert.Equal("Alle 200 Bezüge [1].", string.Concat(events.OfType<TokenReceived>().Select(t => t.Text)));
        Assert.IsType<AnswerCompleted>(events[^1]);
    }

    [Fact]
    public async Task AskAsync_PersistsQuestionAnswerAndSources_AndSetsTitle()
    {
        _vectors.Hits = [Hit("Text", page: 3, score: 0.9f)];
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel("Antwort"));

        await CollectAsync(service.AskAsync(sessionId, "  Wie entkalke ich?  ", CancellationToken.None));

        await using var db = _db.Create();
        var session = await db.ChatSessions.Include(s => s.Messages).SingleAsync(s => s.Id == sessionId);
        Assert.Equal("Wie entkalke ich?", session.Title);
        var messages = session.Messages.OrderBy(m => m.CreatedAtUtc).ToList();
        Assert.Equal(ChatRole.User, messages[0].Role);
        Assert.Equal("Wie entkalke ich?", messages[0].Content);
        Assert.Equal(ChatRole.Assistant, messages[1].Role);
        Assert.Equal("Antwort", messages[1].Content);
        Assert.Contains("\"pageNumber\":3", messages[1].SourcesJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskAsync_SystemPromptContainsRetrievedChunksAndHistoryIsSent()
    {
        _vectors.Hits = [Hit("Der Wassertank fasst 1,8 Liter.", page: 2, score: 0.7f)];
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok");
        var service = CreateService(model);

        await CollectAsync(service.AskAsync(sessionId, "Erste Frage", CancellationToken.None));
        await CollectAsync(service.AskAsync(sessionId, "Zweite Frage", CancellationToken.None));

        var prompt = model.LastPrompt!;
        Assert.Equal("system", prompt[0].Role);
        Assert.Contains("1,8 Liter", prompt[0].Content, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "user:Erste Frage", "assistant:ok", "user:Zweite Frage" },
            prompt.Skip(1).Select(m => $"{m.Role}:{m.Content}"));
    }

    [Fact]
    public async Task AskAsync_OnlyCitedSourcesAreMarked_AndStored()
    {
        _vectors.Hits = [Hit("Entkalken nach 200 Bezügen.", page: 3, score: 0.8f), Hit("Garantie 24 Monate.", page: 7, score: 0.75f)];
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel("Nach 200 Bezügen [1]."));

        var events = await CollectAsync(service.AskAsync(sessionId, "Wann entkalken?", CancellationToken.None));

        var completed = Assert.IsType<AnswerCompleted>(events[^1]);
        Assert.Equal(new[] { true, false }, completed.Sources.Select(s => s.Cited));
        var stored = await new ChatSessionService(_db, TimeProvider.System).GetMessagesAsync(sessionId, CancellationToken.None);
        Assert.Equal(3, Assert.Single(stored[^1].Sources, s => s.Cited).PageNumber);
    }

    [Fact]
    public async Task AskAsync_Refusal_CitesNothingEvenWithSearchHits()
    {
        _vectors.Hits = [Hit("Garantie 24 Monate.", page: 7, score: 0.5f)];
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel(PromptBuilder.NoContextAnswer));

        var events = await CollectAsync(service.AskAsync(sessionId, "Wer hat sie erfunden?", CancellationToken.None));

        Assert.All(Assert.IsType<AnswerCompleted>(events[^1]).Sources, s => Assert.False(s.Cited));
    }

    [Fact]
    public async Task AskAsync_EmbedsQuestionAsQuery_AndDropsHitsFarBelowTheBest()
    {
        _vectors.Hits = [Hit("Spielregel A", page: 1, score: 0.82f), Hit("Spielregel B", page: 2, score: 0.78f), Hit("Kaffee", page: 3, score: 0.55f)];
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel("ok"));

        var events = await CollectAsync(service.AskAsync(sessionId, "Regel?", CancellationToken.None));

        Assert.Equal(EmbeddingKind.Query, Assert.Single(_embeddings.Kinds));
        Assert.Equal(new[] { 1, 2 }, Assert.IsType<SourcesFound>(events[0]).Sources.Select(s => s.PageNumber));
    }

    [Fact]
    public async Task AskAsync_RetrievalFails_StillAnswersWithoutSources()
    {
        _embeddings.Fail = true;
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel(PromptBuilder.NoContextAnswer);
        var service = CreateService(model);

        var events = await CollectAsync(service.AskAsync(sessionId, "Frage", CancellationToken.None));

        Assert.Empty(Assert.IsType<SourcesFound>(events[0]).Sources);
        Assert.Contains("no matching sources", model.LastPrompt![0].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskAsync_FollowUp_SearchesWithRewrittenQuery_ButAnswersTheOriginalQuestion()
    {
        // Real case: "Was ist mit Bay und Starspire?" after "Welche Fraktionen gibt es?" found nothing about factions.
        _vectors.Hits = [Hit("Fraktionen der Erweiterungen", page: 70, score: 0.7f)];
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok");
        var service = CreateService(model);

        await CollectAsync(service.AskAsync(sessionId, "Welche Fraktionen gibt es?", CancellationToken.None));
        Assert.Empty(model.RewritePrompts); // first question: nothing to resolve, no extra model call

        model.RewriteReply = "Suchanfrage: „Welche Fraktionen gibt es in Bay und Starspire?“\nErklärung: …";
        await CollectAsync(service.AskAsync(sessionId, "Was ist mit Bay und Starspire?", CancellationToken.None));

        // The rewritten query and the question as asked are both searched.
        Assert.Equal(["Welche Fraktionen gibt es in Bay und Starspire?", "Was ist mit Bay und Starspire?"], _embeddings.Inputs[^2..]);
        Assert.Equal("Was ist mit Bay und Starspire?", model.LastPrompt![^1].Content);
        var rewriteInput = Assert.Single(model.RewritePrompts)[^1].Content;
        Assert.Contains("- Welche Fraktionen gibt es?", rewriteInput, StringComparison.Ordinal);
        Assert.DoesNotContain("ok", rewriteInput, StringComparison.Ordinal); // previous answers are not passed on
    }

    [Fact]
    public async Task AskAsync_JoinsTheBestHitWithTheRestOfItsSection()
    {
        // Real case: the page with seven expansions was three chunks; the model saw two and named five factions.
        var doc = Guid.NewGuid();
        const string header = "Regelheft › ERWEITERUNGEN MIT NEUEN FRAKTIONEN";
        ChunkPayload Chunk(int index, string body, int page = 70, string head = header) => new(doc, "regel.pdf", page, index, head + "\n" + body, false);
        _vectors.Hits = [new SearchHit(Chunk(5, "Sturmküste: Seefahrer."), 0.6f), new SearchHit(Chunk(6, "Glutberg: Schmiede."), 0.55f)];
        _vectors.StoredChunks.AddRange(
        [
            Chunk(3, "Andere Seite.", page: 69),
            Chunk(4, "Sternenturm: Gelehrte."),
            Chunk(5, "Sturmküste: Seefahrer."),
            Chunk(6, "Glutberg: Schmiede."),
            Chunk(7, "Nebeltal: Seher."),
            Chunk(8, "Etwas anderes.", head: "Regelheft › SPIELENDE"),
        ]);
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok");

        var events = await CollectAsync(CreateService(model).AskAsync(sessionId, "Welche Fraktionen gibt es?", CancellationToken.None));

        // One source with the whole section in reading order; the second hit is part of it and not sent twice.
        var source = Assert.Single(Assert.IsType<SourcesFound>(events[0]).Sources);
        Assert.Equal(70, source.PageNumber);
        var prompt = model.LastPrompt![0].Content;
        var order = new[] { "Sternenturm", "Sturmküste", "Glutberg", "Nebeltal" }.Select(f => prompt.IndexOf(f, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.DoesNotContain("Andere Seite", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Etwas anderes", prompt, StringComparison.Ordinal);
        Assert.Equal(1, prompt.Split("Glutberg").Length - 1);
    }

    [Fact]
    public async Task AskAsync_JoinsSeveralHitsOfOneSection_AlsoBelowTheBestHits()
    {
        // Real case: three chunks of the page with seven expansions were hits 4, 5 and 7; only the two best hits
        // were joined, so the model saw three loose pieces and answered that the names were not in the documents.
        var doc = Guid.NewGuid();
        ChunkPayload Chunk(int index, string body) => new(doc, "regel.pdf", 70, index, "Regelheft › ERWEITERUNGEN\n" + body, false);
        _vectors.Hits =
        [
            Hit("Anderes A", page: 1, score: 0.6f), Hit("Anderes B", page: 2, score: 0.58f), Hit("Anderes C", page: 3, score: 0.57f),
            new SearchHit(Chunk(10, "Sternenturm: Gelehrte."), 0.55f), new SearchHit(Chunk(12, "Nebeltal: Seher."), 0.54f),
        ];
        _vectors.StoredChunks.AddRange([Chunk(10, "Sternenturm: Gelehrte."), Chunk(11, "Glutberg: Schmiede."), Chunk(12, "Nebeltal: Seher.")]);
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok");

        var events = await CollectAsync(CreateService(model).AskAsync(sessionId, "Wie heißen die Fraktionen?", CancellationToken.None));

        var sources = Assert.IsType<SourcesFound>(events[0]).Sources;
        Assert.Equal(4, sources.Count);
        Assert.Single(sources, s => s.PageNumber == 70);
        var prompt = model.LastPrompt![0].Content;
        Assert.True(prompt.IndexOf("Sternenturm", StringComparison.Ordinal) < prompt.IndexOf("Glutberg", StringComparison.Ordinal));
        Assert.True(prompt.IndexOf("Glutberg", StringComparison.Ordinal) < prompt.IndexOf("Nebeltal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AskAsync_ThirdBestHit_IsJoinedWithItsSection()
    {
        // Real case (shape only): a list of enemy types ran over two pages. The first page was hits 1 and 2, the
        // second page hit 3. Only the two best hits were joined, so the second page came as one chunk and the last
        // entries of the list, in its next chunks, were missing from the answer.
        var doc = Guid.NewGuid();
        ChunkPayload Chunk(int page, int index, string body) => new(doc, "regel.pdf", page, index, "Regelheft › GEGNER\n" + body, false);
        _vectors.Hits =
        [
            new SearchHit(Chunk(30, 1, "Trolle: zäh."), 0.9f), new SearchHit(Chunk(29, 0, "Gegner allgemein."), 0.85f),
            new SearchHit(Chunk(31, 7, "Wächter: Roboter."), 0.8f),
        ];
        _vectors.StoredChunks.AddRange([Chunk(31, 7, "Wächter: Roboter."), Chunk(31, 8, "Türme: unbeweglich."), Chunk(31, 9, "Bibliothekare: Bosse.")]);
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok");

        await CollectAsync(CreateService(model).AskAsync(sessionId, "Welche Gegner gibt es?", CancellationToken.None));

        var prompt = model.LastPrompt![0].Content;
        Assert.Contains("Türme: unbeweglich.", prompt, StringComparison.Ordinal);
        Assert.Contains("Bibliothekare: Bosse.", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskAsync_LoadingNeighboursFails_AnswersWithTheHitsAsFound()
    {
        _vectors.Hits = [Hit("Text", page: 1, score: 0.7f)];
        _vectors.FailGetChunks = true;
        var sessionId = await CreateSessionAsync();

        var events = await CollectAsync(CreateService(new FakeChatModel("ok")).AskAsync(sessionId, "Frage", CancellationToken.None));

        Assert.Single(Assert.IsType<SourcesFound>(events[0]).Sources);
        Assert.IsType<AnswerCompleted>(events[^1]);
    }

    [Fact]
    public async Task AskAsync_RewriteFails_SearchesWithTheQuestionItself()
    {
        _vectors.Hits = [Hit("Text", page: 1, score: 0.7f)];
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok") { FailRewrite = true };
        var service = CreateService(model);

        await CollectAsync(service.AskAsync(sessionId, "Erste Frage", CancellationToken.None));
        var events = await CollectAsync(service.AskAsync(sessionId, "Und danach?", CancellationToken.None));

        Assert.Equal("Und danach?", _embeddings.Inputs[^1]);
        Assert.IsType<AnswerCompleted>(events[^1]);
    }

    [Fact]
    public async Task AskAsync_StandaloneFollowUp_IsSearchedOnce()
    {
        _vectors.Hits = [Hit("Text", page: 1, score: 0.7f)];
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel("ok")); // rewrite echoes the question: nothing to resolve

        await CollectAsync(service.AskAsync(sessionId, "Welche Fraktionen gibt es?", CancellationToken.None));
        await CollectAsync(service.AskAsync(sessionId, "Wie sieht eine Spielrunde aus?", CancellationToken.None));

        Assert.Equal(["Welche Fraktionen gibt es?", "Wie sieht eine Spielrunde aus?"], _embeddings.Inputs);
    }

    [Fact]
    public async Task AskAsync_OldAnswersLeaveTheHistory_QuestionsStay()
    {
        // Real case: "there are four factions" was repeated in later answers although new sources listed more.
        _vectors.Hits = [Hit("Text", page: 1, score: 0.7f)];
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("ok");
        var service = CreateService(model);

        foreach (var question in new[] { "Frage 1", "Frage 2", "Frage 3" })
        {
            await CollectAsync(service.AskAsync(sessionId, question, CancellationToken.None));
        }

        Assert.Equal(
            new[] { "user:Frage 1", "user:Frage 2", "assistant:ok", "user:Frage 3" },
            model.LastPrompt!.Skip(1).Select(m => $"{m.Role}:{m.Content}"));
    }

    [Fact]
    public async Task AskAsync_OneDocumentDoesNotTakeEverySlot()
    {
        var guide = Guid.NewGuid();
        var rulebook = new ChunkPayload(Guid.NewGuid(), "regelheft.pdf", 8, 0, "Spielaufbau laut Regelheft", IsOcr: false);
        _vectors.Hits = Enumerable.Range(0, 10)
            .Select(i => new SearchHit(new ChunkPayload(guide, "fanheft.pdf", i + 1, i, $"Aufbau Schritt {i} mit eigenem Text {i}", IsOcr: false), 0.6f - (i * 0.001f)))
            .Append(new SearchHit(rulebook, 0.58f))
            .ToList();
        var sessionId = await CreateSessionAsync();
        var service = CreateService(new FakeChatModel("ok"));

        var events = await CollectAsync(service.AskAsync(sessionId, "Wie wird das Spiel aufgebaut?", CancellationToken.None));

        var sources = Assert.IsType<SourcesFound>(events[0]).Sources;
        Assert.Equal(new RagOptions().TopK, sources.Count);
        Assert.Contains(sources, s => s.FileName == "regelheft.pdf"); // 11th of 11 by score, without the limit it would be cut
    }

    [Fact]
    public async Task AskAsync_TellsTheModelWhenTheSourcesWerePublished()
    {
        Guid oldId, newId;
        await using (var db = _db.Create())
        {
            var old = new Document { FileName = "regeln.pdf", StoragePath = "a", Sha256 = "a", PublishedOn = new DateOnly(2015, 3, 1) };
            var errata = new Document { FileName = "errata.pdf", StoragePath = "b", Sha256 = "b", PublishedOn = new DateOnly(2022, 11, 1) };
            db.Documents.AddRange(old, errata);
            await db.SaveChangesAsync();
            (oldId, newId) = (old.Id, errata.Id);
        }

        _vectors.Hits =
        [
            new SearchHit(new ChunkPayload(oldId, "regeln.pdf", 4, 0, "Ein Held darf 2 Felder ziehen.", IsOcr: false), 0.8f),
            new SearchHit(new ChunkPayload(newId, "errata.pdf", 1, 0, "Korrektur: Ein Held darf 3 Felder ziehen.", IsOcr: false), 0.78f),
        ];
        var sessionId = await CreateSessionAsync();
        var model = new FakeChatModel("3 Felder [2].");
        var service = CreateService(model);

        await CollectAsync(service.AskAsync(sessionId, "Wie weit zieht ein Held?", CancellationToken.None));

        var system = model.LastPrompt![0].Content;
        Assert.Contains("regeln.pdf, page 4 (published 2015-03)", system, StringComparison.Ordinal);
        Assert.Contains("errata.pdf, page 1 (published 2022-11)", system, StringComparison.Ordinal);
        Assert.Contains("follow the newer one", system, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskAsync_UnknownSession_Throws()
    {
        var service = CreateService(new FakeChatModel("x"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CollectAsync(service.AskAsync(Guid.NewGuid(), "Frage", CancellationToken.None)));
    }

    private ChatService CreateService(FakeChatModel model) =>
        new(
            _db,
            _embeddings,
            _vectors,
            model,
            Microsoft.Extensions.Options.Options.Create(new RagOptions()),
            TimeProvider.System,
            NullLogger<ChatService>.Instance);

    private async Task<Guid> CreateSessionAsync() =>
        await new ChatSessionService(_db, TimeProvider.System).CreateAsync(CancellationToken.None);

    private static SearchHit Hit(string text, int page, float score) =>
        new(new ChunkPayload(Guid.NewGuid(), "handbuch.pdf", page, 0, text, IsOcr: false), score);

    private static async Task<List<ChatEvent>> CollectAsync(IAsyncEnumerable<ChatEvent> events)
    {
        var list = new List<ChatEvent>();
        await foreach (var e in events)
        {
            list.Add(e);
        }

        return list;
    }

    public void Dispose() => _db.Dispose();
}
