using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ragnarok.Application.Abstractions;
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
    ILogger<ChatService> logger)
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

        var (history, scope) = await SaveQuestionAndLoadHistoryAsync(sessionId, question, ct);

        var hits = await RetrieveAsync(question, scope, ct);
        var contextHits = ContextBudget.SelectHits(hits, _options.MaxContextChars * 2 / 3);
        var sources = contextHits
            .Select((h, i) => new SourceRef(
                i + 1, h.Payload.DocumentId, h.Payload.FileName, h.Payload.PageNumber, h.Score, Excerpt(h.Payload.Text)))
            .ToList();
        yield return new SourcesFound(sources);

        var usedChars = contextHits.Sum(h => h.Payload.Text.Length);
        var trimmedHistory = ContextBudget.SelectHistory(
            history, _options.HistoryMessages, Math.Max(0, _options.MaxContextChars - usedChars));

        var messages = new List<PromptMessage> { PromptMessage.System(PromptBuilder.BuildSystemPrompt(contextHits)) };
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

    /// <param name="scope">Documents of the conversation's library; null searches all documents.</param>
    private async Task<IReadOnlyList<SearchHit>> RetrieveAsync(string question, IReadOnlyCollection<Guid>? scope, CancellationToken ct)
    {
        if (scope is { Count: 0 })
        {
            return []; // library without documents: the prompt makes the model decline
        }

        try
        {
            var vector = await embeddings.EmbedAsync(question, EmbeddingKind.Query, ct);
            var hits = await vectorStore.SearchAsync(vector, _options.TopK, _options.MinScore, scope, ct);
            return RelevanceFilter.Apply(hits, _options.MaxScoreGap);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without retrieval the prompt tells the model it has no sources, so it declines
            // instead of hallucinating. The user still gets an answer instead of an error page.
            logger.LogError(ex, "Retrieval failed, answering without sources");
            return [];
        }
    }

    private async Task<(IReadOnlyList<PromptMessage> History, IReadOnlyCollection<Guid>? Scope)> SaveQuestionAndLoadHistoryAsync(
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

        IReadOnlyCollection<Guid>? scope = null;
        if (session.LibraryId is { } libraryId)
        {
            scope = await db.Documents.AsNoTracking().Where(d => d.LibraryId == libraryId).Select(d => d.Id).ToListAsync(ct);
        }

        var prompt = history
            .Select(m => m.Role == ChatRole.User ? PromptMessage.User(m.Content) : PromptMessage.Assistant(m.Content))
            .ToList();
        return (prompt, scope);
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
