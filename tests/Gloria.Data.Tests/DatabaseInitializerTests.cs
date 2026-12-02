using Gloria.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Gloria.Data.Tests;

/// <summary>Startup on a database file: the backup before migrating, the journal mode, and a database from a newer app.</summary>
public sealed class DatabaseInitializerTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("gloria-db-");
    private readonly string _path;
    private readonly FileFactory _factory;

    public DatabaseInitializerTests()
    {
        _path = Path.Combine(_folder.FullName, "gloria.db");
        _factory = new FileFactory(_path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _folder.Delete(recursive: true);
    }

    [Fact]
    public void ANewDatabase_IsMigratedWithWriteAheadLoggingAndNoBackup()
    {
        DatabaseInitializer.Migrate(_factory, _path);

        using var db = _factory.CreateDbContext();
        Assert.Empty(db.Database.GetPendingMigrations());
        Assert.Equal("wal", db.Database.SqlQueryRaw<string>("PRAGMA journal_mode").AsEnumerable().Single());
        Assert.False(File.Exists(DatabaseInitializer.BackupPath(_path)));
    }

    [Fact]
    public async Task PendingMigrations_AreAppliedAfterCopyingTheDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = _factory.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            await db.GetService<IMigrator>().MigrateAsync(migrations[^2], ct);
            db.Settings.Add(new SettingRecord { Key = "kept", Value = "yes" });
            await db.SaveChangesAsync(ct);
        }

        DatabaseInitializer.Migrate(_factory, _path);

        await using (var db = _factory.CreateDbContext())
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));

        // The copy is the database as it was: one migration behind, with the user's data.
        var backup = new FileFactory(DatabaseInitializer.BackupPath(_path));
        await using (var db = backup.CreateDbContext())
        {
            Assert.Single(await db.Database.GetPendingMigrationsAsync(ct));
            Assert.Equal("yes", (await db.Settings.SingleAsync(s => s.Key == "kept", ct)).Value);
        }
    }

    [Fact]
    public void AnUpToDateDatabase_IsNotCopiedAgain()
    {
        DatabaseInitializer.Migrate(_factory, _path);
        DatabaseInitializer.Migrate(_factory, _path);

        Assert.False(File.Exists(DatabaseInitializer.BackupPath(_path)));
    }

    [Fact]
    public async Task ADatabaseFromANewerVersion_IsRefusedAndLeftAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        DatabaseInitializer.Migrate(_factory, _path);
        await using (var db = _factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29990101000000_FromTheFuture', '10.0.0')", ct);
        }

        var error = Assert.Throws<DatabaseException>(() => DatabaseInitializer.Migrate(_factory, _path));

        Assert.Contains("newer version", error.Message);
        Assert.False(File.Exists(DatabaseInitializer.BackupPath(_path)));
    }

    private sealed class FileFactory(string path) : IDbContextFactory<GloriaDbContext>
    {
        public GloriaDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<GloriaDbContext>().UseSqlite(DatabaseLocation.ConnectionString(path)).Options);
    }
}
