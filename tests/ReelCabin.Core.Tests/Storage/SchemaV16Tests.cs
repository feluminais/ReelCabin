using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV16Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>
    /// A show with one episode and a movie. Files, all matched: 1 a part no episode was found for, 2 the same but
    /// matched by hand, 3 an episode, 4 the movie, 5 a part a rule placed.
    /// </summary>
    private void MakeV15File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            SchemaV17Tests.DowngradeToV16(connection);
            connection.Execute(
                """
                ALTER TABLE file_episodes DROP COLUMN part;
               
                PRAGMA user_version = 15;
                INSERT INTO folders(id, path, added_at) VALUES (1, 'M:\Shows', '2026-01-01T00:00:00Z');
                INSERT INTO titles(id, tmdb_id, kind, name) VALUES (1, 615, 'show', 'Futurama'), (2, 603, 'movie', 'The Matrix');
                INSERT INTO episodes(id, title_id, season, number, name) VALUES (1, 1, 1, 1, 'Space Pilot 3000');
                INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json, status) VALUES
                    (1, 1, 'a.mkv', 1, 1, '2026-01-01T00:00:00Z', '{}', 'matched'),
                    (2, 1, 'b.mkv', 1, 1, '2026-01-01T00:00:00Z', '{}', 'matched'),
                    (3, 1, 'c.mkv', 1, 1, '2026-01-01T00:00:00Z', '{}', 'matched'),
                    (4, 1, 'd.mkv', 1, 1, '2026-01-01T00:00:00Z', '{}', 'matched'),
                    (5, 1, 'e.mkv', 1, 1, '2026-01-01T00:00:00Z', '{}', 'matched');
                INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES
                    (1, 1, 0.9, 'auto'), (2, 1, 1, 'user'), (3, 1, 0.9, 'auto'), (4, 2, 0.9, 'auto'), (5, 1, 1, 'rule');
                INSERT INTO file_episodes(file_id, episode_id) VALUES (3, 1);
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV15Database_Migrates_QueuingAShowsFilesWithNoEpisode_AndLeavesABackup()
    {
        MakeV15File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(
            [(1, "pending"), (2, "matched"), (3, "matched"), (4, "matched"), (5, "pending")],
            connection.Query<(int, string)>("SELECT id, status FROM files ORDER BY id"));
        Assert.Equal([(3, (int?)null)], connection.Query<(int, int?)>("SELECT file_id, part FROM file_episodes"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v15.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV15File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
