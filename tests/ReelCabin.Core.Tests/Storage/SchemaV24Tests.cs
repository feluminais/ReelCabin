using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV24Tests : IDisposable
{
    private const int Owner = LibraryDatabase.OwnerId;

    // Times as the store writes them. The watched file was marked after it was last played.
    private const string Played = "2026-11-01T20:00:00.000Z";
    private const string Marked = "2026-11-01T21:00:00.000Z";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v23 file looked like: one time per row.</summary>
    internal static void DowngradeToV23(SqliteConnection connection)
    {
        SchemaV26Tests.DowngradeToV25(connection);
        connection.Execute(
            """
            ALTER TABLE progress DROP COLUMN watched_at;
            ALTER TABLE progress DROP COLUMN duration_at;
            ALTER TABLE progress DROP COLUMN unwatched_at;
            PRAGMA user_version = 23;
            """);
    }

    /// <summary>
    /// A library of an older version with three files of one show: one left half-way, one watched with its episode
    /// marked, and one whose length was never known. Returns the file ids in that order. A v22 file passes through the
    /// v23 step too, which changes no table and touches only file tags.
    /// </summary>
    private (int Halfway, int Watched, int NoLength) MakeOldFile(int version)
    {
        (int, int, int) ids;
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV23(connection);
            connection.Execute($"PRAGMA user_version = {version}");
            connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
            var show = connection.ExecuteScalar<int>("INSERT INTO titles(tmdb_id, kind, name) VALUES (70523, 'show', 'Dark') RETURNING id");
            int File(int number)
            {
                var episode = connection.ExecuteScalar<int>(
                    "INSERT INTO episodes(title_id, season, number) VALUES (@show, 1, @number) RETURNING id", new { show, number });
                var file = connection.ExecuteScalar<int>(
                    "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
                    "VALUES (1, @path, 1, 1, '2026-01-01', 0, '{}', 'matched') RETURNING id", new { path = $"e{number}.mkv" });
                connection.Execute("INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@file, @show, 1, 'auto')", new { file, show });
                connection.Execute("INSERT INTO file_episodes(file_id, episode_id, part) VALUES (@file, @episode, NULL)", new { file, episode });
                return file;
            }

            ids = (File(1), File(2), File(3));
            connection.Execute(
                """
                INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at) VALUES
                    (1, @halfway, 1200, 3000, 0, @played, @played),
                    (1, @watched, 2950, 3000, 1, @played, @marked),
                    (1, @noLength, 400, 0, 0, @played, @played);
                INSERT INTO episode_watched(user_id, episode_id, watched_at, via_file_id)
                SELECT 1, episode_id, @marked, file_id FROM file_episodes WHERE file_id = @watched;
                """,
                new { halfway = ids.Item1, watched = ids.Item2, noLength = ids.Item3, played = Played, marked = Marked });
        }

        SqliteConnection.ClearAllPools();
        return ids;
    }

    [Theory]
    [InlineData(22)]
    [InlineData(23)]
    public void SchemaV24_Upgrade_ShowsTheSameProgress_AndGivesEachFieldTheTimeOfItsRow(int from)
    {
        var (halfway, watched, noLength) = MakeOldFile(from);

        var db = new LibraryDatabase(DbPath);
        var store = new ProgressStore(db, _clock);
        var played = DateTime.Parse(Played, null, System.Globalization.DateTimeStyles.RoundtripKind);
        Assert.Equal(new Progress(halfway, 1200, 3000, false, played), store.Get(Owner, halfway));
        Assert.Equal(new Progress(watched, 2950, 3000, true, played), store.Get(Owner, watched));
        Assert.Equal(new Progress(noLength, 400, 0, false, played), store.Get(Owner, noLength));
        Assert.Equal((1200, 0, 400), (store.ResumeS(Owner, halfway), store.ResumeS(Owner, watched), store.ResumeS(Owner, noLength)));
        Assert.Single(store.WatchedEpisodeIds(Owner));

        using var connection = db.Open();
        Assert.Equal(26, connection.ExecuteScalar<int>("PRAGMA user_version"));
        var times = connection.Query<(long File, string? Position, string? Watched, string? Duration, string? Unwatched)>(
            "SELECT file_id, updated_at, watched_at, duration_at, unwatched_at FROM progress ORDER BY file_id").ToList();
        Assert.Equal(
            [(halfway, Played, Played, Played, null), (watched, Marked, Marked, Marked, null), (noLength, Played, Played, Played, null)],
            times.Select(t => ((int)t.File, t.Position, t.Watched, t.Duration, t.Unwatched)).ToList());
        Assert.True(File.Exists(Path.Combine(_dir, $"library.v{from}.bak")));
    }

    // Each field got the time its row had, so a delayed report settles as it did when the row had one time.
    [Fact]
    public void SchemaV24_Upgrade_TheNextReport_SettlesAsItDidBefore()
    {
        var (halfway, watched, noLength) = MakeOldFile(23);
        var store = new ProgressStore(new LibraryDatabase(DbPath), _clock);
        var played = DateTimeOffset.Parse(Played, null, System.Globalization.DateTimeStyles.RoundtripKind);

        // Older than the whole row, as before: nothing of it is taken.
        Assert.False(store.SaveIfNewer(Owner, halfway, new ProgressEntry(2950, 3000, true, played.AddMinutes(-5))));
        Assert.False(store.SaveIfNewer(Owner, noLength, new ProgressEntry(100, 3100, null, played.AddMinutes(-5))));
        Assert.False(store.SetWatchedIfNewer(Owner, watched, false, played.AddMinutes(30)));
        Assert.Equal((1200, false), (store.Get(Owner, halfway)!.PositionS, store.Get(Owner, halfway)!.Watched));
        Assert.Equal(0, store.Get(Owner, noLength)!.DurationS);
        Assert.True(store.Get(Owner, watched)!.Watched);

        // Newer than the row, as before: taken.
        Assert.True(store.SetWatchedIfNewer(Owner, watched, false, played.AddHours(2)));
        Assert.Equal(new Progress(watched, 0, 3000, false, played.UtcDateTime), store.Get(Owner, watched));
        Assert.Empty(store.WatchedEpisodeIds(Owner));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(23)]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase(int from)
    {
        MakeOldFile(from);

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
