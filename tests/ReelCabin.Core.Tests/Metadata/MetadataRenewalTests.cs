using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using ReelCabin.Tests;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>TMDB lets an app keep what it answered for six months. A show that still runs changes sooner than that.</summary>
public sealed class MetadataRenewalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-renewal-" + Guid.NewGuid().ToString("N"));
    private readonly SteppedClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _imdb = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly MetadataCacheStore _store;
    private readonly MetadataRenewal _renewal;
    private bool _tmdbKey = true;

    public MetadataRenewalTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _store = new MetadataCacheStore(_db, _clock);
        var cache = new MetadataCache(_tmdb, _store, (id, kind) => _titles.ByTmdb(id, kind) is not null, () => RatingSource.Tmdb, _imdb, _clock, () => true);
        _renewal = new MetadataRenewal(cache, _store, _titles, () => _tmdbKey, new ActivityHub(_clock), _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset DaysAgo(int days) => _clock.GetUtcNow().AddDays(-days);

    private static TitleDetails Movie(int id, string name = "Old name") =>
        new(id, TitleKind.Movie, name, 2000, null, "Text.", 7, "/p.jpg", 100, [], ImdbId: $"tt{id}", From: TitleSource.Tmdb);

    // A kept movie read from TMDB this long ago, which TMDB now has under another name.
    private void Stored(int id, int days, TitleDetails? stored = null)
    {
        _titles.Upsert(stored ?? Movie(id));
        _store.PutTitle(CacheScope.Library, (stored ?? Movie(id)) with { ImdbRating = 8.1, ImdbVotes = 10 }, DaysAgo(days), DaysAgo(days));
        _tmdb.OnTitle(Movie(id, "New name"));
    }

    private CachedTitle Cached(int id) => _store.GetTitle(CacheScope.Library, id, TitleKind.Movie)!;

    [Fact]
    public async Task ATitleFiveMonthsOld_IsReadAgain_AndANewerOneIsNot()
    {
        Stored(1, days: 151);
        Stored(2, days: 149);

        Assert.Equal(1, await _renewal.RunAsync(Ct));
        Assert.Equal(0, await _renewal.RunAsync(Ct));

        Assert.Equal([(1, TitleKind.Movie)], _tmdb.TitleFetches);
        Assert.Equal(("New name", _clock.GetUtcNow()), (Cached(1).Details.Name, Cached(1).FetchedAt));
        Assert.Equal("New name", _titles.ByTmdb(1, TitleKind.Movie)!.Name);
    }

    // With an OMDb key each rating is a request, and OMDb gives a thousand a day.
    [Fact]
    public async Task TheImdbRatingsItHas_AreKept_WithoutAskingForThem()
    {
        Stored(1, days: 200);
        await AddShowAsync(2, seasonDays: 200);

        await _renewal.RunAsync(Ct);

        Assert.Equal((8.1, 10), (Cached(1).Details.ImdbRating, Cached(1).Details.ImdbVotes));
        Assert.Equal(9.0, _store.GetSeason(CacheScope.Library, 2, 1)!.Details.Episodes[0].ImdbRating);
        Assert.Empty(_imdb.TitleAttempts);
        Assert.Empty(_imdb.SeasonAttempts);
    }

    // The daily check of a show that still runs reads the title and its newest season. The others stay as they were.
    [Fact]
    public async Task AnOldSeason_IsReadAgain_WhenItsShowIsNot()
    {
        var id = await AddShowAsync(2, seasonDays: 200);

        Assert.Equal(1, await _renewal.RunAsync(Ct));

        Assert.Empty(_tmdb.TitleFetches);
        Assert.Equal([(2, 1)], _tmdb.SeasonFetches);
        Assert.Equal("New episode name", _titles.GetSeason(id, 1)!.Episodes[0].Name);
    }

    private Task<int> AddShowAsync(int id, int seasonDays)
    {
        var show = new TitleDetails(id, TitleKind.Show, "Show", 2019, null, null, 8, null, 45, [1], ImdbId: $"tt{id}", From: TitleSource.Tmdb);
        var season = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Old episode name", 45, null) { ImdbRating = 9.0 }]) { From = TitleSource.Tmdb };
        var titleId = _titles.Upsert(show);
        _titles.UpsertEpisodes(titleId, season);
        _store.PutTitle(CacheScope.Library, show, DaysAgo(1), DaysAgo(1));
        _store.PutSeason(CacheScope.Library, id, season, DaysAgo(seasonDays), DaysAgo(seasonDays));
        _tmdb.OnTitle(show).OnSeason(id, new SeasonDetails(1, [new EpisodeDetails(1, 1, "New episode name", 45, null)]) { From = TitleSource.Tmdb });
        return Task.FromResult(titleId);
    }

    // A library imported in one evening gets old in one evening too.
    [Fact]
    public async Task TheOldestGoFirst_AndADayHasALimit()
    {
        for (var id = 1; id <= 100; id++) Stored(id, days: 150 + id);

        Assert.Equal(MetadataRenewal.LeastPerDay, await _renewal.RunAsync(Ct));
        Assert.Equal(100, _tmdb.TitleFetches[0].TmdbId);
        Assert.Equal(0, await _renewal.RunAsync(Ct));

        _clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(MetadataRenewal.LeastPerDay, await _renewal.RunAsync(Ct));
    }

    // Another source would answer in TMDB's place, with less.
    [Fact]
    public async Task WithoutATmdbKey_NothingIsRead()
    {
        _tmdbKey = false;
        Stored(1, days: 200);

        Assert.Equal(0, await _renewal.RunAsync(Ct));
        Assert.Empty(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task ATitleAnotherSourceGave_IsLeftAlone()
    {
        Stored(-1, days: 200, Movie(-1) with { From = TitleSource.Omdb });

        Assert.Equal(0, await _renewal.RunAsync(Ct));
        Assert.Empty(_tmdb.TitleFetches);
    }

    // OMDb's limit can be used up when a title it fills is read again.
    [Fact]
    public async Task ATitleASourceCannotFillNow_StaysAsItWas()
    {
        Stored(1, days: 200);
        _tmdb.OnTitle(Movie(1, "New name") with { Unfilled = new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb) });

        Assert.Equal(0, await _renewal.RunAsync(Ct));
        Assert.Equal("Old name", Cached(1).Details.Name);
    }

    [Fact]
    public async Task ATitleTmdbHasDropped_StaysAsItWas_AndIsAskedForOnce()
    {
        Stored(1, days: 200);
        Stored(2, days: 190);
        _tmdb.FailingTitles[1] = new MetadataUnavailableException(UnavailableReason.NotFound);

        Assert.Equal(1, await _renewal.RunAsync(Ct));
        _tmdb.FailingTitles.Clear();
        Assert.Equal(0, await _renewal.RunAsync(Ct));

        Assert.Equal("Old name", Cached(1).Details.Name);
    }

    [Fact]
    public async Task ThreeErrorsInARow_EndTheRun()
    {
        for (var id = 1; id <= 5; id++)
        {
            Stored(id, days: 200 - id);
            _tmdb.FailingTitles[id] = new MetadataUnavailableException(UnavailableReason.ServerError);
        }

        await _renewal.RunAsync(Ct);
        _tmdb.FailingTitles.Clear();

        Assert.Equal(2, await _renewal.RunAsync(Ct));
    }

    [Fact]
    public async Task WhatNoTitleUsesAnyMore_IsDeleted()
    {
        _store.PutTitle(CacheScope.Library, Movie(9), DaysAgo(200), null);
        _store.PutSeason(CacheScope.Library, 9, new SeasonDetails(1, []), DaysAgo(200), null);
        _store.PutNumbering(9, new ShowNumbering([], []), DaysAgo(200));
        _store.PutTitle(CacheScope.Library, Movie(8), DaysAgo(100), null);

        await _renewal.RunAsync(Ct);

        Assert.Null(_store.GetTitle(CacheScope.Library, 9, TitleKind.Movie));
        Assert.Null(_store.GetSeason(CacheScope.Library, 9, 1));
        Assert.Null(_store.GetNumbering(9));
        Assert.NotNull(_store.GetTitle(CacheScope.Library, 8, TitleKind.Movie));
        Assert.Empty(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task Kept_ItRunsEveryDay_AndSoonerAfterARequestLimit()
    {
        Stored(1, days: 200);
        _tmdb.Unavailable = UnavailableReason.RateLimited;
        _tmdb.RetryAt = _clock.GetUtcNow().AddMinutes(20);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var renewed = 0;
        _renewal.Renewed += () => Interlocked.Increment(ref renewed);

        var keeping = _renewal.KeepAsync(stop.Token);
        await Wait.UntilAsync(() => _clock.Armed.Count == 1, TimeSpan.FromSeconds(10));
        Assert.InRange(_clock.Armed[0], TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(21));

        _tmdb.Unavailable = null;
        _clock.Advance(_clock.Armed[0]);
        await Wait.UntilAsync(() => Volatile.Read(ref renewed) == 1 && _clock.Armed.Count == 1, TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromDays(1), _clock.Armed[0]);

        await stop.CancelAsync();
        await keeping.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // ---- the weekly check of the shows that still run ----

    private static TitleDetails Show(int id, bool ongoing = true, params int[] seasons) =>
        new(id, TitleKind.Show, "Show", 2019, null, null, 8, null, 45, seasons, Ongoing: ongoing, ImdbId: $"tt{id}", From: TitleSource.Tmdb);

    private static SeasonDetails Season(int number, string episode, int airsInDays = -30, double? imdb = null) =>
        new(number, [new EpisodeDetails(number, 1, episode, 45, new DateOnly(2026, 12, 2).AddDays(airsInDays)) { ImdbRating = imdb }]) { From = TitleSource.Tmdb };

    // A show the library has a file of, read with its seasons this long ago.
    private int InLibrary(TitleDetails show, int days, params SeasonDetails[] seasons)
    {
        var id = _titles.Upsert(show);
        using (var connection = _db.Open())
        {
            connection.Execute(
                """
                INSERT OR IGNORE INTO folders(id, path, added_at) VALUES (1, 'X:\Shows', '2026-01-01');
                INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json) VALUES (@id, 1, @id || '.mkv', 1, 1, '2026-01-01', '{}');
                INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@id, @id, 1, 'auto');
                """,
                new { id });
        }

        _store.PutTitle(CacheScope.Library, show with { ImdbRating = 8.1, ImdbVotes = 10 }, DaysAgo(days), DaysAgo(days));
        _tmdb.OnTitle(show);
        foreach (var season in seasons)
        {
            _titles.UpsertEpisodes(id, season);
            _store.PutSeason(CacheScope.Library, show.TmdbId, season, DaysAgo(days), DaysAgo(days));
            _tmdb.OnSeason(show.TmdbId, season);
        }

        return id;
    }

    [Fact]
    public async Task AShowThatRuns_IsCheckedOnceItsCopyIsAWeekOld()
    {
        var id = InLibrary(Show(1, seasons: [1, 2]), days: 8, Season(1, "One"), Season(2, "Two"));
        InLibrary(Show(2, seasons: [1]), days: 6, Season(1, "Read since"));
        InLibrary(Show(3, ongoing: false, 1), days: 100, Season(1, "Finished"));
        _tmdb.OnTitle(Show(1, seasons: [1, 2, 3])).OnSeason(1, Season(2, "Two, renamed")).OnSeason(1, Season(3, "Three", airsInDays: 5));

        Assert.Equal(1, await _renewal.RunAsync(Ct));
        Assert.Equal(0, await _renewal.RunAsync(Ct));

        Assert.Equal([(1, TitleKind.Show)], _tmdb.TitleFetches);
        Assert.Equal([(1, 2), (1, 3)], _tmdb.SeasonFetches);
        Assert.Equal("Two, renamed", _titles.GetSeason(id, 2)!.Episodes[0].Name);
        Assert.Equal(new DateOnly(2026, 12, 7), _titles.GetSeason(id, 3)!.Episodes[0].AirDate);
    }

    [Fact]
    public async Task AShowTheLibraryHasNoFileOf_IsNotChecked()
    {
        _titles.Upsert(Show(1, seasons: [1]));
        _store.PutTitle(CacheScope.Library, Show(1, seasons: [1]), DaysAgo(30), null);
        InLibrary(Show(2, seasons: [1]), days: 30, Season(1, "One"));
        using (var connection = _db.Open()) connection.Execute("UPDATE titles SET archived_at = '2026-12-01' WHERE tmdb_id = 2");

        Assert.Equal(0, await _renewal.RunAsync(Ct));
        Assert.Empty(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task ACheck_KeepsTheImdbRatings_WithoutAskingForThem()
    {
        InLibrary(Show(1, seasons: [1]), days: 8, Season(1, "One", imdb: 9.0));
        _tmdb.OnSeason(1, Season(1, "One"));

        await _renewal.RunAsync(Ct);

        Assert.Equal(8.1, _store.GetTitle(CacheScope.Library, 1, TitleKind.Show)!.Details.ImdbRating);
        Assert.Equal(9.0, _store.GetSeason(CacheScope.Library, 1, 1)!.Details.Episodes[0].ImdbRating);
        Assert.Empty(_imdb.TitleAttempts);
        Assert.Empty(_imdb.SeasonAttempts);
    }

    [Fact]
    public async Task ACheck_KeepsWhatASecondSourceGave_WhenThatOneCannotAnswerNow()
    {
        var awards = new TitleExtras { Awards = "Won 2 Emmys." };
        InLibrary(Show(1, seasons: [1]) with { Extras = awards, From = TitleSource.Tmdb | TitleSource.Omdb }, days: 8, Season(1, "One"));
        _tmdb.OnTitle(Show(1, seasons: [1, 2]) with { Extras = new TitleExtras(), Unfilled = new MetadataProblem(UnavailableReason.KeyRejected, ApiService.Omdb) })
            .OnSeason(1, Season(2, "Two"));

        Assert.Equal(1, await _renewal.RunAsync(Ct));

        var stored = _store.GetTitle(CacheScope.Library, 1, TitleKind.Show)!.Details;
        Assert.Equal(("Won 2 Emmys.", 2), (stored.Extras!.Awards, stored.SeasonNumbers.Count));
    }

    // A library imported in one evening is a week old in one evening too.
    [Fact]
    public async Task TheChecks_AreSpreadOverDays()
    {
        for (var id = 1; id <= 60; id++) InLibrary(Show(id, seasons: [1]), days: 8, Season(1, "One"));

        Assert.Equal(15, await _renewal.RunAsync(Ct));
        Assert.Equal(0, await _renewal.RunAsync(Ct)); // started again the same day

        _clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(15, await _renewal.RunAsync(Ct));
        Assert.Equal(30, _tmdb.TitleFetches.Distinct().Count());
    }

    [Fact]
    public async Task TheChecks_LeaveTheDaysShareOfOldCopiesAsItWas()
    {
        for (var id = 1; id <= 30; id++) InLibrary(Show(id, seasons: [1]), days: 8, Season(1, "One"));
        for (var id = 101; id <= 160; id++) Stored(id, days: 200);

        await _renewal.RunAsync(Ct);

        Assert.Equal(MetadataRenewal.LeastChecksPerDay, _tmdb.TitleFetches.Count(f => f.Kind == TitleKind.Show));
        Assert.Equal(MetadataRenewal.LeastPerDay, _tmdb.TitleFetches.Count(f => f.Kind == TitleKind.Movie));
    }

    [Fact]
    public async Task AShowThatFails_WaitsAWeek_AndTheOthersAreChecked()
    {
        InLibrary(Show(1, seasons: [1]), days: 9, Season(1, "One"));
        InLibrary(Show(2, seasons: [1]), days: 8, Season(1, "One"));
        _tmdb.FailingTitles[1] = new MetadataUnavailableException(UnavailableReason.ServerError);

        Assert.Equal(1, await _renewal.RunAsync(Ct));
        _tmdb.FailingTitles.Clear();
        _tmdb.TitleFetches.Clear();
        Assert.Equal(0, await _renewal.RunAsync(Ct));
        Assert.Empty(_tmdb.TitleFetches);

        _clock.Advance(MetadataRenewal.CheckAfter);
        await _renewal.RunAsync(Ct);
        Assert.Contains((1, TitleKind.Show), _tmdb.TitleFetches);
    }

    // The source is asked about nothing else until its limit frees up.
    [Fact]
    public async Task ARequestLimit_DuringTheChecks_EndsTheWholeRun()
    {
        InLibrary(Show(1, seasons: [1]), days: 8, Season(1, "One"));
        Stored(2, days: 200);
        _tmdb.FailingTitles[1] = new MetadataUnavailableException(UnavailableReason.RateLimited, retryAt: _clock.GetUtcNow().AddMinutes(20));

        Assert.Equal(0, await _renewal.RunAsync(Ct));

        Assert.Empty(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task WithoutATmdbKey_NoShowIsChecked()
    {
        _tmdbKey = false;
        InLibrary(Show(1, seasons: [1]), days: 8, Season(1, "One"));

        Assert.Equal(0, await _renewal.RunAsync(Ct));
        Assert.Empty(_tmdb.TitleFetches);
    }

    // TMDB lists a season as soon as it is announced, often while the one before it is on the air.
    [Fact]
    public async Task WhileTheNewestSeasonHasNotStarted_TheOneBeforeIsReadToo()
    {
        InLibrary(Show(1, seasons: [1, 2, 3]), days: 8, Season(1, "One"), Season(2, "Two"), Season(3, "Three", airsInDays: 90));

        await _renewal.RunAsync(Ct);

        Assert.Equal([(1, 2), (1, 3)], _tmdb.SeasonFetches);
    }
}
