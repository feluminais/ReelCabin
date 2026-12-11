using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV22Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v21 file looked like: no file tags, no file posters.</summary>
    internal static void DowngradeToV21(SqliteConnection connection)
    {
        SchemaV24Tests.DowngradeToV23(connection);
        connection.Execute(
            """
            ALTER TABLE files DROP COLUMN tags;
            ALTER TABLE titles DROP COLUMN file_poster;
            PRAGMA user_version = 21;
            """);
    }

    private void MakeV21File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV21(connection);
            connection.Execute("INSERT INTO titles(kind, name) VALUES ('movie', 'Heat')");
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void SchemaV22_Upgrade_AddsTagsAndFilePosters_Empty()
    {
        MakeV21File();

        using var connection = new LibraryDatabase(DbPath).Open();
        Assert.Equal(25, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Null(connection.ExecuteScalar<string?>("SELECT file_poster FROM titles WHERE name = 'Heat'"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM files WHERE tags IS NOT NULL"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v21.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV21File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
