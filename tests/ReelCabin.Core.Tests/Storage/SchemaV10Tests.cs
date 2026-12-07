using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV10Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    private string BackupPath => Path.Combine(_dir, "library.v9.bak");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v9 file looked like: no show marked watched as a whole.</summary>
    internal static void DowngradeToV9(SqliteConnection connection)
    {
        SchemaV11Tests.DowngradeToV10(connection);
        connection.Execute(
            """
            DROP TABLE IF EXISTS show_watched;
            PRAGMA user_version = 9;
            """);
    }

    // A show with one episode file watched and a rating typed for it.
    private void MakeV9File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV9(connection);
            connection.Execute(
                """
                INSERT INTO titles(tmdb_id, kind, name) VALUES (1399, 'show', 'Dark');
                INSERT INTO folders(path, enabled, added_at) VALUES ('X:\Media', 1, '2026-01-01');
                INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status)
                    VALUES (1, 'Dark.S01E01.mkv', 1, 1, '2026-01-01', 0, '{}', 'matched');
                INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played)
                    VALUES (1, 1, 2600, 2700, 1, '2026-10-27T10:00:00.0000000Z');
                INSERT INTO episode_ratings(show_id, season, episode, source, rating) VALUES (1399, 1, 1, 0, 9.5);
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV9Database_MigratesKeepingItsRows_AndLeavesABackup()
    {
        MakeV9File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal("Dark", connection.ExecuteScalar<string>("SELECT name FROM titles"));
        Assert.Equal((2600.0, 1L), connection.QuerySingle<(double, long)>("SELECT position_s, watched FROM progress"));
        Assert.Equal(9.5, connection.ExecuteScalar<double>("SELECT rating FROM episode_ratings"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM title_watched")); // no show starts out marked
        Assert.True(File.Exists(BackupPath));
    }

    [Fact]
    public void AMigratedFile_KeepsAShowMark_UntilItsTitleOrItsUserGoes()
    {
        MakeV9File();
        var db = new LibraryDatabase(DbPath);
        var titleId = 0;
        using (var connection = db.Open()) titleId = connection.ExecuteScalar<int>("SELECT id FROM titles");

        new ProgressStore(db).SetShowWatched(LibraryDatabase.OwnerId, titleId, true);

        using var again = db.Open();
        Assert.NotNull(again.ExecuteScalar<string>("SELECT watched_at FROM title_watched WHERE user_id = 1 AND title_id = @titleId", new { titleId }));
        again.Execute("DELETE FROM titles WHERE id = @titleId", new { titleId });
        Assert.Equal(0, again.ExecuteScalar<int>("SELECT COUNT(*) FROM title_watched"));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV9File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
