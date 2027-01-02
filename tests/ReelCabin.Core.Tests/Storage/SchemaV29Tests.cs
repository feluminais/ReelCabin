using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV29Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 28 had.</summary>
    internal static void DowngradeToV28(SqliteConnection connection)
    {
        SchemaV30Tests.DowngradeToV29(connection);
        connection.Execute(
            """
            DROP TABLE title_overrides;
            DROP TABLE season_overrides;
            DROP TABLE episode_overrides;
            DROP TABLE file_overrides;
            DROP TABLE folder_overrides;
            CREATE TABLE overrides (
                target_kind  TEXT    NOT NULL,
                target_id    INTEGER NOT NULL,
                display_name TEXT,
                hidden       INTEGER NOT NULL DEFAULT 0,
                poster_path  TEXT,
                PRIMARY KEY (target_kind, target_id)
            );
            PRAGMA user_version = 28;
            """);
    }

    // One row of each kind (two seasons, one of them the specials), and one of each kind whose target is gone.
    private const string Overrides =
        """
        INSERT INTO folders(id, path, added_at) VALUES (3, 'D:\Shows', '2026-01-01T00:00:00.0000000Z');
        INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json)
        VALUES (7, 3, 'Lost S01E01.mkv', 1, 1, '2026-01-01T00:00:00.0000000Z', '{}');
        INSERT INTO titles(id, tmdb_id, kind, name) VALUES (12, 20, 'show', 'Lost'), (13, 30, 'movie', 'Up');
        INSERT INTO episodes(id, title_id, season, number) VALUES (21, 12, 1, 1);
        INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (7, 12, 1, 'auto');
        INSERT INTO watchlist VALUES ({0});
        INSERT INTO overrides(target_kind, target_id, display_name, hidden, poster_path) VALUES
            ('title', 12, 'Lost (mine)', 0, '/customposter-1.png'), ('title', 13, NULL, 1, NULL),
            ('season', 12000, 'Extras', 0, NULL), ('season', 12002, NULL, 1, NULL),
            ('episode', 21, 'Pilot', 1, NULL),
            ('file', 7, 'First one', 0, NULL),
            ('folder', 3, NULL, 1, NULL),
            ('title', 99, 'Gone', 0, NULL), ('season', 99001, 'Gone', 0, NULL), ('episode', 99, 'Gone', 0, NULL),
            ('file', 99, 'Gone', 0, NULL), ('folder', 99, 'Gone', 0, NULL);
        """;

    private static readonly OverrideRow[] Kept =
    [
        new(TargetKind.Title, 12, "Lost (mine)", false, "/customposter-1.png"),
        new(TargetKind.Title, 13, null, true),
        new(TargetKind.Season, 12000, "Extras", false),
        new(TargetKind.Season, 12002, null, true),
        new(TargetKind.Episode, 21, "Pilot", true),
        new(TargetKind.File, 7, "First one", false),
        new(TargetKind.Folder, 3, null, true),
    ];

    private void MakeOldFile(Action<SqliteConnection> downgrade, string watchlistRow)
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            downgrade(connection);
            connection.Execute(Overrides.Replace("{0}", watchlistRow, StringComparison.Ordinal));
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV28Database_Migrates_EveryKindOfOverride_AndDropsTheOnesWithNoTarget()
    {
        MakeOldFile(DowngradeToV28, "13, '2026-04-01T00:00:00.0000000Z'");

        var db = new LibraryDatabase(DbPath);
        using var migrated = db.Open();

        Assert.Equal(33, migrated.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v28.bak")));
        Assert.Equal(Kept, InOrder(new OverrideStore(db).All()));
        Assert.Equal(0, migrated.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'overrides'"));
    }

    [Fact]
    public void AV19Database_KeepsItsOverrides()
    {
        // Version 19's watchlist is keyed by the source's id. Title 13 is saved, so the v28 step keeps it.
        MakeOldFile(
            connection =>
            {
                SchemaV20Tests.DowngradeToV19(connection);
                connection.Execute(
                    """
                    INSERT INTO title_cache(scope, kind, tmdb_id, json, fetched_at)
                    VALUES ('library', 'movie', 30, '{"tmdbId":30,"kind":"Movie","name":"Up","seasonNumbers":[]}', '2026-03-01T00:00:00.0000000Z');
                    """);
            },
            "'movie', 30, '2026-04-01T00:00:00.0000000Z'");

        var db = new LibraryDatabase(DbPath);
        db.Open().Dispose();

        Assert.Equal(Kept, InOrder(new OverrideStore(db).All()));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        using (var connection = new LibraryDatabase(DbPath).Open()) DowngradeToV28(connection);
        SqliteConnection.ClearAllPools();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }

    private static IEnumerable<OverrideRow> InOrder(IEnumerable<OverrideRow> rows) =>
        rows.OrderBy(r => r.Kind).ThenBy(r => r.TargetId);
}
