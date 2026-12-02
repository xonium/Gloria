using Microsoft.EntityFrameworkCore;

namespace Gloria.Data;

/// <summary>The database can't be used as it is; the message is written for the user.</summary>
public sealed class DatabaseException(string message) : Exception(message);

public static class DatabaseInitializer
{
    /// <summary>
    /// Applies pending migrations. Run at startup: installed copies keep their old database
    /// across updates, so the schema has to be brought forward in place.
    /// </summary>
    /// <param name="databasePath">
    /// The database file. When given, it is copied to <c>&lt;name&gt;.bak</c> before migrations change it, so a
    /// migration that goes wrong doesn't cost the user their demos and corrections.
    /// </param>
    /// <exception cref="DatabaseException">A newer version of the app has migrated the database.</exception>
    public static void Migrate(IDbContextFactory<GloriaDbContext> factory, string? databasePath = null)
    {
        using var db = factory.CreateDbContext();
        var known = db.Database.GetMigrations().ToHashSet();
        var applied = db.Database.GetAppliedMigrations().ToList();
        if (applied.FirstOrDefault(m => !known.Contains(m)) is { } unknown)
        {
            throw new DatabaseException(
                $"Gloria's database was last used by a newer version of Gloria (it has the change \"{unknown}\", which this version doesn't know). "
                + "Update Gloria to open it.");
        }

        if (applied.Count > 0 && applied.Count < known.Count && databasePath is not null && File.Exists(databasePath))
            Backup(db, databasePath);

        db.Database.Migrate();
        // Write-ahead logging lets pages read while a demo is being saved. EF's SQLite provider turns it on when
        // it creates the file, and the mode is stored there; this covers a file that came about another way.
        if (db.Database.IsSqlite())
            db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public static string BackupPath(string databasePath) => databasePath + ".bak";

    private static void Backup(GloriaDbContext db, string databasePath)
    {
        // Bring anything still in the write-ahead log into the file, then let go of it before copying.
        db.Database.ExecuteSqlRaw("PRAGMA wal_checkpoint(TRUNCATE);");
        db.Database.CloseConnection();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Copy(databasePath, BackupPath(databasePath), overwrite: true);
    }
}
