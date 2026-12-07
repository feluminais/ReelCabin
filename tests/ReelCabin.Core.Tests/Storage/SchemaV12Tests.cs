using Dapper;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV12Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    private string BackupPath => Path.Combine(_dir, "library.v11.bak");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v11 file looked like: collections without places.</summary>
    internal static void DowngradeToV11(SqliteConnection connection)
    {
        SchemaV17Tests.DowngradeToV16(connection);
        connection.Execute(
            """
            ALTER TABLE collections DROP COLUMN poster_path;
            DROP TABLE IF EXISTS title_ids;
            DROP TABLE IF EXISTS source_answers;
            DROP TABLE IF EXISTS title_order;
            ALTER TABLE collections DROP COLUMN position;
            ALTER TABLE collection_titles DROP COLUMN position;
            ALTER TABLE collection_saved DROP COLUMN position;
            ALTER TABLE file_episodes DROP COLUMN part; PRAGMA user_version = 11;
            """);
    }

    private void MakeV11File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV11(connection);
            connection.Execute(
                """
                INSERT INTO titles(kind, name) VALUES ('movie', 'Heat'), ('movie', 'Ronin'), ('movie', 'Alien');
                INSERT INTO collections(name) VALUES ('Crime'), ('Later');
                INSERT INTO collection_titles(collection_id, title_id) VALUES (1, 1), (1, 2);
                INSERT INTO collection_saved(collection_id, kind, tmdb_id) VALUES (1, 'movie', 77);
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV11Database_MigratesKeepingItsCollections_AndLeavesABackup()
    {
        MakeV11File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal([("Crime", 0L), ("Later", 0L)], connection.Query<(string, long)>("SELECT name, position FROM collections ORDER BY id"));
        Assert.Equal([(1L, 0L), (2L, 0L)], connection.Query<(long, long)>("SELECT title_id, position FROM collection_titles ORDER BY title_id"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT position FROM collection_saved"));
        Assert.True(File.Exists(BackupPath));
    }

    [Fact]
    public void InAMigratedFile_WhatIsAddedGoesLast_AndAReorderIsKept()
    {
        MakeV11File();
        var store = new CollectionStore(new LibraryDatabase(DbPath));

        store.Add(1, [3]);
        store.ReorderTitles(1, [2, 3, 1]);
        store.Reorder([2, 1]);

        Assert.Equal([2, 3, 1], store.Members().OrderBy(m => m.Position).Select(m => m.TitleId));
        Assert.Equal([2, 1], store.All().OrderBy(c => c.Position).Select(c => c.Id));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV11File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
