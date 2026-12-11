using Dapper;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class WatchHistoryTests : IDisposable
{
    private const int Owner = LibraryDatabase.OwnerId;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly FakeClock _clock = new();
    private readonly ProgressStore _store;
    private readonly MatchStore _matches;
    private readonly int _show;
    private readonly int _movie;
    private readonly int _e1;
    private readonly int _e2;
    private readonly int _e3;

    public WatchHistoryTests()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new ProgressStore(_db, _clock);
        _matches = new MatchStore(_db, _clock);
        using var connection = _db.Open();
        connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        _show = connection.ExecuteScalar<int>("INSERT INTO titles(tmdb_id, kind, name) VALUES (70523, 'show', 'Dark') RETURNING id");
        _movie = connection.ExecuteScalar<int>("INSERT INTO titles(tmdb_id, kind, name) VALUES (949, 'movie', 'Heat') RETURNING id");
        _e1 = Episode(connection, 1);
        _e2 = Episode(connection, 2);
        _e3 = Episode(connection, 3);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private int Episode(SqliteConnection connection, int number) => connection.ExecuteScalar<int>(
        "INSERT INTO episodes(title_id, season, number) VALUES (@_show, 1, @number) RETURNING id", new { _show, number });

    /// <summary>A file of the title, holding the episodes given (with a part number for a part).</summary>
    private int AddFile(string name, int titleId, params (int EpisodeId, int? Part)[] episodes)
    {
        using var connection = _db.Open();
        var id = connection.ExecuteScalar<int>(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (1, @name, 1, 1, '2026-01-01', 0, '{}', 'matched') RETURNING id", new { name });
        connection.Execute("INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@id, @titleId, 1, 'auto')", new { id, titleId });
        foreach (var (episodeId, part) in episodes)
        {
            connection.Execute("INSERT INTO file_episodes(file_id, episode_id, part) VALUES (@id, @episodeId, @part)", new { id, episodeId, part });
        }

        return id;
    }

    private int AddUser(string name)
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<int>(
            "INSERT INTO users(name, role, created_at) VALUES (@name, 'viewer', '2026-01-01') RETURNING id", new { name });
    }

    private List<(int EpisodeId, string WatchedAt, int? ViaFileId)> EpisodeMarks(int userId = Owner)
    {
        using var connection = _db.Open();
        return connection.Query<(int, string, int?)>(
            "SELECT episode_id, watched_at, via_file_id FROM episode_watched WHERE user_id = @userId ORDER BY episode_id",
            new { userId }).ToList();
    }

    private List<(int TitleId, string WatchedAt, int? ViaFileId)> TitleMarks(int userId = Owner)
    {
        using var connection = _db.Open();
        return connection.Query<(int, string, int?)>(
            "SELECT title_id, watched_at, via_file_id FROM title_watched WHERE user_id = @userId ORDER BY title_id",
            new { userId }).ToList();
    }

    private string Now => FileStore.FormatTime(_clock.GetUtcNow());

    [Fact]
    public void SetWatched_AnEpisodeFile_MarksItsEpisodes_AndForgettingTheFileKeepsTheMark()
    {
        var file = AddFile("Dark.S01E01-E02.mkv", _show, (_e1, null), (_e2, null));

        _store.SetWatched(Owner, file, true);
        using (var connection = _db.Open()) connection.Execute("DELETE FROM files WHERE id = @file", new { file });

        Assert.Equal([_e1, _e2], _store.WatchedEpisodeIds(Owner));
        Assert.Equal([(_e1, Now, (int?)null), (_e2, Now, null)], EpisodeMarks());
    }

    [Fact]
    public void SetWatched_AMovieFile_MarksTheMovie()
    {
        var file = AddFile("Heat.mkv", _movie);

        _store.SetWatched(Owner, file, true);

        Assert.Equal([(_movie, Now, (int?)file)], TitleMarks());
        Assert.Empty(EpisodeMarks());
    }

    [Fact]
    public void SetWatched_OnePart_MarksNothing_TheLastPart_MarksTheEpisode()
    {
        var part1 = AddFile("Dark.S01E03.Part1.mkv", _show, (_e3, 1));
        var part2 = AddFile("Dark.S01E03.Part2.mkv", _show, (_e3, 2));

        _store.SetWatched(Owner, part1, true);
        Assert.Empty(EpisodeMarks());

        _store.SetWatched(Owner, part2, true);
        Assert.Equal([(_e3, Now, (int?)part2)], EpisodeMarks());
    }

    [Fact]
    public void SetWatched_False_OnOneCopy_UnmarksTheEpisode_AndClearsTheOtherCopy()
    {
        var copyA = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        var copyB = AddFile("Dark.S01E01.1080p.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, [copyA, copyB], true);

        _store.SetWatched(Owner, copyA, false);

        Assert.Empty(_store.WatchedEpisodeIds(Owner));
        Assert.False(_store.Get(Owner, copyB)!.Watched);
    }

    [Fact]
    public void SetWatched_False_OnOnePart_UnmarksTheEpisode_AndKeepsTheOtherPart()
    {
        var part1 = AddFile("Dark.S01E03.Part1.mkv", _show, (_e3, 1));
        var part2 = AddFile("Dark.S01E03.Part2.mkv", _show, (_e3, 2));
        _store.SetWatched(Owner, [part1, part2], true);

        _store.SetWatched(Owner, part2, false);

        Assert.Empty(EpisodeMarks());
        Assert.True(_store.Get(Owner, part1)!.Watched);
    }

    [Fact]
    public void SetWatched_AgainOnAMarkedEpisode_KeepsTheTimeOfTheFirstMark()
    {
        var copyA = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        var copyB = AddFile("Dark.S01E01.1080p.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, copyA, true);
        var first = Now;
        _clock.Advance(TimeSpan.FromHours(1));

        _store.SetWatched(Owner, copyB, true);

        Assert.Equal([(_e1, first, (int?)copyA)], EpisodeMarks());
    }

    [Fact]
    public void ResetProgress_UnmarksTheEpisode()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, file, true);

        _store.ResetProgress(Owner, file);

        Assert.Empty(EpisodeMarks());
    }

    [Fact]
    public void SaveIfNewer_SayingWatched_MarksTheEpisode_AtTheEntrysTime()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        var at = _clock.GetUtcNow().AddMinutes(-5);

        Assert.True(_store.SaveIfNewer(Owner, file, new ProgressEntry(2700, 2800, true, at)));

        Assert.Equal([(_e1, FileStore.FormatTime(at), (int?)file)], EpisodeMarks());
    }

    [Fact]
    public void SaveIfNewer_SayingUnwatched_UnmarksIt()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, file, true);
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(_store.SaveIfNewer(Owner, file, new ProgressEntry(0, 2800, false, _clock.GetUtcNow())));

        Assert.Empty(EpisodeMarks());
    }

    [Fact]
    public void SaveIfNewer_ThatLosesTheFlag_WritesNoMark()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        var now = _clock.GetUtcNow();
        Assert.True(_store.SaveIfNewer(Owner, file, new ProgressEntry(600, 2800, false, now)));

        Assert.False(_store.SaveIfNewer(Owner, file, new ProgressEntry(2700, 2800, true, now.AddMinutes(-10))));

        Assert.Empty(EpisodeMarks());
    }

    [Fact]
    public void SaveIfNewer_ForOneAccount_MarksNothingForAnother()
    {
        var anna = AddUser("Anna");
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));

        Assert.True(_store.SaveIfNewer(anna, file, new ProgressEntry(2700, 2800, true, _clock.GetUtcNow())));

        Assert.Equal([_e1], _store.WatchedEpisodeIds(anna));
        Assert.Empty(EpisodeMarks(Owner));
    }

    // ---- A file whose match changes ----

    [Fact]
    public void FixMatch_MovesTheFilesMarks_ToTheNewEpisode()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, file, true);
        var watchedAt = Now;
        _clock.Advance(TimeSpan.FromHours(1));

        _matches.SetUserMatch(file, _show, [_e2], null);

        Assert.Equal([(_e2, watchedAt, (int?)file)], EpisodeMarks());
    }

    [Fact]
    public void FixMatch_ToAnotherTitle_MovesTheMovieMark()
    {
        int other;
        using (var connection = _db.Open())
            other = connection.ExecuteScalar<int>("INSERT INTO titles(tmdb_id, kind, name) VALUES (680, 'movie', 'Pulp Fiction') RETURNING id");
        var file = AddFile("Heat.mkv", _movie);
        _store.SetWatched(Owner, file, true);
        var watchedAt = Now;
        _clock.Advance(TimeSpan.FromHours(1));

        _matches.SetUserMatch(file, other, [], null);

        Assert.Equal([(other, watchedAt, (int?)file)], TitleMarks());
    }

    [Fact]
    public void Rematch_OnTheSameEpisodes_KeepsTheMarksAndTheirTime()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        _store.Save(Owner, file, 600, 2800);
        _clock.Advance(TimeSpan.FromHours(1));
        _store.SetWatched(Owner, file, true);
        var watchedAt = Now;
        _clock.Advance(TimeSpan.FromHours(1));

        Assert.True(_matches.SetMatch(file, _show, [_e1], 0.9, "auto"));
        Assert.True(_matches.SetMatch(file, _show, [_e1], 0.9, "auto"));

        Assert.Equal([(_e1, watchedAt, (int?)file)], EpisodeMarks());
    }

    [Fact]
    public void AMarkMadeByHand_StaysWhenAFilesMatchChanges()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, file, true);
        _store.SetShowWatched(Owner, _show, true);

        _matches.SetUserMatch(file, _movie, [], null);

        Assert.Contains(TitleMarks(), mark => mark.TitleId == _show && mark.ViaFileId is null);
    }

    [Fact]
    public void AFileMovedAway_LeavesTheEpisodeWatched_WhenAnotherWatchedCopyHoldsIt()
    {
        var copyA = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        var copyB = AddFile("Dark.S01E01.1080p.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, [copyA, copyB], true);

        _matches.SetUserMatch(copyA, _show, [_e2], null);

        Assert.Equal([_e1, _e2], _store.WatchedEpisodeIds(Owner));
        Assert.Equal(copyB, EpisodeMarks().Single(m => m.EpisodeId == _e1).ViaFileId);
    }

    [Fact]
    public void AFileWatchedWithNoPlayTime_IsMarkedAtTheLibrarysTime_WhenItsMatchChanges()
    {
        var file = AddFile("Dark.S01E01.mkv", _show);
        using (var connection = _db.Open())
        {
            connection.Execute(
                "INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played) VALUES (@Owner, @file, 0, 0, 1, NULL)",
                new { Owner, file });
        }

        _matches.SetUserMatch(file, _show, [_e1], null);

        Assert.Equal(Now, EpisodeMarks().Single().WatchedAt);
    }

    [Fact]
    public void AFileMarkedNotMedia_TakesItsMarksAlong()
    {
        var file = AddFile("Dark.S01E01.mkv", _show, (_e1, null));
        _store.SetWatched(Owner, file, true);

        _matches.SetNotMedia(file);

        Assert.Empty(EpisodeMarks());
    }
}
