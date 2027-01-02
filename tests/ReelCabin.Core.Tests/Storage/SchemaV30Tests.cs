using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV30Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 29 had.</summary>
    internal static void DowngradeToV29(SqliteConnection connection)
    {
        SchemaV31Tests.DowngradeToV30(connection);
        connection.Execute(
            """
            DROP INDEX ix_watchlist_title;
            ALTER TABLE watchlist RENAME TO watchlist_v30;
            CREATE TABLE watchlist (
                title_id INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
                added_at TEXT    NOT NULL
            );
            INSERT INTO watchlist(title_id, added_at) SELECT title_id, added_at FROM watchlist_v30 WHERE user_id = 1;
            DROP TABLE watchlist_v30;
            PRAGMA user_version = 29;
            """);
    }

    [Fact]
    public void SchemaV30_Upgrade_GivesTheOwnerEverySavedTitle_AndNobodyElseAny()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV29(connection);
            connection.Execute(
                """
                INSERT INTO users(id, name, role, created_at) VALUES (2, 'Sam', 'viewer', '2026-01-01T00:00:00.0000000Z');
                INSERT INTO titles(id, tmdb_id, kind, name) VALUES (1, 10, 'movie', 'Heat'), (2, 20, 'show', 'Lost');
                INSERT INTO watchlist(title_id, added_at) VALUES
                    (1, '2026-04-01T00:00:00.0000000Z'), (2, '2026-04-02T00:00:00.0000000Z');
                """);
        }

        SqliteConnection.ClearAllPools();

        var upgraded = new LibraryDatabase(DbPath);
        using (var connection = upgraded.Open()) Assert.Equal(34, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(
            [
                new SavedTitle(20, TitleKind.Show, new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc)),
                new SavedTitle(10, TitleKind.Movie, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc)),
            ],
            new WatchlistStore(upgraded).All());
        Assert.Empty(new WatchlistStore(upgraded, userId: 2).All());
        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
