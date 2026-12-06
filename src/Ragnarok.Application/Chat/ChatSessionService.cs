using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ragnarok.Application.Abstractions;
using Ragnarok.Domain;

namespace Ragnarok.Application.Chat;

public sealed record ChatSessionDto(
    Guid Id, string Title, DateTime UpdatedAtUtc, Guid? LibraryId = null, SearchMode SearchMode = SearchMode.Hybrid);

public sealed record ChatMessageDto(
    Guid Id, ChatRole Role, string Content, IReadOnlyList<SourceRef> Sources, DateTime CreatedAtUtc, AnswerRating? Rating = null);

/// <summary>Manages the list of conversations shown in the sidebar.</summary>
public sealed class ChatSessionService(IAppDbContextFactory dbFactory, TimeProvider clock)
{
    public async Task<IReadOnlyList<ChatSessionDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.ChatSessions
            .AsNoTracking()
            .OrderByDescending(s => s.UpdatedAtUtc)
            .Select(s => new ChatSessionDto(s.Id, s.Title, s.UpdatedAtUtc, s.LibraryId, s.SearchMode))
            .ToListAsync(ct);
    }

    public Task<Guid> CreateAsync(CancellationToken ct) => CreateAsync(libraryId: null, SearchMode.Hybrid, ct);

    public Task<Guid> CreateAsync(Guid? libraryId, CancellationToken ct) => CreateAsync(libraryId, SearchMode.Hybrid, ct);

    /// <param name="libraryId">Limits the conversation to one library; null searches all documents.</param>
    /// <param name="searchMode">How the conversation searches.</param>
    public async Task<Guid> CreateAsync(Guid? libraryId, SearchMode searchMode, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        if (libraryId is not null && !await db.Libraries.AnyAsync(l => l.Id == libraryId, ct))
        {
            libraryId = null;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var session = new ChatSession { CreatedAtUtc = now, UpdatedAtUtc = now, LibraryId = libraryId, SearchMode = searchMode };
        db.ChatSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return session.Id;
    }

    /// <summary>Changes which documents the conversation searches. Returns false if session or library is unknown.</summary>
    public async Task<bool> SetLibraryAsync(Guid sessionId, Guid? libraryId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var session = await db.ChatSessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null || (libraryId is not null && !await db.Libraries.AnyAsync(l => l.Id == libraryId, ct)))
        {
            return false;
        }

        session.LibraryId = libraryId;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> SetSearchModeAsync(Guid sessionId, SearchMode searchMode, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var session = await db.ChatSessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return false;
        }

        session.SearchMode = searchMode;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ChatSessionDto?> GetAsync(Guid sessionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.ChatSessions
            .AsNoTracking()
            .Where(s => s.Id == sessionId)
            .Select(s => new ChatSessionDto(s.Id, s.Title, s.UpdatedAtUtc, s.LibraryId, s.SearchMode))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<bool> ExistsAsync(Guid sessionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.ChatSessions.AnyAsync(s => s.Id == sessionId, ct);
    }

    public async Task<IReadOnlyList<ChatMessageDto>> GetMessagesAsync(Guid sessionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var rows = await db.ChatMessages
            .AsNoTracking()
            .Where(m => m.ChatSessionId == sessionId)
            .OrderBy(m => m.CreatedAtUtc)
            .ToListAsync(ct);

        return rows
            .Select(m => new ChatMessageDto(m.Id, m.Role, m.Content, ParseSources(m.SourcesJson), m.CreatedAtUtc, m.Rating))
            .ToList();
    }

    /// <summary>Rates an assistant answer; null removes the rating. Returns false for unknown or user messages.</summary>
    public async Task<bool> RateAsync(Guid messageId, AnswerRating? rating, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var message = await db.ChatMessages.SingleOrDefaultAsync(m => m.Id == messageId && m.Role == ChatRole.Assistant, ct);
        if (message is null)
        {
            return false;
        }

        message.Rating = rating;
        message.RatedAtUtc = rating is null ? null : clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task DeleteAsync(Guid sessionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var session = await db.ChatSessions.SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
        {
            return;
        }

        db.ChatSessions.Remove(session);
        await db.SaveChangesAsync(ct);
    }

    internal static IReadOnlyList<SourceRef> ParseSources(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<SourceRef>>(json, ChatService.JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
