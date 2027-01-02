using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV34Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 33 had.</summary>
    internal static void DowngradeToV33(SqliteConnection connection) => connection.Execute(
        """
        DROP TABLE folder_contents;
        ALTER TABLE files DROP COLUMN other;
        PRAGMA user_version = 33;
        """);

    [Fact]
    public void SchemaV34_Upgrade_LeavesWhatWasSetAsideWhereItWas()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV33(connection);
            connection.Execute(
                """
                INSERT INTO folders(id, path, added_at) VALUES (1, 'D:\Films', '2026-01-01T00:00:00.0000000Z');
                INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json, status, extra)
                VALUES (7, 1, 'Heat-trailer.mkv', 100, 200, '2026-01-01T00:00:00.0000000Z', '{}', 'not_media', 1);
                """);
        }

        SqliteConnection.ClearAllPools();

        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            Assert.Equal(34, connection.ExecuteScalar<int>("PRAGMA user_version"));
            Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM files WHERE status = 'not_media' AND extra = 1 AND other = 0"));
        }

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
