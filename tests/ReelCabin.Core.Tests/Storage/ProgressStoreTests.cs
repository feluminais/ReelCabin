using Dapper;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class ProgressStoreTests : IDisposable
{
    private const int Owner = LibraryDatabase.OwnerId;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly FakeClock _clock = new();
    private readonly ProgressStore _store;
    private readonly int _fileId;

    public ProgressStoreTests()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new ProgressStore(_db, _clock);
        using var connection = _db.Open();
        connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        connection.Execute(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (1, 'a.mkv', 1, 1, '2026-01-01', 0, '{}', 'matched')");
        _fileId = connection.ExecuteScalar<int>("SELECT id FROM files");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SetWatched_ManyFiles_AllOrNone()
    {
        var thrown = Assert.ThrowsAny<Exception>(() => _store.SetWatched(Owner, [_fileId, _fileId + 999], true));

        Assert.True(ProgressStore.IsUnknownFile(thrown));
        Assert.Null(_store.Get(Owner, _fileId));
    }

    [Fact]
    public void Save_StoresPositionDurationAndTime()
    {
        _store.Save(Owner, _fileId, 120.5, 3000);

        var saved = _store.Get(Owner, _fileId)!;
        Assert.Equal(new Progress(_fileId, 120.5, 3000, false, _clock.GetUtcNow().UtcDateTime), saved);
    }

    [Fact]
    public void Save_KeepsWatchedAndKnownDuration()
    {
        _store.Save(Owner, _fileId, 120, 3000);
        _store.SetWatched(Owner, _fileId, true);

        _store.Save(Owner, _fileId, 30, 0);

        var saved = _store.Get(Owner, _fileId)!;
        Assert.True(saved.Watched);
        Assert.Equal(30, saved.PositionS);
        Assert.Equal(3000, saved.DurationS);
    }

    [Fact]
    public void SetWatched_WithoutARow_CreatesOne()
    {
        _store.SetWatched(Owner, _fileId, true);

        var saved = _store.Get(Owner, _fileId)!;
        Assert.True(saved.Watched);
        Assert.Equal(0, saved.PositionS);
    }

    [Fact]
    public void SetWatched_True_KeepsThePosition()
    {
        _store.Save(Owner, _fileId, 120, 3000);
        _store.SetWatched(Owner, _fileId, true);

        Assert.Equal(120, _store.Get(Owner, _fileId)!.PositionS);
    }

    [Fact]
    public void SetWatched_False_ForgetsAFinishedPosition()
    {
        _store.Save(Owner, _fileId, 2900, 3000);
        _store.SetWatched(Owner, _fileId, true);

        _store.SetWatched(Owner, _fileId, false);

        var saved = _store.Get(Owner, _fileId)!;
        Assert.False(saved.Watched);
        Assert.Equal(0, saved.PositionS);
    }

    [Fact]
    public void SetWatched_False_KeepsAMidwayPosition()
    {
        _store.Save(Owner, _fileId, 1200, 3000);
        _store.SetWatched(Owner, _fileId, true);

        _store.SetWatched(Owner, _fileId, false);

        Assert.Equal(new Progress(_fileId, 1200, 3000, false, _clock.GetUtcNow().UtcDateTime), _store.Get(Owner, _fileId));
    }

    // The position goes exactly when WatchRules calls it finished. An unknown length never is.
    [Theory]
    [InlineData(2699, 3000)]
    [InlineData(2700, 3000)]
    [InlineData(3000, 3000)]
    [InlineData(500, 0)]
    public void SetWatched_False_ForgetsThePosition_ExactlyWhenItCountsAsFinished(double positionS, double durationS)
    {
        _store.Save(Owner, _fileId, positionS, durationS);

        _store.SetWatched(Owner, _fileId, false);

        Assert.Equal(WatchRules.IsWatched(positionS, durationS) ? 0 : positionS, _store.Get(Owner, _fileId)!.PositionS);
    }

    [Fact]
    public void ResetProgress_ForgetsTheFlagAndThePosition_AndKeepsTheRest()
    {
        _store.Save(Owner, _fileId, 1200, 3000);
        _store.SetWatched(Owner, _fileId, true);

        _store.ResetProgress(Owner, _fileId);

        Assert.Equal(new Progress(_fileId, 0, 3000, false, _clock.GetUtcNow().UtcDateTime), _store.Get(Owner, _fileId));
    }

    // The row a reset leaves reads as no progress, and an older report still loses to the reset: its place and flag
    // would show. Only the length it knew is taken.
    [Fact]
    public void ResetProgress_WithoutARow_ReadsAsNoProgress_AndBeatsAnOlderReport()
    {
        var before = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromHours(1));
        _store.ResetProgress(Owner, _fileId);
        Assert.Null(_store.Get(Owner, _fileId));
        Assert.Equal(0, _store.ResumeS(Owner, _fileId));

        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(1200, 3000, true, before)));

        Assert.Null(_store.Get(Owner, _fileId));
        using var connection = _db.Open();
        Assert.Equal(3000, connection.ExecuteScalar<double>("SELECT duration_s FROM progress WHERE file_id = @_fileId", new { _fileId }));
    }

    // ---- The mark of a whole show ----

    private int AddShow()
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<int>("INSERT INTO titles(kind, name) VALUES ('show', 'Dark') RETURNING id");
    }

    private string? MarkedAt(int titleId)
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<string?>(
            "SELECT watched_at FROM title_watched WHERE user_id = @Owner AND title_id = @titleId", new { Owner, titleId });
    }

    [Fact]
    public void SetShowWatched_SetsAndClearsTheMark_AndTouchesNoProgress()
    {
        var show = AddShow();
        _store.Save(Owner, _fileId, 1200, 3000);
        var before = _store.Get(Owner, _fileId);
        _clock.Advance(TimeSpan.FromMinutes(5));

        _store.SetShowWatched(Owner, show, true);

        Assert.Equal(FileStore.FormatTime(_clock.GetUtcNow()), MarkedAt(show));
        Assert.Equal(before, _store.Get(Owner, _fileId));

        _store.SetShowWatched(Owner, show, false);

        Assert.Null(MarkedAt(show));
        Assert.Equal(before, _store.Get(Owner, _fileId));
    }

    [Fact]
    public void SetShowWatched_OnAMarkedShow_KeepsTheTimeOfTheMark()
    {
        var show = AddShow();
        _store.SetShowWatched(Owner, show, true);
        var first = MarkedAt(show);
        _clock.Advance(TimeSpan.FromHours(1));

        _store.SetShowWatched(Owner, show, true);

        Assert.Equal(first, MarkedAt(show));
    }

    [Fact]
    public void SetShowWatched_IsPerUser()
    {
        var show = AddShow();
        using (var connection = _db.Open())
            connection.Execute("INSERT INTO users(id, name, role, created_at) VALUES (2, 'Sam', 'viewer', '2026-01-01')");

        _store.SetShowWatched(2, show, true);

        Assert.Null(MarkedAt(show));
    }

    [Fact]
    public void SetWatched_FilesAndShows_AllOrNone()
    {
        var show = AddShow();

        var thrown = Assert.ThrowsAny<Exception>(() => _store.SetWatched(Owner, [_fileId, _fileId + 999], true, [show]));

        Assert.True(ProgressStore.IsUnknownFile(thrown));
        Assert.Null(MarkedAt(show));
        Assert.Null(_store.Get(Owner, _fileId));
    }

    [Fact]
    public void SetShowWatched_UnknownShow_FailsLikeAnUnknownFile()
    {
        var thrown = Assert.ThrowsAny<Exception>(() => _store.SetShowWatched(Owner, 99999, true));

        Assert.True(ProgressStore.IsUnknownFile(thrown));
    }

    // The row an unwatch leaves reads as no progress, and an older report that says watched still loses to it. The
    // older mark still dates the file as last played, as the mark and then the unwatch would in time order.
    [Fact]
    public void SetWatched_False_WithoutARow_ReadsAsNoProgress_AndBeatsAnOlderMark()
    {
        var before = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromHours(1));
        _store.SetWatched(Owner, _fileId, false);
        Assert.Null(_store.Get(Owner, _fileId));

        Assert.False(_store.SetWatchedIfNewer(Owner, _fileId, true, before));

        Assert.Equal(new Progress(_fileId, 0, 0, false, before.UtcDateTime), _store.Get(Owner, _fileId));
    }

    [Fact]
    public void SaveIfNewer_NoRow_Stores()
    {
        var at = _clock.GetUtcNow().AddMinutes(-1);

        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(120, 3000, true, at)));

        Assert.Equal(new Progress(_fileId, 120, 3000, true, at.UtcDateTime), _store.Get(Owner, _fileId));
    }

    [Fact]
    public void SaveIfNewer_NoWordOnWatched_NoRow_IsNotWatched()
    {
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(120, 3000, null, _clock.GetUtcNow()));

        Assert.False(_store.Get(Owner, _fileId)!.Watched);
    }

    [Fact]
    public void SaveIfNewer_NewerEntry_Replaces()
    {
        var at = _clock.GetUtcNow().AddMinutes(-2);
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(120, 3000, null, at));

        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 3000, null, at.AddMinutes(1))));

        Assert.Equal(240, _store.Get(Owner, _fileId)!.PositionS);
    }

    [Fact]
    public void SaveIfNewer_OlderEntry_ChangesNothing()
    {
        var at = _clock.GetUtcNow().AddMinutes(-1);
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 3000, false, at));
        var before = _store.Get(Owner, _fileId);

        Assert.False(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(120, 1000, true, at.AddTicks(-1))));

        Assert.Equal(before, _store.Get(Owner, _fileId));
    }

    // A phone ahead of the server gets the same now twice when its reports land inside one tick of the clock.
    [Fact]
    public void SaveIfNewer_SameTime_TheLaterArrivalWins()
    {
        var at = _clock.GetUtcNow();
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(120, 3000, null, at));

        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 3000, null, at)));

        Assert.Equal(240, _store.Get(Owner, _fileId)!.PositionS);
    }

    [Fact]
    public void SaveIfNewer_FutureEntry_StampedNow_AndTheNextHonestEntryBeatsIt()
    {
        var now = _clock.GetUtcNow();
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(1000, 3000, null, now.AddHours(1)));

        Assert.Equal(now.UtcDateTime, _store.Get(Owner, _fileId)!.LastPlayed);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(50, 3000, null, _clock.GetUtcNow())));
        Assert.Equal(50, _store.Get(Owner, _fileId)!.PositionS);
    }

    [Fact]
    public void SaveIfNewer_OffsetTimes_CompareAsInstants()
    {
        var now = _clock.GetUtcNow();
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 3000, null, now.AddMinutes(-1)));

        // Its wall clock reads later than the saved one, but the moment is earlier.
        var earlier = now.AddMinutes(-2).ToOffset(TimeSpan.FromHours(5));

        Assert.False(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(120, 3000, null, earlier)));
        Assert.Equal(now.AddMinutes(-1).UtcDateTime, _store.Get(Owner, _fileId)!.LastPlayed);
    }

    [Fact]
    public void SaveIfNewer_KeepsWhatTheEntryDoesNotSay()
    {
        _store.Save(Owner, _fileId, 120, 3000);
        _store.SetWatched(Owner, _fileId, true);
        _clock.Advance(TimeSpan.FromMinutes(1));

        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 0, null, _clock.GetUtcNow()));

        var saved = _store.Get(Owner, _fileId)!;
        Assert.Equal(3000, saved.DurationS);
        Assert.True(saved.Watched);
        Assert.Equal(240, saved.PositionS);
    }

    [Fact]
    public void SaveIfNewer_RowWithNoTime_Replaced()
    {
        using (var connection = _db.Open())
        {
            connection.Execute(
                "INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played) VALUES (@Owner, @fileId, 5, 10, 0, NULL)",
                new { Owner, fileId = _fileId });
        }

        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 3000, null, _clock.GetUtcNow())));

        Assert.Equal(240, _store.Get(Owner, _fileId)!.PositionS);
    }

    [Fact]
    public void SaveIfNewer_IsPerUser()
    {
        using (var connection = _db.Open())
        {
            connection.Execute("INSERT INTO users(id, name, role, all_folders, created_at) VALUES (2, 'Sam', 'viewer', 1, '2026-01-01')");
        }

        var at = _clock.GetUtcNow();
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(240, 3000, null, at));

        Assert.True(_store.SaveIfNewer(2, _fileId, new ProgressEntry(120, 3000, null, at.AddMinutes(-1))));

        Assert.Equal(240, _store.Get(Owner, _fileId)!.PositionS);
        Assert.Equal(120, _store.Get(2, _fileId)!.PositionS);
    }

    [Fact]
    public void SaveIfNewer_UnknownFile_ThrowsArgumentException() =>
        Assert.Throws<ArgumentException>(() => _store.SaveIfNewer(Owner, 99999, new ProgressEntry(1, 2, null, _clock.GetUtcNow())));

    [Fact]
    public void WatchedEpisodeIds_ListsEpisodesOfWatchedFilesOnly()
    {
        using (var connection = _db.Open())
        {
            connection.Execute("INSERT INTO titles(kind, name) VALUES ('show', 'Show')");
            connection.Execute("INSERT INTO episodes(title_id, season, number) VALUES (1, 1, 1), (1, 1, 2), (1, 1, 3)");
            connection.Execute("INSERT INTO file_episodes(file_id, episode_id) VALUES (@f, 1), (@f, 2)", new { f = _fileId });
        }

        _store.Save(Owner, _fileId, 100, 3000);
        Assert.Empty(_store.WatchedEpisodeIds(Owner));

        _store.SetWatched(Owner, _fileId, true);
        Assert.Equal([1, 2], _store.WatchedEpisodeIds(Owner));
    }

    [Fact]
    public void SaveIfNewer_DelayedReportAfterResetProgress_IsRejected_AndNewerReportWins()
    {
        var t0 = _clock.GetUtcNow();
        _store.Save(Owner, _fileId, 600, 3000);

        _clock.Advance(TimeSpan.FromHours(3));
        _store.ResetProgress(Owner, _fileId);

        // A queued report made 1 hour before the reset must not resurrect progress. Only its length is newer than the
        // one known, and it is the same.
        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(2850, 3000, true, t0.AddHours(2))));
        var afterStale = _store.Get(Owner, _fileId)!;
        Assert.Equal(0, afterStale.PositionS);
        Assert.False(afterStale.Watched);
        Assert.Equal(t0.UtcDateTime, afterStale.LastPlayed);

        // A report made after the reset is accepted.
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(900, 3000, false, _clock.GetUtcNow())));
        Assert.Equal(900, _store.Get(Owner, _fileId)!.PositionS);
    }

    // A mark says nothing of the place, so a report older than the mark but newer than the place moves the place and
    // leaves the flag. A reset states both.
    [Fact]
    public void SaveIfNewer_DelayedReport_AfterAMark_MovesOnlyThePlace_AndAfterResetTitles_NeitherPlaceNorFlag()
    {
        int titleId;
        using (var connection = _db.Open())
        {
            titleId = connection.ExecuteScalar<int>("INSERT INTO titles(kind, name) VALUES ('movie', 'Heat') RETURNING id");
            connection.Execute("INSERT INTO file_titles(file_id, title_id, source, confidence) VALUES (@f, @t, 'user', 1.0)", new { f = _fileId, t = titleId });
        }

        var t0 = _clock.GetUtcNow();
        _store.Save(Owner, _fileId, 600, 3000);

        _clock.Advance(TimeSpan.FromHours(2));
        _store.SetWatched(Owner, _fileId, true);
        Assert.True(_store.SaveIfNewer(Owner, _fileId, new ProgressEntry(1200, 3000, false, t0.AddHours(1))));
        Assert.Equal(new Progress(_fileId, 1200, 3000, true, t0.AddHours(1).UtcDateTime), _store.Get(Owner, _fileId));

        _clock.Advance(TimeSpan.FromHours(2));
        _store.ResetTitles(Owner, [titleId]);
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(2800, 3000, true, t0.AddHours(3)));
        Assert.Equal(new Progress(_fileId, 0, 3000, false, t0.AddHours(1).UtcDateTime), _store.Get(Owner, _fileId));
    }

    [Fact]
    public void SetWatchedIfNewer_OrdersAgainstLaterResetAndEarlierPlay()
    {
        var t0 = _clock.GetUtcNow();
        _store.Save(Owner, _fileId, 600, 3000);

        _clock.Advance(TimeSpan.FromHours(2));
        _store.ResetProgress(Owner, _fileId);

        // Queued watched-only mark from before the reset is rejected.
        Assert.False(_store.SetWatchedIfNewer(Owner, _fileId, true, t0.AddHours(1)));
        Assert.False(_store.Get(Owner, _fileId)!.Watched);

        // Queued watched-only mark from after the reset is accepted.
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(_store.SetWatchedIfNewer(Owner, _fileId, true, _clock.GetUtcNow()));
        Assert.True(_store.Get(Owner, _fileId)!.Watched);

        // Queued unwatched mark from before the watched mark is rejected.
        Assert.False(_store.SetWatchedIfNewer(Owner, _fileId, false, t0.AddHours(2)));
        Assert.True(_store.Get(Owner, _fileId)!.Watched);
    }
}
