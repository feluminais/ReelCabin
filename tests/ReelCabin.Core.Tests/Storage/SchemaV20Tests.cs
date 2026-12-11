using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV20Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v19 file looked like: no updated_at on progress.</summary>
    internal static void DowngradeToV19(SqliteConnection connection)
    {
        SchemaV21Tests.DowngradeToV20(connection);
        connection.Execute(
            """
            ALTER TABLE progress DROP COLUMN updated_at;
            PRAGMA user_version = 19;
            """);
    }

    private void MakeV19File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV19(connection);
            connection.Execute(
                """
                INSERT INTO folders(path, added_at) VALUES ('D:\Movies', '2026-01-01T00:00:00.000Z');
                INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, parsed_json) VALUES (1, 'heat.mkv', 100, 1, '2026-01-01T00:00:00.000Z', '{}');
                INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played)
                VALUES (1, 1, 600, 3000, 0, '2026-01-02T12:00:00.000Z');
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void SchemaV20_Upgrade_AddsUpdatedAt_FromLastPlayed()
    {
        MakeV19File();

        using var connection = new LibraryDatabase(DbPath).Open();
        Assert.Equal(23, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal("2026-01-02T12:00:00.000Z", connection.ExecuteScalar<string>("SELECT updated_at FROM progress WHERE user_id = 1 AND file_id = 1"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v19.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV19File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
