using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV26Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v25 file looked like: no look of a collection's own.</summary>
    internal static void DowngradeToV25(SqliteConnection connection) => connection.Execute(
        """
        ALTER TABLE collections DROP COLUMN color;
        ALTER TABLE collections DROP COLUMN blur;
        PRAGMA user_version = 25;
        """);

    [Fact]
    public void SchemaV26_Upgrade_KeepsTheCollections_WithTheAppsLook()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV25(connection);
            connection.Execute("INSERT INTO collections(name, position, poster_path) VALUES ('Crime', 3, '/customposter1.png')");
        }

        SqliteConnection.ClearAllPools();

        var row = new CollectionStore(new LibraryDatabase(DbPath)).All().Single();
        Assert.Equal(("Crime", 3, "/customposter1.png"), (row.Name, row.Position, row.PosterPath));
        Assert.Equal(new CollectionLook(), row.Look);
        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
