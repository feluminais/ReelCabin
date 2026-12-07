using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private void MakeV14File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            SchemaV17Tests.DowngradeToV16(connection);
            connection.Execute(
                """
                ALTER TABLE collections DROP COLUMN poster_path;
                ALTER TABLE file_episodes DROP COLUMN part; PRAGMA user_version = 14;
                INSERT INTO collections(name, position) VALUES ('Crime', 1);
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV14Database_Migrates_KeepingItsCollections_WithNoPhoto_AndLeavesABackup()
    {
        MakeV14File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal([("Crime", (string?)null)], connection.Query<(string, string?)>("SELECT name, poster_path FROM collections"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v14.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV14File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
