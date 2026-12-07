using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV19Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v18 file looked like: Continue watching removals.</summary>
    internal static void DowngradeToV18(SqliteConnection connection)
    {
        SchemaV20Tests.DowngradeToV19(connection);
        connection.Execute(
            """
            DROP TABLE recent_dismissed;
            CREATE TABLE continue_dismissed (
                user_id   INTEGER NOT NULL REFERENCES users(id)  ON DELETE CASCADE,
                title_id  INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
                played_at TEXT    NOT NULL,
                PRIMARY KEY (user_id, title_id)
            );
            CREATE INDEX ix_continue_dismissed_title ON continue_dismissed(title_id);
            PRAGMA user_version = 18;
            """);
    }

    private void MakeV18File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV18(connection);
            connection.Execute(
                """
                INSERT INTO titles(kind, name) VALUES ('movie', 'Heat');
                INSERT INTO continue_dismissed(user_id, title_id, played_at) VALUES (1, 1, '2026-01-01T00:00:00.000Z');
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void SchemaV19_Upgrade_DropsContinueRemovals_AndAddsRecentRemovals()
    {
        MakeV18File();

        using var connection = new LibraryDatabase(DbPath).Open();
        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'continue_dismissed'"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM recent_dismissed"));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM titles"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v18.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV18File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
