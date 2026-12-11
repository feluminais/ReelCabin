using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Storage;

/// <summary>
/// How one episode's progress settles when several devices report it, the flows people actually go through. The PC
/// that holds the library writes at its own clock. The phone and other PCs send reports dated when they were made,
/// which arrive late after a time offline. Each flow is checked in both arrival orders where the order is in question.
/// </summary>
public sealed class ProgressMergeFlowTests : IDisposable
{
    private const int Owner = LibraryDatabase.OwnerId;
    private const double Length = 3000;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly FakeClock _clock = new();
    private readonly ProgressStore _store;
    private readonly int _fileId;
    private readonly int _episodeId;
    private readonly int _film;
    private readonly int _filmA;
    private readonly int _filmB;

    public ProgressMergeFlowTests()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new ProgressStore(_db, _clock);
        using var connection = _db.Open();
        connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        var show = connection.ExecuteScalar<int>("INSERT INTO titles(tmdb_id, kind, name) VALUES (70523, 'show', 'Dark') RETURNING id");
        _episodeId = connection.ExecuteScalar<int>("INSERT INTO episodes(title_id, season, number) VALUES (@show, 1, 1) RETURNING id", new { show });
        _fileId = AddFile(connection, "a.mkv", show);
        connection.Execute("INSERT INTO file_episodes(file_id, episode_id, part) VALUES (@_fileId, @_episodeId, NULL)", new { _fileId, _episodeId });

