using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV13Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private void MakeV12File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            SchemaV17Tests.DowngradeToV16(connection);
            connection.Execute(
                """
                ALTER TABLE collections DROP COLUMN poster_path;
                DROP TABLE IF EXISTS title_ids;
                DROP TABLE IF EXISTS source_answers;
                DROP TABLE title_order;
                ALTER TABLE file_episodes DROP COLUMN part; PRAGMA user_version = 12;
                INSERT INTO titles(kind, name) VALUES ('movie', 'Heat'), ('movie', 'Ronin'), ('movie', 'Alien');
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV12Database_Migrates_WithNoTitlePlaced_AndLeavesABackup()
    {
        MakeV12File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM title_order"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v12.bak")));
    }

    [Fact]
    public void AReorder_PlacesTheTitlesNamed_AndADeletedTitleLosesItsPlace()
    {
        MakeV12File();
        var db = new LibraryDatabase(DbPath);
        var store = new TitleOrderStore(db);

        store.Reorder([3, 1]);
        store.Reorder([1, 3, 99]); // 99 is no title

        Assert.Equal(new Dictionary<int, int> { [1] = 1, [3] = 2 }, store.All());
        using (var connection = db.Open()) connection.Execute("DELETE FROM titles WHERE id = 1");
        Assert.Equal(new Dictionary<int, int> { [3] = 2 }, store.All());
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV12File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
