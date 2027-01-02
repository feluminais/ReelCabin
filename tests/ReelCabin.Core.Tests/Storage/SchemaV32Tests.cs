using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV32Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 31 had.</summary>
    internal static void DowngradeToV31(SqliteConnection connection)
    {
        SchemaV33Tests.DowngradeToV32(connection);
        connection.Execute(
            """
            DROP TABLE continue_dismissed;
            ALTER TABLE files DROP COLUMN extra;
            PRAGMA user_version = 31;
            """);
    }

    [Fact]
    public void SchemaV32_Upgrade_KeepsTheFiles_AndTakesNothingOffContinueWatching()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV31(connection);
            connection.Execute(
                """
                INSERT INTO folders(id, path, added_at) VALUES (1, 'D:\Films', '2026-01-01T00:00:00.0000000Z');
                INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json, status)
                VALUES (7, 1, 'Heat.mkv', 100, 200, '2026-01-01T00:00:00.0000000Z', '{}', 'not_media');
                INSERT INTO progress(user_id, file_id, position_s) VALUES (1, 7, 60);
                """);
        }

        SqliteConnection.ClearAllPools();

        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            Assert.Equal(34, connection.ExecuteScalar<int>("PRAGMA user_version"));
            Assert.Equal(60, connection.ExecuteScalar<double>("SELECT position_s FROM progress WHERE file_id = 7"));
            // A file marked by hand before the upgrade is not taken for one a scan set aside.
            Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM files WHERE status = 'not_media' AND extra IS NULL"));
            Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM continue_dismissed"));
        }

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
