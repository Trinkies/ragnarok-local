using Microsoft.EntityFrameworkCore;

namespace Ragnarok.Infrastructure.Persistence;

/// <summary>
/// Brings databases created by earlier versions up to date. <c>EnsureCreated</c> only creates a schema
/// for a new database and never changes an existing one, so additions are applied here, idempotently.
/// Every step checks first, so it is safe on new and on already upgraded databases.
/// </summary>
public static class SchemaUpgrader
{
    public static async Task UpgradeAsync(AppDbContext db, CancellationToken ct)
    {
        // PostgreSQL support started with schema version 4, so it only needs the later steps.
        if (db.Database.IsNpgsql())
        {
            // Version 5: priority per document.
            await ExecuteAsync(
                db,
                """ALTER TABLE "Documents" ADD COLUMN IF NOT EXISTS "Priority" character varying(16) NOT NULL DEFAULT 'Normal';""",
                ct);

            // Version 6: glossary per library.
            await ExecuteAsync(
                db,
                """ALTER TABLE "Libraries" ADD COLUMN IF NOT EXISTS "Glossary" character varying(4000) NULL;""",
                ct);

            // Version 7: publication date per document.
            await ExecuteAsync(db, """ALTER TABLE "Documents" ADD COLUMN IF NOT EXISTS "PublishedOn" date NULL;""", ct);
            return;
        }

        if (!db.Database.IsSqlite())
        {
            return;
        }

        // Version 2: libraries ("Sammlungen").
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "Libraries" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Libraries" PRIMARY KEY,
                "Name" TEXT NOT NULL,
                "CreatedAtUtc" TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Libraries_Name" ON "Libraries" ("Name");
            """,
            ct);

        await AddLibraryColumnAsync(db, "Documents", ct);
        await AddLibraryColumnAsync(db, "ChatSessions", ct);

        // Version 3: search mode per conversation.
        await AddColumnAsync(db, "ChatSessions", "SearchMode", "TEXT NOT NULL DEFAULT 'Hybrid'", ct);

        // Version 4: feedback on answers.
        await AddColumnAsync(db, "ChatMessages", "Rating", "TEXT NULL", ct);
        await AddColumnAsync(db, "ChatMessages", "RatedAtUtc", "TEXT NULL", ct);

        // Version 5: priority per document.
        await AddColumnAsync(db, "Documents", "Priority", "TEXT NOT NULL DEFAULT 'Normal'", ct);

        // Version 6: glossary per library.
        await AddColumnAsync(db, "Libraries", "Glossary", "TEXT NULL", ct);

        // Version 7: publication date per document.
        await AddColumnAsync(db, "Documents", "PublishedOn", "TEXT NULL", ct);
    }

    private static async Task AddLibraryColumnAsync(AppDbContext db, string table, CancellationToken ct)
    {
        if (await AddColumnAsync(db, table, "LibraryId", """TEXT NULL REFERENCES "Libraries" ("Id") ON DELETE SET NULL""", ct))
        {
            await ExecuteAsync(db, $"""CREATE INDEX IF NOT EXISTS "IX_{table}_LibraryId" ON "{table}" ("LibraryId");""", ct);
        }
    }

    /// <summary>Adds the column if it is missing. Returns true if it was added.</summary>
    private static async Task<bool> AddColumnAsync(AppDbContext db, string table, string column, string definition, CancellationToken ct)
    {
        var exists = await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS \"Value\" FROM pragma_table_info({table}) WHERE name = {column}")
            .SingleAsync(ct);
        if (exists > 0)
        {
            return false;
        }

        await ExecuteAsync(db, $"""ALTER TABLE "{table}" ADD COLUMN "{column}" {definition};""", ct);
        return true;
    }

    // Identifiers cannot be SQL parameters; they come from the fixed calls above, never from input.
    private static Task ExecuteAsync(AppDbContext db, string sql, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(sql, ct);
}
