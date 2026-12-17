namespace Ragnarok.Domain;

/// <summary>
/// A named group of documents ("Sammlung"), e.g. all rulebooks of one board game.
/// A conversation can be limited to one library so answers only draw on its documents.
/// </summary>
public sealed class Library
{
    public const int MaxNameLength = 80;

    public Guid Id { get; init; } = Guid.NewGuid();

    public required string Name { get; set; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Terms that mean the same in this library, see <see cref="Domain.Glossary"/>. Null: none.</summary>
    public string? Glossary { get; set; }

    /// <summary>Trims and collapses whitespace. Returns null if the name is empty or too long.</summary>
    public static string? NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var normalized = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length <= MaxNameLength ? normalized : null;
    }
}
