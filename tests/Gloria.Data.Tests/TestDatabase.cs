using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Gloria.Data.Tests;

/// <summary>A migrated in-memory SQLite database. It lives as long as its connection stays open.</summary>
internal sealed class TestDatabase : IDbContextFactory<GloriaDbContext>, IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public TestDatabase(bool migrate = true)
    {
        _connection.Open();
        if (migrate)
            DatabaseInitializer.Migrate(this);
    }

    public GloriaDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<GloriaDbContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}
