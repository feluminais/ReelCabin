using Dapper;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV11Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    private string BackupPath => Path.Combine(_dir, "library.v10.bak");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>
    /// Turns an open current-schema database into what a v10 file looked like: a title in one collection at most, and
    /// no watchlist titles in collections.
    /// </summary>
    internal static void DowngradeToV10(SqliteConnection connection)
    {
        SchemaV17Tests.DowngradeToV16(connection);
        connection.Execute(
            """
            ALTER TABLE collections DROP COLUMN poster_path;
            DROP TABLE IF EXISTS title_ids;
            DROP TABLE IF EXISTS source_answers;
            DROP TABLE IF EXISTS title_order;
            DROP TABLE IF EXISTS collection_saved;
            ALTER TABLE collections DROP COLUMN position;
            DROP TABLE IF EXISTS collection_titles;
            CREATE TABLE collection_titles (
                title_id      INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
                collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE
            );
            CREATE INDEX ix_collection_titles_collection ON collection_titles(collection_id);
            ALTER TABLE file_episodes DROP COLUMN part; PRAGMA user_version = 10;
            """);
    }

    // Two titles in one collection, and a second collection that never got a title.
    private void MakeV10File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV10(connection);
            connection.Execute(
                """
                INSERT INTO titles(kind, name) VALUES ('movie', 'Heat'), ('movie', 'Ronin');
                INSERT INTO collections(name) VALUES ('Crime'), ('Later');
                INSERT INTO collection_titles(title_id, collection_id) VALUES (1, 1), (2, 1);
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV10Database_MigratesKeepingItsCollections_AndLeavesABackup()
    {
        MakeV10File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(["Crime", "Later"], connection.Query<string>("SELECT name FROM collections ORDER BY id"));
        Assert.Equal([(1L, 1L), (1L, 2L)],
            connection.Query<(long, long)>("SELECT collection_id, title_id FROM collection_titles ORDER BY title_id"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM collection_saved"));
        Assert.True(File.Exists(BackupPath));
    }

    [Fact]
    public void AMigratedFile_TakesATitleInASecondCollection_AndAWatchlistTitle()
    {
        MakeV10File();
        var db = new LibraryDatabase(DbPath);
        var store = new CollectionStore(db);

        store.Add(2, [1]);
        store.AddSaved(2, 77, TitleKind.Movie);

        Assert.Equal(2, store.Members().Count(m => m.TitleId == 1));
        Assert.Equal((2, 77, TitleKind.Movie), Assert.Single(store.Saved()) is var m ? (m.CollectionId, m.TmdbId, m.Kind) : default);
        using var connection = db.Open();
        connection.Execute("DELETE FROM collections WHERE id = 2");
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM collection_saved"));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV10File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
