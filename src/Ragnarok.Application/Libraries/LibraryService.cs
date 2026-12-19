using Microsoft.EntityFrameworkCore;
using Ragnarok.Application.Abstractions;
using Ragnarok.Domain;

namespace Ragnarok.Application.Libraries;

/// <param name="Glossary">Terms that mean the same, one group per line ("Emberwatch = Glutwacht"); null: none.</param>
public sealed record LibraryDto(Guid Id, string Name, int DocumentCount, string? Glossary = null);

public enum LibraryOutcome
{
    Created,
    Deleted,
    InvalidName,
    Duplicate,
    NotFound,
    NotEmpty,
    Updated,
    TooLong,
}

public sealed record LibraryResult(LibraryOutcome Outcome, Guid? LibraryId, string Message);

/// <summary>Creates and deletes libraries ("Sammlungen"). Documents are assigned in <see cref="Ingestion.DocumentService"/>.</summary>
public sealed class LibraryService(IAppDbContextFactory dbFactory, TimeProvider clock)
{
    public async Task<IReadOnlyList<LibraryDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var libraries = await db.Libraries.AsNoTracking().ToListAsync(ct);
        var counts = await db.Documents
            .AsNoTracking()
            .Where(d => d.LibraryId != null)
            .GroupBy(d => d.LibraryId!.Value)
            .Select(g => new { LibraryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.LibraryId, x => x.Count, ct);

        // Sorted in memory: SQLite's default collation would put "Ärger" after "Zug".
        return libraries
            .Select(l => new LibraryDto(l.Id, l.Name, counts.GetValueOrDefault(l.Id), l.Glossary))
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<LibraryResult> CreateAsync(string? name, CancellationToken ct)
    {
        var normalized = Library.NormalizeName(name);
        if (normalized is null)
        {
            return new LibraryResult(
                LibraryOutcome.InvalidName, null, $"Bitte einen Namen mit höchstens {Library.MaxNameLength} Zeichen angeben.");
        }

        await using var db = await dbFactory.CreateAsync(ct);
        var names = await db.Libraries.AsNoTracking().Select(l => l.Name).ToListAsync(ct);
        if (names.Any(n => string.Equals(n, normalized, StringComparison.CurrentCultureIgnoreCase)))
        {
            return new LibraryResult(LibraryOutcome.Duplicate, null, $"Die Sammlung „{normalized}“ gibt es bereits.");
        }

        var library = new Library { Name = normalized, CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
        db.Libraries.Add(library);
        await db.SaveChangesAsync(ct);
        return new LibraryResult(LibraryOutcome.Created, library.Id, $"Sammlung „{normalized}“ angelegt.");
    }

    /// <summary>
    /// Only empty libraries can be deleted, so nobody loses the grouping of many documents with one click.
    /// Conversations limited to the library search all documents afterwards.
    /// </summary>
    public async Task<LibraryResult> DeleteAsync(Guid libraryId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        var library = await db.Libraries.SingleOrDefaultAsync(l => l.Id == libraryId, ct);
        if (library is null)
        {
            return new LibraryResult(LibraryOutcome.NotFound, null, "Diese Sammlung gibt es nicht.");
        }

        if (await db.Documents.AnyAsync(d => d.LibraryId == libraryId, ct))
        {
            return new LibraryResult(
                LibraryOutcome.NotEmpty, libraryId, $"„{library.Name}“ enthält noch Dokumente. Bitte zuerst verschieben oder löschen.");
        }

        var sessions = await db.ChatSessions.Where(s => s.LibraryId == libraryId).ToListAsync(ct);
        sessions.ForEach(s => s.LibraryId = null);
        db.Libraries.Remove(library);
        await db.SaveChangesAsync(ct);
        return new LibraryResult(LibraryOutcome.Deleted, libraryId, $"Sammlung „{library.Name}“ gelöscht.");
    }

    /// <summary>
    /// Replaces the glossary of a library. The search adds the other terms of a group to a question that
    /// names one of them, so "Emberwatch" also finds "Glutwacht". Empty text removes the glossary.
    /// </summary>
    public async Task<LibraryResult> SetGlossaryAsync(Guid libraryId, string? glossary, CancellationToken ct)
    {
        var normalized = Glossary.Normalize(glossary);
        if (normalized?.Length > Glossary.MaxLength)
        {
            return new LibraryResult(LibraryOutcome.TooLong, libraryId, $"Die Begriffe dürfen höchstens {Glossary.MaxLength} Zeichen lang sein.");
        }

        await using var db = await dbFactory.CreateAsync(ct);
        var library = await db.Libraries.SingleOrDefaultAsync(l => l.Id == libraryId, ct);
        if (library is null)
        {
            return new LibraryResult(LibraryOutcome.NotFound, null, "Diese Sammlung gibt es nicht.");
        }

        library.Glossary = normalized;
        await db.SaveChangesAsync(ct);
        return new LibraryResult(LibraryOutcome.Updated, libraryId, $"Begriffe für „{library.Name}“ gespeichert.");
    }

    public async Task<bool> ExistsAsync(Guid libraryId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateAsync(ct);
        return await db.Libraries.AnyAsync(l => l.Id == libraryId, ct);
    }
}
