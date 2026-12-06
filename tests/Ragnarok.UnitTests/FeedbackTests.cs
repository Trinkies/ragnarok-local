using System.Text.Json;
using Ragnarok.Application.Chat;
using Ragnarok.Application.Feedback;
using Ragnarok.Domain;

namespace Ragnarok.UnitTests;

public sealed class FeedbackTests : IDisposable
{
    private readonly InMemoryDb _db = new();

    [Fact]
    public async Task Rate_AssistantAnswer_IsListedWithItsQuestion_UserMessageCannotBeRated()
    {
        var (question, answer, sessionId) = await AddExchangeAsync("Wie oft entkalken?", "Nach 200 Bezügen [1].", "handbuch.pdf");
        var sessions = new ChatSessionService(_db, TimeProvider.System);

        Assert.True(await sessions.RateAsync(answer, AnswerRating.Helpful, CancellationToken.None));
        Assert.False(await sessions.RateAsync(question, AnswerRating.Helpful, CancellationToken.None));
        Assert.False(await sessions.RateAsync(Guid.NewGuid(), AnswerRating.Helpful, CancellationToken.None));

        var entry = Assert.Single(await new FeedbackService(_db).ListAsync(CancellationToken.None));
        Assert.Equal("Wie oft entkalken?", entry.Question);
        Assert.Equal(AnswerRating.Helpful, entry.Rating);
        Assert.Equal(sessionId, entry.ConversationId);
        Assert.Equal("handbuch.pdf", Assert.Single(entry.CitedSources).FileName);
        Assert.Equal(AnswerRating.Helpful, (await sessions.GetMessagesAsync(sessionId, CancellationToken.None))[1].Rating);
    }

    [Fact]
    public async Task Rate_Null_RemovesRating()
    {
        var (_, answer, _) = await AddExchangeAsync("Frage", "Antwort", "a.pdf");
        var sessions = new ChatSessionService(_db, TimeProvider.System);

        await sessions.RateAsync(answer, AnswerRating.NotHelpful, CancellationToken.None);
        await sessions.RateAsync(answer, null, CancellationToken.None);

        Assert.Empty(await new FeedbackService(_db).ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task List_PicksTheQuestionRightBeforeEachAnswer()
    {
        var (_, first, sessionId) = await AddExchangeAsync("Erste Frage", "Erste Antwort", "a.pdf");
        var second = await AddMessagesAsync(sessionId, "Zweite Frage", "Zweite Antwort", "b.pdf", minutesLater: 5);
        var sessions = new ChatSessionService(_db, TimeProvider.System);
        await sessions.RateAsync(first, AnswerRating.Helpful, CancellationToken.None);
        await sessions.RateAsync(second, AnswerRating.NotHelpful, CancellationToken.None);

        var entries = await new FeedbackService(_db).ListAsync(CancellationToken.None);

        Assert.Equal("Erste Frage", entries.Single(e => e.MessageId == first).Question);
        Assert.Equal("Zweite Frage", entries.Single(e => e.MessageId == second).Question);
    }

    [Fact]
    public void ToEvalCases_HelpfulKeepsCitedSource_NotHelpfulLeavesItOpen()
    {
        var source = new SourceRef(1, Guid.NewGuid(), "handbuch.pdf", 4, 0.7f, "…", Cited: true);
        var entries = new[]
        {
            new FeedbackEntry(Guid.NewGuid(), Guid.NewGuid(), "Wie oft entkalken?", "200 Bezüge", AnswerRating.Helpful, DateTime.UtcNow, [source], null),
            new FeedbackEntry(Guid.NewGuid(), Guid.NewGuid(), "Wann gewartet?", "14.03.", AnswerRating.NotHelpful, DateTime.UtcNow, [source], null),
        };

        var drafts = FeedbackService.ToEvalCases(entries);

        Assert.Equal("handbuch.pdf", drafts[0].ExpectedSource);
        Assert.Null(drafts[1].ExpectedSource);
        Assert.Contains("14.03.", drafts[1].Note, StringComparison.Ordinal);

        // Same field names as tests/e2e/eval-set.json.
        var json = JsonSerializer.Serialize(drafts[0], new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"question\":", json, StringComparison.Ordinal);
        Assert.Contains("\"expectedSource\":", json, StringComparison.Ordinal);
        Assert.Contains("\"answerContainsAny\":", json, StringComparison.Ordinal);
        Assert.Contains("\"forbiddenSources\":", json, StringComparison.Ordinal);
    }

    private async Task<(Guid Question, Guid Answer, Guid SessionId)> AddExchangeAsync(string question, string answer, string file)
    {
        var session = new ChatSession { Title = question };
        await using (var db = _db.Create())
        {
            db.ChatSessions.Add(session);
            await db.SaveChangesAsync();
        }

        var answerId = await AddMessagesAsync(session.Id, question, answer, file, minutesLater: 0);
        await using var read = _db.Create();
        var questionId = read.ChatMessages.Single(m => m.ChatSessionId == session.Id && m.Content == question).Id;
        return (questionId, answerId, session.Id);
    }

    private async Task<Guid> AddMessagesAsync(Guid sessionId, string question, string answer, string file, int minutesLater)
    {
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc).AddMinutes(minutesLater);
        var sources = JsonSerializer.Serialize(
            new[] { new SourceRef(1, Guid.NewGuid(), file, 1, 0.8f, "Text", Cited: true) }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var answerMessage = new ChatMessage
        {
            ChatSessionId = sessionId,
            Role = ChatRole.Assistant,
            Content = answer,
            SourcesJson = sources,
            CreatedAtUtc = at.AddSeconds(5),
        };
        await using var db = _db.Create();
        db.ChatMessages.Add(new ChatMessage { ChatSessionId = sessionId, Role = ChatRole.User, Content = question, CreatedAtUtc = at });
        db.ChatMessages.Add(answerMessage);
        await db.SaveChangesAsync();
        return answerMessage.Id;
    }

    public void Dispose() => _db.Dispose();
}
