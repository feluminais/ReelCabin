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

    /// <summary>Takes the tables of a new library back to what version 25 had.</summary>
    internal static void DowngradeToV25(SqliteConnection connection)
    {
        SchemaV27Tests.DowngradeToV26(connection);
        connection.Execute(
        """
        DROP INDEX ix_collections_user;
        ALTER TABLE collections DROP COLUMN color;
        ALTER TABLE collections DROP COLUMN blur;
        ALTER TABLE collections DROP COLUMN user_id;
        ALTER TABLE collections DROP COLUMN revision;
        ALTER TABLE collections DROP COLUMN name_revision;
        PRAGMA user_version = 25;
        """);
    }

    [Fact]
    public void SchemaV26_Upgrade_GivesTheCollectionsToTheOwner_WithTheirTitles()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            connection.Execute(
                """
                INSERT INTO titles(id, kind, name) VALUES (7, 'movie', 'Heat');
                INSERT INTO collections(id, name, position, poster_path) VALUES (3, 'Crime', 2, '/customposter1.png');
                INSERT INTO collection_titles(collection_id, title_id, position) VALUES (3, 7, 1);
                """);
            DowngradeToV25(connection);
        }

        SqliteConnection.ClearAllPools();

        var upgraded = new LibraryDatabase(DbPath);
        using (var connection = upgraded.Open()) Assert.Equal(28, connection.ExecuteScalar<int>("PRAGMA user_version"));
        var collections = new CollectionStore(upgraded);
        Assert.Equal([new CollectionRow(3, "Crime", 2, "/customposter1.png", Revision: 1)], collections.All());
        Assert.Equal([new CollectionMember(3, 7, 1)], collections.Members());
        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
