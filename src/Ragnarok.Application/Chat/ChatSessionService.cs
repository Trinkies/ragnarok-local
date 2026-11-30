using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ragnarok.Application.Abstractions;
using Ragnarok.Domain;

namespace Ragnarok.Application.Chat;

public sealed record ChatSessionDto(Guid Id, string Title, DateTime UpdatedAtUtc);

public sealed record ChatMessageDto(Guid Id, ChatRole Role, string Content, IReadOnlyList<SourceRef> Sources, DateTime CreatedAtUtc);

/// <summary>Manages the list of conversations shown in the sidebar.</summary>
public sealed class ChatSessionService(IAppDbContextFactory dbFactory, TimeProvider clock)
{
    public async Task<IReadOnlyList<ChatSessionDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.ChatSessions
            .AsNoTracking()
            .OrderByDescending(s => s.UpdatedAtUtc)
            .Select(s => new ChatSessionDto(s.Id, s.Title, s.UpdatedAtUtc))
            .ToListAsync(ct);
    }

    public async Task<Guid> CreateAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var session = new ChatSession { CreatedAtUtc = now, UpdatedAtUtc = now };
        db.ChatSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return session.Id;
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
            .Select(m => new ChatMessageDto(m.Id, m.Role, m.Content, ParseSources(m.SourcesJson), m.CreatedAtUtc))
            .ToList();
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

    private static IReadOnlyList<SourceRef> ParseSources(string? json)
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
