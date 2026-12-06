namespace Ragnarok.Infrastructure.Persistence;

public enum DatabaseProvider
{
    /// <summary>File in the data directory; nothing to install. Default.</summary>
    Sqlite,

    /// <summary>Server database for shared or larger installations (connection string "Postgres").</summary>
    PostgreSql,
}

/// <summary>Which database stores documents, libraries and conversations. Vectors always live in Qdrant.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public DatabaseProvider Provider { get; set; } = DatabaseProvider.Sqlite;
}
