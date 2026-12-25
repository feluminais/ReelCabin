using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using ReelCabin.Tests;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>TMDB lets an app keep what it answered for six months.</summary>
public sealed class MetadataRenewalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-renewal-" + Guid.NewGuid().ToString("N"));
    private readonly SteppedClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _imdb = new();
    private readonly TitleStore _titles;
    private readonly MetadataCacheStore _store;
    private readonly MetadataRenewal _renewal;
    private bool _tmdbKey = true;

    public MetadataRenewalTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(db, _clock);
        _store = new MetadataCacheStore(db, _clock);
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
}