        // A film kept in two versions.
        _film = connection.ExecuteScalar<int>(
            "INSERT INTO titles(tmdb_id, kind, name) VALUES (949, 'movie', 'Heat') RETURNING id");
        _filmA = AddFile(connection, "Heat.mkv", _film);
        _filmB = AddFile(connection, "Heat.2160p.mkv", _film);
    }

    private static int AddFile(SqliteConnection connection, string name, int titleId)
    {
        var id = connection.ExecuteScalar<int>(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (1, @name, 1, 1, '2026-01-01', 0, '{}', 'matched') RETURNING id", new { name });
        connection.Execute(
            "INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@id, @titleId, 1, 'auto')",
            new { id, titleId });
        return id;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private DateTimeOffset Now => _clock.GetUtcNow();

    private void Later(int minutes) => _clock.Advance(TimeSpan.FromMinutes(minutes));

    private bool Position(double positionS, DateTimeOffset at, bool? watched = null, double durationS = Length) =>
        _store.SaveIfNewer(Owner, _fileId, new ProgressEntry(positionS, durationS, watched, at));

    private bool Mark(bool watched, DateTimeOffset at) => _store.SetWatchedIfNewer(Owner, _fileId, watched, at);

    private (double PositionS, bool Watched, bool EpisodeMarked) Shown()
    {
        var saved = _store.Get(Owner, _fileId)!;
        return (saved.PositionS, saved.Watched, _store.WatchedEpisodeIds(Owner).Contains(_episodeId));
    }

    // (a) Watched on the PC. The phone, offline, unwatches it. Another device plays it before the phone is back. The
    // unwatch is the newest word on watched, so it stands, and the place is the newest play's.
    [Fact]
    public void FlowA_UnwatchMadeOffline_ThenAPlayElsewhere_ArrivesLast_TheEpisodeEndsUnwatched()
    {
        _store.SetWatched(Owner, _fileId, true);
        Later(10);
        var unwatchedOnPhone = Now;
        Later(10);
        Assert.True(Position(300, Now));
        Assert.True(Mark(false, unwatchedOnPhone));

        Assert.Equal((300, false, false), Shown());
    }

    // (a) through a position report: the phone had a place waiting with its unwatch, so both travel together.
    [Fact]
    public void FlowA_UnwatchWithAPlace_ThenAPlayElsewhere_ArrivesLast_TheFlagIsTaken_AndTheNewerPlaceStays()
    {
        _store.SetWatched(Owner, _fileId, true);
        Later(10);
        var unwatchedOnPhone = Now;
        Later(10);
        Assert.True(Position(300, Now));
        Assert.True(Position(1500, unwatchedOnPhone, watched: false));

        Assert.Equal((300, false, false), Shown());
    }

    // (b) The phone, offline, marks the episode watched. A position from another device made later arrives first. The
    // mark is the newest word on watched.
    [Fact]
    public void FlowB_MarkMadeOffline_APlayElsewhereArrivesFirst_TheEpisodeEndsWatched()
    {
        Assert.True(Position(600, Now));
        Later(10);
        var markedOnPhone = Now;
        Later(10);
        Assert.True(Position(900, Now));
        Assert.True(Mark(true, markedOnPhone));

        Assert.Equal((900, true, true), Shown());
    }

    // (c') Finished on one device. Another keeps playing it after that and reports later: its place is newer, and it
    // says nothing of watched, so the episode stays watched in either arrival order.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlowCPrime_FinishedOnOneDevice_APlayAfterwardOnAnother_StaysWatched(bool laterArrivesFirst)
    {
        var finished = Now;
        Later(10);
        var playedOn = Now;
        if (laterArrivesFirst) Position(1000, playedOn);
        Position(2900, finished, watched: true);
        if (!laterArrivesFirst) Position(1000, playedOn);

        Assert.Equal((1000, true, true), Shown());
    }

    // (g) A player that doesn't know the length yet sends 0. The length from an older report stays, in either order.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlowG_UnknownLength_KeepsTheKnownOne_InEitherOrder(bool unknownArrivesFirst)
    {
        var known = Now;
        Later(10);
        var unknown = Now;
        if (unknownArrivesFirst) Position(700, unknown, durationS: 0);
        Position(600, known);
        if (!unknownArrivesFirst) Position(700, unknown, durationS: 0);

        Assert.Equal(new Progress(_fileId, 700, Length, false, unknown.UtcDateTime), _store.Get(Owner, _fileId));
    }

    // (i) The phone marks it watched offline, then it is played on the PC that holds the library before the phone is
    // back. A play on that PC says nothing of watched, so the mark still lands.
    [Fact]
    public void FlowI_MarkMadeOffline_ThenAPlayOnThePcItself_TheMarkStillLands()
    {
        _store.Save(Owner, _fileId, 600, Length);
        Later(10);
        var markedOnPhone = Now;
        Later(10);
        _store.Save(Owner, _fileId, 900, Length);
        Assert.True(Mark(true, markedOnPhone));

        Assert.Equal((900, true, true), Shown());
    }

    // (i) The same with an unwatch: watched on the PC, unwatched on the phone offline, then played again on the PC from
    // the start (a watched file starts at 0) before the phone is back.
    [Fact]
    public void FlowI_UnwatchMadeOffline_ThenARewatchOnThePcItself_TheUnwatchStillLands()
    {
        _store.SetWatched(Owner, _fileId, true);
        Later(10);
        var unwatchedOnPhone = Now;
        Later(10);
        _store.Save(Owner, _fileId, 400, Length);
        Assert.True(Mark(false, unwatchedOnPhone));

        Assert.Equal((400, false, false), Shown());
    }

    private bool FilmWatched()
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM title_watched WHERE user_id = @Owner AND title_id = @_film)",
            new { Owner, _film });
    }

    /// <summary>Whether each version of the film and the film itself show as watched.</summary>
    private (bool A, bool B, bool Film) FilmShown() =>
        (_store.Get(Owner, _filmA)?.Watched ?? false, _store.Get(Owner, _filmB)?.Watched ?? false, FilmWatched());

    // (j) A film in two versions. The phone, offline, finishes it through one version. The film is then unmarked on the
    // PC through the other. The phone's report arrives after that: the unmark is the newest word on the film, so the
    // late report loses on the other version as it would on the version unmarked.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FlowJ_WatchedOfflineThroughOneVersion_UnmarkedThroughTheOther_TheLateReportLoses(
        bool withAPlace, bool otherVersionWatchedBefore)
    {
        _store.SetWatched(Owner, otherVersionWatchedBefore ? [_filmA, _filmB] : [_filmA], true);
        Later(60);
        var watchedOnPhone = Now;
        Later(60);
        _store.SetWatched(Owner, _filmA, false);
        Later(60);
        if (withAPlace) _store.SaveIfNewer(Owner, _filmB, new ProgressEntry(Length, Length, true, watchedOnPhone));
        else _store.SetWatchedIfNewer(Owner, _filmB, true, watchedOnPhone);

        Assert.False(FilmWatched());
        Assert.False(_store.Get(Owner, _filmB)?.Watched ?? false);
    }

    // (j) the other way round: the phone, offline, unmarks the film through one version. It is then watched on the PC
    // through the other. The phone's unmark arrives after that: the watch is the newest word, so the film stays
    // watched through that version, as when the unmark had arrived in time.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FlowJ_UnmarkedOfflineThroughOneVersion_WatchedThroughTheOther_TheLateUnmarkLosesThere(
        bool withAPlace, bool otherVersionPlayedBefore)
    {
        _store.SetWatched(Owner, _filmA, true);
        if (otherVersionPlayedBefore) _store.Save(Owner, _filmB, 600, Length);
        Later(60);
        var unwatchedOnPhone = Now;
        Later(60);
        _store.SetWatched(Owner, _filmB, true);
        Later(60);
        if (withAPlace) _store.SaveIfNewer(Owner, _filmA, new ProgressEntry(0, Length, false, unwatchedOnPhone));
        else _store.SetWatchedIfNewer(Owner, _filmA, false, unwatchedOnPhone);

        Assert.Equal((false, true, true), FilmShown());
    }

    // An unmark through one version that loses there, the version being watched again since, still reaches the other
    // version, which it would have unmarked had it arrived in time.
    // It counts as stored, so the devices hear of the change.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlowJ_AnUnmarkThatLosesOnItsOwnVersion_StillUnmarksAnOlderWatchOfTheOther(bool withAPlace)
    {
        _store.SetWatched(Owner, [_filmA, _filmB], true);
        Later(60);
        var unwatchedOnPhone = Now;
        Later(60);
        _store.SetWatched(Owner, _filmA, true);
        _store.Save(Owner, _filmA, 900, Length);
        Later(60);
        var stored = withAPlace
            ? _store.SaveIfNewer(Owner, _filmA, new ProgressEntry(0, Length, false, unwatchedOnPhone))
            : _store.SetWatchedIfNewer(Owner, _filmA, false, unwatchedOnPhone);

        Assert.True(stored);
        Assert.Equal((true, false, true), FilmShown());
    }

    // A report older than everything stored writes nothing and counts as not stored, so stale reports wake no device.
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void AReportOlderOnEveryField_WritesNothing_AndIsNotStored(bool? watched)
    {
        var old = Now;
        Later(60);
        _store.SetWatched(Owner, [_filmA, _filmB], false);
        if (watched != true) _store.SetWatched(Owner, [_filmA, _filmB], true);
        _store.Save(Owner, _filmA, 900, Length);
        _store.Save(Owner, _filmB, 900, Length);
        var before = Rows();
        Later(60);

        Assert.False(_store.SaveIfNewer(Owner, _filmA, new ProgressEntry(100, Length, watched, old)));
        if (watched is { } flag) Assert.False(_store.SetWatchedIfNewer(Owner, _filmA, flag, old));
        Assert.Equal(before, Rows());
    }

    // Every column of every row of the account, the times included, and the marks.
    private string Rows()
    {
        using var connection = _db.Open();
        var rows = connection.Query("SELECT * FROM progress WHERE user_id = @Owner ORDER BY file_id", new { Owner })
            .Select(r => string.Join(", ", ((IDictionary<string, object?>)r).Select(c => $"{c.Key} = {c.Value}")));
        var marks = connection.Query<string>(
            "SELECT title_id || ' ' || watched_at || ' ' || COALESCE(via_file_id, '') FROM title_watched " +
            "WHERE user_id = @Owner",
            new { Owner });
        return string.Join(" | ", rows.Concat(marks));
    }

    // An unwatch newer than a finished place sends it back to 0, so the next play starts over, whichever comes first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unwatch_NewerThanAFinishedPlace_StartsItOver_InEitherOrder(bool unwatchArrivesFirst)
    {
        var finishedAt = Now;
        Later(10);
        var unwatched = Now;
        if (unwatchArrivesFirst) Mark(false, unwatched);
        Position(2900, finishedAt, watched: true);
        if (!unwatchArrivesFirst) Mark(false, unwatched);

        Assert.Equal((0, false, false), Shown());
        Assert.Equal(0, _store.ResumeS(Owner, _fileId));
    }

    // The place left mid-episode is stored, an unwatch from later arrives (nothing to start over), then a finished
    // place from before the unwatch. In time order the unwatch came after the finish and starts it over, so here too.
    [Fact]
    public void Unwatch_ArrivedBeforeAnOlderFinishedPlace_StillStartsItOver()
    {
        var midway = Now;
        Later(10);
        var finishedAt = Now;
        Later(10);
        var unwatched = Now;
        Position(600, midway);
        Mark(false, unwatched);
        Position(2900, finishedAt);

        Assert.Equal((0, false, false), Shown());
    }

    // A later unwatch can't start over a place from after it.
    [Fact]
    public void Unwatch_OlderThanTheFinishedPlace_KeepsIt()
    {
        var unwatched = Now;
        Later(10);
        var finishedAt = Now;
        Position(2900, finishedAt);
        Mark(false, unwatched);

        Assert.Equal((2900, false, false), Shown());
    }

    // A report's own unwatch is as old as its own place, which its device already started over if it was finished. A
    // second, older unwatch that arrives later doesn't start it over either.
    [Fact]
    public void Unwatch_InAReportWithItsOwnPlace_LeavesThatPlace_EvenWhenAnOlderUnwatchArrivesLater()
    {
        var older = Now;
        Later(10);
        Position(2900, Now, watched: false);
        Mark(false, older);

        Assert.Equal((2900, false, false), Shown());
    }

    // Ties: an unwatch and a place of the same time settle by arrival, the later one winning, as two reports do.
    [Theory]
    [InlineData(false, 0.0)]
    [InlineData(true, 2900.0)]
    public void Unwatch_AtTheSameTimeAsAFinishedPlace_TheLaterArrivalWins(bool unwatchArrivesFirst, double expectedS)
    {
        var at = Now;
        if (unwatchArrivesFirst) Mark(false, at);
        Position(2900, at);
        if (!unwatchArrivesFirst) Mark(false, at);

        Assert.Equal(expectedS, _store.Get(Owner, _fileId)!.PositionS);
    }

    // Ties on the flag: two marks of the same time settle by arrival.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Marks_AtTheSameTime_TheLaterArrivalWins(bool last)
    {
        var at = Now;
        Mark(!last, at);
        Mark(last, at);

        Assert.Equal(last, _store.Get(Owner, _fileId)!.Watched);
    }

    // A file only marked, never played, counts as last played at its earliest mark, as marks in time order leave it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarksOnly_LastPlayed_IsTheEarliestMark_InEitherOrder(bool laterArrivesFirst)
    {
        var first = Now;
        Later(10);
        var second = Now;
        Mark(true, laterArrivesFirst ? second : first);
        Mark(true, laterArrivesFirst ? first : second);

        Assert.Equal(first.UtcDateTime, _store.Get(Owner, _fileId)!.LastPlayed);
    }

    // The case the store documents as order-dependent: played to 50 min with no length known, unwatched later, and two
    // older reports that give the length as 52 min and, later, 100 min. Arriving 52 first, the place counts as finished
    // for a moment and goes back to 0. Arriving 100 first, 52 is older than the length stored and is not taken.
    [Theory]
    [InlineData(true, 0.0)]
    [InlineData(false, 3000.0)]
    public void Documented_UnknownLength_UnwatchedLater_OlderLengthsDisagree_TheArrivalDecides(bool shortFirst, double expectedS)
    {
        var shortLength = Now;
        Later(10);
        var longLength = Now;
        Later(10);
        var played = Now;
        Later(10);
        var unwatched = Now;
        Position(3000, played, durationS: 0);
        Mark(false, unwatched);
        if (shortFirst) Position(10, shortLength, durationS: 3120);
        Position(10, longLength, durationS: 6000);
        if (!shortFirst) Position(10, shortLength, durationS: 3120);

        Assert.Equal(new Progress(_fileId, expectedS, 6000, false, played.UtcDateTime), _store.Get(Owner, _fileId));
    }
}
