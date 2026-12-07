using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV17Tests : IDisposable
{
    private const string T0 = "2026-01-01T00:00:00.0000000Z";
    private const string T1 = "2026-02-01T00:00:00.0000000Z";
    private const string T2 = "2026-03-01T00:00:00.0000000Z";
    private const string T3 = "2026-04-01T00:00:00.0000000Z";
    private const string T4 = "2026-05-01T00:00:00.0000000Z";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v16 file looked like: watched marks only on files, and a show's own mark.</summary>
    internal static void DowngradeToV16(SqliteConnection connection)
    {
        SchemaV18Tests.DowngradeToV17(connection);
        connection.Execute(
        """
        DROP TABLE episode_watched;
        DROP TABLE title_watched;
        CREATE TABLE show_watched (
            user_id   INTEGER NOT NULL REFERENCES users(id)  ON DELETE CASCADE,
            title_id  INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
            marked_at TEXT    NOT NULL,
            PRIMARY KEY (user_id, title_id)
        );
        CREATE INDEX ix_show_watched_title ON show_watched(title_id);
        PRAGMA user_version = 16;
        """);
    }

    /// <summary>
    /// Show 1 with episodes 1 to 3 and movie 2. Files: 1 and 7 hold episode 1, 2 holds episode 2, 3 and 4 are the two
    /// parts of episode 3, 5 and 6 are copies of the movie. Account 1 watched files 1 (at T1), 7 (at T2), 3 and 5 (with
    /// no time), and marked the show; account 2 watched both parts of episode 3.
    /// </summary>
    private void MakeV16File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV16(connection);
            connection.Execute(
                $"""
                INSERT INTO users(id, name, role, created_at) VALUES (2, 'Anna', 'viewer', '{T0}');
                INSERT INTO folders(id, path, added_at) VALUES (1, 'M:\Media', '{T0}');
                INSERT INTO titles(id, tmdb_id, kind, name) VALUES (1, 70523, 'show', 'Dark'), (2, 949, 'movie', 'Heat');
                INSERT INTO episodes(id, title_id, season, number) VALUES (1, 1, 1, 1), (2, 1, 1, 2), (3, 1, 1, 3);
                INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json, status) VALUES
                    (1, 1, '1.mkv', 1, 1, '{T0}', '{"{}"}', 'matched'),
                    (2, 1, '2.mkv', 1, 1, '{T0}', '{"{}"}', 'matched'),
                    (3, 1, '3a.mkv', 1, 1, '{T0}', '{"{}"}', 'matched'),
                    (4, 1, '3b.mkv', 1, 1, '{T0}', '{"{}"}', 'matched'),
                    (5, 1, 'heat.mkv', 1, 1, '{T0}', '{"{}"}', 'matched'),
                    (6, 1, 'heat2.mkv', 1, 1, '{T0}', '{"{}"}', 'matched'),
                    (7, 1, '1b.mkv', 1, 1, '{T0}', '{"{}"}', 'matched');
                INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES
                    (1, 1, 1, 'auto'), (2, 1, 1, 'auto'), (3, 1, 1, 'auto'), (4, 1, 1, 'auto'),
                    (5, 2, 1, 'auto'), (6, 2, 1, 'auto'), (7, 1, 1, 'auto');
                INSERT INTO file_episodes(file_id, episode_id, part) VALUES
                    (1, 1, NULL), (2, 2, NULL), (3, 3, 1), (4, 3, 2), (7, 1, NULL);
                INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played) VALUES
                    (1, 1, 0, 0, 1, '{T1}'),
                    (1, 7, 0, 0, 1, '{T2}'),
                    (1, 2, 10, 100, 0, '{T2}'),
                    (1, 3, 0, 0, 1, '{T1}'),
                    (1, 4, 10, 100, 0, '{T1}'),
                    (1, 5, 0, 0, 1, NULL),
                    (2, 3, 0, 0, 1, '{T3}'),
                    (2, 4, 0, 0, 1, '{T4}');
                INSERT INTO show_watched(user_id, title_id, marked_at) VALUES (1, 1, '{T0}');
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV16Database_Migrates_WatchedFilesToMarks_AndLeavesABackup()
    {
        MakeV16File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v16.bak")));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'show_watched'"));
        // Account 1 has not finished episode 3 (its second part is unwatched) nor episode 2. Episode 1 takes the later copy.
        Assert.Equal(
            [(1, 1, T2, (int?)7), (2, 3, T4, 4)],
            connection.Query<(int, int, string, int?)>(
                "SELECT user_id, episode_id, watched_at, via_file_id FROM episode_watched ORDER BY user_id, episode_id"));
        Assert.Equal(
            [(1, 1, T0, (int?)null), (1, 2, "", 5)],
            connection.Query<(int, int, string, int?)>(
                    "SELECT user_id, title_id, watched_at, via_file_id FROM title_watched ORDER BY user_id, title_id")
                .Select(row => row.Item2 == 2 ? row with { Item3 = "" } : row));
        // The movie's watched file had no time: it takes the time of the migration.
        Assert.False(string.IsNullOrEmpty(connection.ExecuteScalar<string>("SELECT watched_at FROM title_watched WHERE title_id = 2")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV16File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
