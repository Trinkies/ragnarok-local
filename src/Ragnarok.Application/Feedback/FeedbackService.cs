using Microsoft.EntityFrameworkCore;
using Ragnarok.Application.Abstractions;
using Ragnarok.Application.Chat;
using Ragnarok.Domain;

namespace Ragnarok.Application.Feedback;

/// <summary>A rated answer together with the question that led to it.</summary>
public sealed record FeedbackEntry(
    Guid MessageId,
    Guid ConversationId,
    string Question,
    string Answer,
    AnswerRating Rating,
    DateTime RatedAtUtc,
    IReadOnlyList<SourceRef> CitedSources,
    string? LibraryName);

/// <summary>
/// Draft of an entry for <c>tests/e2e/eval-set.json</c>. Same field names, so drafts can be pasted into the
/// question set after review; <see cref="Note"/> says what still has to be checked or filled in.
/// </summary>
public sealed record EvalCaseDraft(
    string Question,
    string? ExpectedSource,
    IReadOnlyList<string> AnswerContainsAny,
    IReadOnlyList<string> ForbiddenSources,
    string Note);

/// <summary>
/// Turns ratings from real use into test cases: the way a pilot with a department feeds the evaluation.
/// Helpful answers become regression cases (the cited source must stay), unhelpful ones become cases to fix.
/// </summary>
public sealed class FeedbackService(IAppDbContextFactory dbFactory)
{
    public async Task<IReadOnlyList<FeedbackEntry>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var rated = await db.ChatMessages
            .AsNoTracking()
            .Where(m => m.Role == ChatRole.Assistant && m.Rating != null)
            .ToListAsync(ct);
        if (rated.Count == 0)
        {
            return [];
        }

        var sessionIds = rated.Select(m => m.ChatSessionId).Distinct().ToList();
        var questions = await db.ChatMessages
            .AsNoTracking()
            .Where(m => m.Role == ChatRole.User && sessionIds.Contains(m.ChatSessionId))
            .ToListAsync(ct);
        var libraries = await db.ChatSessions
            .AsNoTracking()
            .Where(s => sessionIds.Contains(s.Id) && s.LibraryId != null)
            .Join(db.Libraries, s => s.LibraryId, l => (Guid?)l.Id, (s, l) => new { SessionId = s.Id, l.Name })
            .ToDictionaryAsync(x => x.SessionId, x => x.Name, ct);

        return rated
            .Select(answer => new FeedbackEntry(
                answer.Id,
                answer.ChatSessionId,
                // The question is the last user message before the answer in the same conversation.
                questions
                    .Where(q => q.ChatSessionId == answer.ChatSessionId && q.CreatedAtUtc <= answer.CreatedAtUtc)
                    .OrderByDescending(q => q.CreatedAtUtc)
                    .FirstOrDefault()?.Content ?? string.Empty,
                answer.Content,
                answer.Rating!.Value,
                answer.RatedAtUtc ?? answer.CreatedAtUtc,
                ChatSessionService.ParseSources(answer.SourcesJson).Where(s => s.Cited).ToList(),
                libraries.GetValueOrDefault(answer.ChatSessionId)))
            .OrderByDescending(e => e.RatedAtUtc)
            .ToList();
    }

    public static IReadOnlyList<EvalCaseDraft> ToEvalCases(IEnumerable<FeedbackEntry> entries) =>
        entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Question))
            .Select(e => e.Rating == AnswerRating.Helpful
                ? new EvalCaseDraft(
                    e.Question,
                    e.CitedSources.FirstOrDefault()?.FileName,
                    [],
                    [],
                    "Als hilfreich bewertet: Schlüsselbegriffe der richtigen Antwort in answerContainsAny eintragen. "
                    + $"Antwort war: {e.Answer}")
                : new EvalCaseDraft(
                    e.Question,
                    null,
                    [],
                    [],
                    "Als nicht hilfreich bewertet: richtige Quelle und Antwortbegriffe eintragen, dann Fehler beheben. "
                    + $"Antwort war: {e.Answer}"))
            .ToList();
}
