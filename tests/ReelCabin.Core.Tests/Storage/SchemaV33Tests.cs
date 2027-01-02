using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV33Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 32 had.</summary>
    internal static void DowngradeToV32(SqliteConnection connection)
    {
        SchemaV34Tests.DowngradeToV33(connection);
        connection.Execute(
            """
            DROP TABLE collection_matches;
            ALTER TABLE collections DROP COLUMN filter;
            PRAGMA user_version = 32;
            """);
    }

    [Fact]
    public void SchemaV33_Upgrade_KeepsTheCollections_WithAutoAddOff()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV32(connection);
            connection.Execute(
                """
                INSERT INTO titles(id, kind, name) VALUES (5, 'movie', 'Heat');
                INSERT INTO collections(id, user_id, name, position, revision) VALUES (3, 1, 'Heists', 1, 4);
                INSERT INTO collection_titles(collection_id, title_id, position) VALUES (3, 5, 2);
                """);
        }

        SqliteConnection.ClearAllPools();

        var store = new CollectionStore(new LibraryDatabase(DbPath));
        var collection = Assert.Single(store.All());
        Assert.Equal(("Heists", 4), (collection.Name, collection.Revision));
        Assert.Null(collection.Filter);
        Assert.Equal((5, 2), (Assert.Single(store.Members()).TitleId, Assert.Single(store.Members()).Position));
        Assert.Empty(store.Matches());
        using (var connection = new LibraryDatabase(DbPath).Open()) Assert.Equal(34, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
