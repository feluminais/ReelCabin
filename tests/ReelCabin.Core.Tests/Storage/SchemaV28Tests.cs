using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV28Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 27 had.</summary>
    internal static void DowngradeToV27(SqliteConnection connection)
    {
        SchemaV29Tests.DowngradeToV28(connection);
        connection.Execute(
            """
            ALTER TABLE watchlist RENAME TO watchlist_v28;
            CREATE TABLE watchlist (
                kind     TEXT    NOT NULL,
                tmdb_id  INTEGER NOT NULL,
                added_at TEXT    NOT NULL,
                PRIMARY KEY (kind, tmdb_id)
            );
            INSERT INTO watchlist(kind, tmdb_id, added_at)
            SELECT t.kind, t.tmdb_id, w.added_at FROM watchlist_v28 w JOIN titles t ON t.id = w.title_id;
            DROP TABLE watchlist_v28;
            CREATE TABLE collection_saved (
                collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
                kind          TEXT    NOT NULL,
                tmdb_id       INTEGER NOT NULL,
                position      INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (collection_id, kind, tmdb_id)
            );
            ALTER TABLE titles DROP COLUMN archived_at;
            PRAGMA user_version = 27;
            """);
    }

    [Fact]
    public void AV27Database_Migrates_TheWatchlistAndCollectionsOntoTitles()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV27(connection);
            connection.Execute(
                """
                INSERT INTO folders(id, path, added_at) VALUES (1, 'D:\Films', '2026-01-01T00:00:00.0000000Z');
                INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json)
                VALUES (1, 1, 'Heat.mkv', 1, 1, '2026-01-01T00:00:00.0000000Z', '{}');
                INSERT INTO titles(id, tmdb_id, kind, name) VALUES
                    (1, 10, 'movie', 'Heat'), (2, 20, 'show', 'Lost'), (3, 30, 'movie', 'Up'), (4, 40, 'movie', 'Old');
                INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (1, 1, 1, 'auto');
                INSERT INTO episodes(id, title_id, season, number) VALUES (21, 2, 1, 1);
                INSERT INTO episode_watched(user_id, episode_id, watched_at) VALUES (1, 21, '2026-02-01T00:00:00.0000000Z');
                INSERT INTO collections(id, name, user_id) VALUES (1, 'Picks', 1);
                INSERT INTO collection_titles(collection_id, title_id, position) VALUES (1, 1, 5), (1, 3, 2);
                INSERT INTO title_cache(scope, kind, tmdb_id, json, fetched_at) VALUES
                    ('library', 'movie', 100, '{"tmdbId":100,"kind":"Movie","name":"Dune","year":2021,"posterPath":"/dune.jpg","rating":8.1,"seasonNumbers":[]}', '2026-03-01T00:00:00.0000000Z'),
                    ('library', 'show', 200, '{"tmdbId":200,"kind":"Show","name":"Severance","year":2022,"imdbRating":8.7,"seasonNumbers":[1]}', '2026-03-02T00:00:00.0000000Z');
                INSERT INTO watchlist(kind, tmdb_id, added_at) VALUES
                    ('movie', 100, '2026-04-01T00:00:00.0000000Z'), ('show', 200, '2026-04-02T00:00:00.0000000Z'),
                    ('movie', 300, '2026-04-03T00:00:00.0000000Z'), ('movie', 10, '2026-04-04T00:00:00.0000000Z');
                INSERT INTO collection_saved(collection_id, kind, tmdb_id, position) VALUES (1, 'show', 200, 3), (1, 'movie', 10, 1);
                """);
        }

        SqliteConnection.ClearAllPools();

        using var migrated = new LibraryDatabase(DbPath).Open();
        Assert.Equal(31, migrated.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v27.bak")));

        var saved = migrated.Query<(string Kind, long Key, string AddedAt)>(
            "SELECT t.kind, t.tmdb_id, w.added_at FROM watchlist w JOIN titles t ON t.id = w.title_id ORDER BY w.added_at").ToList();
        Assert.Equal(
            [("movie", 100L, "2026-04-01T00:00:00.0000000Z"), ("show", 200L, "2026-04-02T00:00:00.0000000Z"), ("movie", 10L, "2026-04-04T00:00:00.0000000Z")],
            saved);

        var dune = migrated.QuerySingle<(string Name, long Year, string Poster, double Rating, string Source, string FetchedAt)>(
            "SELECT name, year, poster_path, rating, rating_source, fetched_at FROM titles WHERE kind = 'movie' AND tmdb_id = 100");
        Assert.Equal(("Dune", 2021L, "/dune.jpg", 8.1, "tmdb", "2026-03-01T00:00:00.0000000Z"), dune);
        var severance = migrated.QuerySingle<(double Rating, string Source)>(
            "SELECT rating, rating_source FROM titles WHERE kind = 'show' AND tmdb_id = 200");
        Assert.Equal((8.7, "imdb"), severance);

        var members = migrated.Query<(long Key, long Position)>(
            "SELECT t.tmdb_id, c.position FROM collection_titles c JOIN titles t ON t.id = c.title_id WHERE c.collection_id = 1 ORDER BY t.tmdb_id").ToList();
        Assert.Equal([(10L, 5L), (30L, 2L), (200L, 3L)], members);

        var archived = migrated.Query<long>("SELECT tmdb_id FROM titles WHERE archived_at IS NOT NULL ORDER BY tmdb_id").ToList();
        Assert.Equal([20L, 30L], archived);
        Assert.Equal(0, migrated.ExecuteScalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IN (40, 300)"));
        Assert.Equal(1, migrated.ExecuteScalar<int>("SELECT COUNT(*) FROM episode_watched"));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        using (var connection = new LibraryDatabase(DbPath).Open()) DowngradeToV27(connection);
        SqliteConnection.ClearAllPools();

        using (new LibraryDatabase(DbPath).Open())
        {
        }

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
