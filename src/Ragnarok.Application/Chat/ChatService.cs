using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Ingestion;
using Ragnarok.Application.Options;
using Ragnarok.Domain;

namespace Ragnarok.Application.Chat;

/// <summary>
/// A retrieved chunk that was sent to the model. <see cref="Cited"/> marks the ones the answer actually
/// used (see <see cref="SourceAttribution"/>); only those are shown as sources.
/// </summary>
public sealed record SourceRef(int Number, Guid DocumentId, string FileName, int PageNumber, float Score, string Excerpt, bool Cited = false);

/// <summary>Events streamed to the UI while an answer is generated.</summary>
public abstract record ChatEvent;

public sealed record SourcesFound(IReadOnlyList<SourceRef> Sources) : ChatEvent;

public sealed record TokenReceived(string Text) : ChatEvent;

/// <summary>The answer is stored; <see cref="Sources"/> now carries which ones were cited.</summary>
public sealed record AnswerCompleted(Guid MessageId, IReadOnlyList<SourceRef> Sources) : ChatEvent;

/// <summary>
/// The RAG loop: embed the question, retrieve similar chunks, build a grounded prompt,
/// stream the answer from the local model and persist both sides of the exchange.
/// </summary>
public sealed class ChatService(
    IAppDbContextFactory dbFactory,
    IEmbeddingModel embeddings,
    IVectorStore vectorStore,
    IChatModel chatModel,
    IOptions<RagOptions> options,
    TimeProvider clock,
    ILogger<ChatService> logger,
    IReranker? reranker = null)
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly RagOptions _options = options.Value;

    public async IAsyncEnumerable<ChatEvent> AskAsync(
        Guid sessionId,
        string question,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        question = question.Trim();

        var (history, scope, mode, priorities, glossary) = await SaveQuestionAndLoadHistoryAsync(sessionId, question, ct);

        var groups = Glossary.Parse(glossary);
        var rewritten = await SearchQueryAsync(history, question, ct);
        var (searchQuery, terms) = GlossaryExpansion.Expand(rewritten, groups);
        var found = await RetrieveAsync(searchQuery, scope, mode, ct);
        if (rewritten != question)
        {
            // A small model sometimes carries the topic of earlier questions into a question that needed no
            // rewriting ("Wie sieht eine Spielrunde aus?" after questions about factions). Searching the question
            // as asked as well keeps its own hits in the context; the rewrite still adds what the question left open.
            var (asked, askedTerms) = GlossaryExpansion.Expand(question, groups);
            found = Combine(found, await RetrieveAsync(asked, scope, mode, ct));
            terms = [.. terms, .. askedTerms.Where(g => !terms.Any(t => t.SequenceEqual(g)))];
        }

        var translated = await TranslateAsync(rewritten, found.Hits, ct);
        if (translated is not null)
        {
            var (translatedQuery, _) = GlossaryExpansion.Expand(translated, groups);
            found = Combine(found, await RetrieveAsync(translatedQuery, scope, mode, ct));
        }

        // Only with the reranker: its scores keep the list question from adding loosely related chunks.
        var listQuestion = reranker is null ? null : CountQuestion.AsListQuestion(rewritten);
        if (listQuestion is not null)
        {
            var (listQuery, _) = GlossaryExpansion.Expand(listQuestion, groups);
            found = Combine(found, await RetrieveAsync(listQuery, scope, mode, ct));
        }

        var hits = Diverse(found.Hits);
        hits = await ExpandSectionsAsync(hits, ct);
        var contextHits = ContextBudget.SelectHits(hits, _options.MaxContextChars * 2 / 3);
        var sources = contextHits
            .Select((h, i) => new SourceRef(
                i + 1, h.Payload.DocumentId, h.Payload.FileName, h.Payload.PageNumber, h.Score, Excerpt(h.Payload.Text)))
            .ToList();
        yield return new SourcesFound(sources);

        var usedChars = contextHits.Sum(h => h.Payload.Text.Length);
        var trimmedHistory = ContextBudget.SelectHistory(
            ContextBudget.WithoutOldAnswers(ContextBudget.WithoutUnanswered(history), _options.HistoryAnswers), _options.HistoryMessages, Math.Max(0, _options.MaxContextChars - usedChars));

        var messages = new List<PromptMessage> { PromptMessage.System(PromptBuilder.BuildSystemPrompt(contextHits, priorities, terms, await PublishedAsync(contextHits, ct))) };
        messages.AddRange(trimmedHistory);
        messages.Add(PromptMessage.User(question));

        var answer = new StringBuilder();
        await foreach (var token in chatModel.StreamAsync(messages, ct))
        {
            answer.Append(token);
            yield return new TokenReceived(token);
        }

        var answerText = answer.ToString();
        var used = SourceAttribution.UsedSources(answerText, contextHits.Select(h => h.Payload.Text).ToList());
        var attributed = sources.Select(s => s with { Cited = used.Contains(s.Number) }).ToList();

        var messageId = await SaveAnswerAsync(sessionId, answerText, attributed);
        yield return new AnswerCompleted(messageId, attributed);
    }

    /// <summary>
    /// Joins the best hits, and the best of several hits from one section, with the neighbouring chunks of their
    /// section (see <see cref="SectionExpansion"/>).
    /// Hits that a joined section now contains are dropped, so no text is sent twice.
    /// </summary>
    private async Task<IReadOnlyList<SearchHit>> ExpandSectionsAsync(IReadOnlyList<SearchHit> hits, CancellationToken ct)
    {
        if (_options.ExpandSections <= 0 || hits.Count == 0)
        {
            return hits;
        }

        var result = hits.ToList();
        var covered = new HashSet<(Guid, int)>();
        try
        {
            // Several hits from one section (a page split into chunks) are joined wherever they rank: the search
            // found them anyway, and apart the model reads them as unrelated lists.
            var shared = hits.GroupBy(SectionExpansion.SectionKey).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            for (var i = 0; i < result.Count; i++)
            {
                var hit = result[i];
                if ((i >= _options.ExpandSections && !shared.Remove(SectionExpansion.SectionKey(hit)))
                    || covered.Contains((hit.Payload.DocumentId, hit.Payload.ChunkIndex)))
                {
                    continue; // not among the best, alone in its section, or already part of a better hit's section
                }

                var neighbours = await vectorStore.GetChunksAsync(hit.Payload.DocumentId, SectionExpansion.NeighbourIndices(hit), ct);
                var (merged, indices) = SectionExpansion.Merge(hit, neighbours, _options.MaxSectionChars);
                result[i] = merged;
                foreach (var index in indices.Where(x => x != hit.Payload.ChunkIndex))
                {
                    covered.Add((hit.Payload.DocumentId, index));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Loading neighbouring chunks failed, using the hits as found");
            return hits;
        }

        return result.Where(h => !covered.Contains((h.Payload.DocumentId, h.Payload.ChunkIndex))).ToList();
    }

    /// <summary>
    /// Merges the hits of two wordings of one question (rewritten, as asked, translated).
    /// </summary>
    private static (IReadOnlyList<SearchHit> Hits, Rerank Reranked) Combine(
        (IReadOnlyList<SearchHit> Hits, Rerank Reranked) first, (IReadOnlyList<SearchHit> Hits, Rerank Reranked) second) =>
        (first.Reranked, second.Reranked) switch
        {
            // Reranker scores mean the same for every wording, so the better one decides; search scores do not.
            // A wording that is clearly worse adds only weak hits and is dropped.
            (Rerank.Done, Rerank.Done) => (Reranking.MergeOrKeepTheClearlyBetter(first.Hits, second.Hits), Rerank.Done),

            // The reranker found nothing related to one wording ("Ich dachte, es sind 10"): its search order
            // would only add unrelated chunks with scores of another scale.
            (Rerank.Done, Rerank.NothingRelated) => first,
            (Rerank.NothingRelated, Rerank.Done) => second,
            _ => (HybridRanker.MergeQueries(first.Hits, second.Hits), Rerank.Off),
        };

    /// <summary>
    /// The query in the language of the documents the search found, when the question is written in another
    /// language (see <see cref="QueryTranslator"/>); null when both agree, either is unknown, or translating fails.
    /// </summary>
    private async Task<string?> TranslateAsync(string query, IReadOnlyList<SearchHit> hits, CancellationToken ct)
    {
        if (!_options.TranslateQueries || hits.Count == 0)
        {
            return null;
        }

        var asked = TextLanguage.Detect(query);
        var documents = TextLanguage.Detect(string.Join('\n', hits.Take(5).Select(h => h.Payload.Text)));
        if (asked is null || documents is null || asked == documents)
        {
            return null;
        }

        try
        {
            var reply = new StringBuilder();
            await foreach (var token in chatModel.StreamAsync(QueryTranslator.BuildPrompt(query, documents), ct))
            {
                reply.Append(token);
            }

            var translated = QueryTranslator.ParseReply(reply.ToString(), query);
            logger.LogInformation("Query {Query} ({Asked}) also searched in {Documents} as {Translated}", query, asked, documents, translated);
            return translated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Translating the query failed, searching in its own language only");
            return null;
        }
    }

    /// <summary>Publication dates of the documents behind the hits; documents without a date are left out.</summary>
    private async Task<IReadOnlyDictionary<Guid, DateOnly>> PublishedAsync(IReadOnlyList<SearchHit> hits, CancellationToken ct)
    {
        var ids = hits.Select(h => h.Payload.DocumentId).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, DateOnly>();
        }

        await using var db = await dbFactory.CreateAsync(ct);
        var dates = await db.Documents.AsNoTracking()
            .Where(d => ids.Contains(d.Id) && d.PublishedOn != null)
            .Select(d => new { d.Id, d.PublishedOn })
            .ToListAsync(ct);
        return dates.ToDictionary(d => d.Id, d => d.PublishedOn!.Value);
    }

    /// <summary>
    /// The text the search runs with: a follow-up question rewritten into a standalone query, see
    /// <see cref="QueryRewriter"/>. Falls back to the question itself when rewriting is off or fails.
    /// </summary>
    private async Task<string> SearchQueryAsync(IReadOnlyList<PromptMessage> history, string question, CancellationToken ct)
    {
        if (!_options.RewriteFollowUps)
        {
            return question;
        }

        var previous = history.Where(m => m.Role == "user").Select(m => m.Content).ToList();
        var prompt = QueryRewriter.BuildPrompt(previous, question);
        if (prompt is null)
        {
            return question;
        }

        try
        {
            var reply = new StringBuilder();
            await foreach (var token in chatModel.StreamAsync(prompt, ct))
            {
                reply.Append(token);
            }

            var query = QueryRewriter.ParseReply(reply.ToString(), question);
            logger.LogInformation("Follow-up question {Question} searched as {Query}", question, query);
            return query;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Rewriting the follow-up question failed, searching with the question itself");
            return question;
        }
    }

    /// <param name="scope">Documents of the conversation's library; null searches all documents.</param>
    /// <param name="mode">Hybrid (default), semantic only or keyword only, chosen per conversation.</param>
    /// <returns>The hits, and what the reranker made of them (after <see cref="Rerank.Done"/> their scores are the reranker's).</returns>
    private async Task<(IReadOnlyList<SearchHit> Hits, Rerank Reranked)> RetrieveAsync(
        string question, IReadOnlyCollection<Guid>? scope, SearchMode mode, CancellationToken ct)
    {
        if (scope is { Count: 0 })
        {
            return ([], Rerank.Off); // library without documents: the prompt makes the model decline
        }

        if (mode == SearchMode.Keyword)
        {
            // No topic cut-off here: keyword scores have no common scale. The user chose exact terms.
            return (Diverse(NearDuplicates.Remove(await KeywordSearchAsync(question, scope, ct))), Rerank.Off);
        }

        IReadOnlyList<SearchHit> semantic;
        try
        {
            var vector = await embeddings.EmbedAsync(question, EmbeddingKind.Query, ct);

            // Repeated boilerplate from a series of booklets would take several of the few slots.
            semantic = NearDuplicates.Remove(await vectorStore.SearchAsync(vector, Candidates, _options.MinScore, scope, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Without retrieval the prompt tells the model it has no sources, so it declines
            // instead of hallucinating. The user still gets an answer instead of an error page.
            logger.LogError(ex, "Retrieval failed, answering without sources");
            return ([], Rerank.Off);
        }

        if (mode == SearchMode.Semantic || semantic.Count == 0)
        {
            var passed = RelevanceFilter.Apply(semantic, _options.MaxScoreGap);
            var (hits, reranked) = await RerankAsync(question, passed, [passed, semantic], ct);
            return (Diverse(hits), reranked);
        }

        var keyword = await KeywordSearchAsync(question, scope, ct);
        var fused = HybridRanker.Fuse(semantic, keyword, _options.MaxScoreGap, _options.KeywordRescue, Candidates);
        var (ranked, rerankedFused) = await RerankAsync(question, fused, [fused, semantic, NearDuplicates.Remove(keyword)], ct);
        return (Diverse(ranked), rerankedFused);
    }

    /// <summary>
    /// Re-orders the candidates with the cross-encoder, if one is configured (see <see cref="Reranking"/>).
    /// Falls back to <paramref name="found"/> if the reranker fails or rates every candidate as unrelated.
    /// </summary>
    /// <param name="candidates">Candidate lists in order of trust; the reranker scores the first <see cref="RagOptions.RerankCandidates"/>.</param>
    private async Task<(IReadOnlyList<SearchHit> Hits, Rerank Reranked)> RerankAsync(
        string query, IReadOnlyList<SearchHit> found, IReadOnlyList<SearchHit>[] candidates, CancellationToken ct)
    {
        if (reranker is null || _options.RerankCandidates <= 0)
        {
            return (found, Rerank.Off);
        }

        var pool = Reranking.Pool(_options.RerankCandidates, candidates);
        if (pool.Count == 0)
        {
            return (found, Rerank.Off);
        }

        try
        {
            var scores = await reranker.ScoreAsync(query, pool.Select(h => h.Payload.Text).ToList(), ct);
            var ranked = Reranking.Apply(pool, scores, _options.RerankMinScore);
            if (ranked.Count == 0)
            {
                logger.LogInformation("Reranker rated all {Count} candidates below {MinScore}, using the search order", pool.Count, _options.RerankMinScore);
                return (found, Rerank.NothingRelated);
            }

            logger.LogInformation(
                "Reranked {Count} candidates for {Query}: {Top}",
                pool.Count,
                query,
                string.Join(", ", ranked.Take(_options.TopK).Select(h => $"{h.Payload.FileName} p.{h.Payload.PageNumber} {h.Score:0.00}")));
            return (ranked, Rerank.Done);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Reranking failed, using the search order");
            return (found, Rerank.Off);
        }
    }

    /// <summary>What the reranker did with one query's hits.</summary>
    private enum Rerank
    {
        /// <summary>Not configured, failed or not applicable: the hits keep their search order and scores.</summary>
        Off,

        /// <summary>The hits are ordered by reranker score.</summary>
        Done,

        /// <summary>The reranker rated every candidate below the minimum; the hits are the search order.</summary>
        NothingRelated,
    }

    /// <summary>
    /// More candidates than slots: the relative cut-off, the fusion, the duplicate filter and the
    /// per-document limit pick the final ones, so each needs room to choose from.
    /// </summary>
    private int Candidates => _options.TopK * 3;

    private IReadOnlyList<SearchHit> Diverse(IReadOnlyList<SearchHit> hits) =>
        Diversity.LimitPerDocument(hits, _options.MaxHitsPerDocument, _options.TopK);

    /// <summary>The keyword half is optional: if it fails, the semantic hits alone are used.</summary>
    private async Task<IReadOnlyList<SearchHit>> KeywordSearchAsync(string question, IReadOnlyCollection<Guid>? scope, CancellationToken ct)
    {
        var query = KeywordEncoder.EncodeQuery(question);
        if (query.IsEmpty)
        {
            return [];
        }

        try
        {
            return await vectorStore.SearchKeywordsAsync(query, Candidates, scope, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Keyword search failed, using the vector search only");
            return [];
        }
    }

    private async Task<(IReadOnlyList<PromptMessage> History, IReadOnlyCollection<Guid>? Scope, SearchMode Mode, IReadOnlyDictionary<Guid, DocumentPriority> Priorities, string? Glossary)> SaveQuestionAndLoadHistoryAsync(
        Guid sessionId, string question, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var session = await db.ChatSessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct)
            ?? throw new InvalidOperationException($"Chat session {sessionId} does not exist.");

        var history = await db.ChatMessages
            .AsNoTracking()
            .Where(m => m.ChatSessionId == sessionId)
            .OrderByDescending(m => m.CreatedAtUtc)
            .Take(_options.HistoryMessages)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => new { m.Role, m.Content })
            .ToListAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        if (history.Count == 0)
        {
            session.Title = ChatSession.TitleFromQuestion(question);
        }

        session.UpdatedAtUtc = now;
        db.ChatMessages.Add(new ChatMessage
        {
            ChatSessionId = sessionId,
            Role = ChatRole.User,
            Content = question,
            CreatedAtUtc = now,
        });
        await db.SaveChangesAsync(ct);

        // Only documents whose priority differs from Normal are loaded; excluded ones leave the search scope.
        var libraryId = session.LibraryId;
        var marked = await db.Documents.AsNoTracking()
            .Where(d => (libraryId == null || d.LibraryId == libraryId) && d.Priority != DocumentPriority.Normal)
            .Select(d => new { d.Id, d.Priority })
            .ToListAsync(ct);
        var excluded = marked.Where(d => d.Priority == DocumentPriority.Excluded).Select(d => d.Id).ToHashSet();

        IReadOnlyCollection<Guid>? scope = null;
        if (libraryId is not null || excluded.Count > 0)
        {
            scope = await db.Documents.AsNoTracking()
                .Where(d => (libraryId == null || d.LibraryId == libraryId) && d.Priority != DocumentPriority.Excluded)
                .Select(d => d.Id)
                .ToListAsync(ct);
        }

        var priorities = marked.Where(d => d.Priority != DocumentPriority.Excluded).ToDictionary(d => d.Id, d => d.Priority);

        var prompt = history
            .Select(m => m.Role == ChatRole.User ? PromptMessage.User(m.Content) : PromptMessage.Assistant(m.Content))
            .ToList();
        var glossary = libraryId is null
            ? null
            : await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId).Select(l => l.Glossary).SingleOrDefaultAsync(ct);
        return (prompt, scope, session.SearchMode, priorities, glossary);
    }

    private async Task<Guid> SaveAnswerAsync(Guid sessionId, string answer, IReadOnlyList<SourceRef> sources)
    {
        // Saved even if the client disconnected after the last token.
        await using var db = await dbFactory.CreateAsync(CancellationToken.None);
        var message = new ChatMessage
        {
            ChatSessionId = sessionId,
            Role = ChatRole.Assistant,
            Content = answer,
            SourcesJson = JsonSerializer.Serialize(sources, JsonOptions),
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(CancellationToken.None);
        return message.Id;
    }

    private static string Excerpt(string text) => text.Length <= 240 ? text : text[..240].TrimEnd() + "…";
}
