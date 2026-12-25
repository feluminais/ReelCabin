using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class SeasonsBackfillTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-seasons-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly ActivityHub _hub;
    private readonly TitleStore _titles;
    private readonly MetadataCache _cache;
    private readonly SeasonsBackfill _backfill;

    public SeasonsBackfillTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _hub = new ActivityHub(_clock);
        _titles = new TitleStore(db, _clock);
        _cache = new MetadataCache(_tmdb, new MetadataCacheStore(db, _clock),
            (id, kind) => _titles.ByTmdb(id, kind) is not null, () => RatingSource.Tmdb, time: _clock);
        _backfill = new SeasonsBackfill(_cache, _titles, _hub);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TitleDetails Show(int id, params int[] seasons) =>
        new(id, TitleKind.Show, $"Show {id}", 2019, 2025, null, 8, null, 45, seasons, Ongoing: false);

    private static SeasonDetails Season(int season, int episodes) =>
        new(season, Enumerable.Range(1, episodes).Select(n => new EpisodeDetails(season, n, $"S{season}E{n}", 45, null)).ToList());

    // A library show as a scan leaves it: its details stored, and only the seasons its files are in.
    private async Task<int> LibraryShowAsync(TitleDetails show, params SeasonDetails[] held)
    {
        _tmdb.OnTitle(show);
        var id = _titles.Upsert(show);
        await _cache.GetTitleAsync(show.TmdbId, TitleKind.Show, Ct);
        foreach (var season in held)
        {
            _tmdb.OnSeason(show.TmdbId, season);
            _titles.UpsertEpisodes(id, await _cache.GetSeasonAsync(show.TmdbId, season.Season, Ct));
        }

        _tmdb.TitleFetches.Clear();
        _tmdb.SeasonFetches.Clear();
        return id;
    }

    [Fact]
    public async Task AShowWithFilesOfOneSeason_GetsTheOtherRegularSeasons_WithoutFetchingTheTitle()
    {
        var id = await LibraryShowAsync(Show(1, 0, 1, 2, 3), Season(1, 6));
        _tmdb.OnSeason(1, Season(0, 2)).OnSeason(1, Season(2, 6)).OnSeason(1, Season(3, 8));

        var done = await _backfill.RunAsync(Ct);

        Assert.Equal(1, done);
        Assert.Equal([1, 2, 3], _titles.StoredSeasons(id));
        Assert.Equal(8, _titles.GetSeason(id, 3)!.Episodes.Count);
        Assert.Equal([(1, 2), (1, 3)], _tmdb.SeasonFetches);
        Assert.Empty(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task ASeasonKnownOnlyByItsFilesNumbers_GetsItsList_OnceASourceHasOne()
    {
        var id = await LibraryShowAsync(Show(5, 1));
        _titles.StoreSeason(id, new SeasonDetails(1, []) { From = TitleSource.Wikidata }, [new EpisodeDetails(1, 2, "", null, null)]);
        _tmdb.OnSeason(5, Season(1, 3));

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        Assert.Equal(["S1E1", "S1E2", "S1E3"], _titles.GetSeason(id, 1)!.Episodes.Select(e => e.Name));
    }

    [Fact]
    public async Task AShowThatHasEverySeason_IsLeftAlone()
    {
        await LibraryShowAsync(Show(2, 1, 2), Season(1, 3), Season(2, 3));

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Empty(_tmdb.SeasonFetches);
    }

    [Fact]
    public async Task ASecondRun_AsksForNothing_EvenForASeasonWithNoEpisodesYet()
    {
        var id = await LibraryShowAsync(Show(3, 1, 2, 3), Season(1, 3));
        _tmdb.OnSeason(3, Season(2, 3)).OnSeason(3, Season(3, 0));
        await _backfill.RunAsync(Ct);
        _tmdb.SeasonFetches.Clear();

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Empty(_tmdb.SeasonFetches);
        Assert.Equal([1, 2], _titles.StoredSeasons(id));
    }

    [Fact]
    public async Task ASeasonTheSourceRejects_IsLogged_AndTheRestAreStored()
    {
        var id = await LibraryShowAsync(Show(4, 1, 2, 3), Season(1, 3));
        _tmdb.OnSeason(4, Season(3, 3)); // season 2 answers 404

        await _backfill.RunAsync(Ct);

        Assert.Equal([1, 3], _titles.StoredSeasons(id));
        Assert.Contains(_hub.Recent, e => e.Message == "Couldn't load season 2 of Show 4.");
    }

    [Fact]
    public async Task WhenTheSourceCannotBeAsked_TheRunStops_AndTheNextOneCarriesOn()
    {
        var first = await LibraryShowAsync(Show(5, 1, 2), Season(1, 3));
        var second = await LibraryShowAsync(Show(6, 1, 2), Season(1, 3));
        _tmdb.OnSeason(5, Season(2, 3)).OnSeason(6, Season(2, 3));
        _tmdb.Unavailable = UnavailableReason.Offline;

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Equal([1], _titles.StoredSeasons(first));

        _tmdb.Unavailable = null;
        Assert.Equal(2, await _backfill.RunAsync(Ct));
        Assert.Equal([1, 2], _titles.StoredSeasons(second));
    }

    // Hundreds of shows would each ask a service that is down, on every start and after every scan.
    [Fact]
    public async Task ThreeErrorsInARow_EndTheRun_AndTheNextOneGoesOnBehindThem()
    {
        var shows = new List<int>();
        for (var show = 21; show <= 25; show++) shows.Add(await LibraryShowAsync(Show(show, 1, 2), Season(1, 3)));
        for (var show = 21; show <= 25; show++) _tmdb.FailingSeasons.Add((show, 2));

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Equal([(21, 2), (22, 2), (23, 2)], _tmdb.SeasonFetches);

        _tmdb.FailingSeasons.Clear();
        for (var show = 21; show <= 25; show++) _tmdb.OnSeason(show, Season(2, 3));
        Assert.Equal(2, await _backfill.RunAsync(Ct));
        Assert.Equal([(24, 2), (25, 2)], _tmdb.SeasonFetches.Skip(3));

        // Opening the show asks for it whatever happened before.
        Assert.True(await _backfill.FillAsync(shows[0], 21, Ct));
    }

    [Fact]
    public async Task SeasonsTheSourceDoesNotHave_NeverEndTheRun_AndAreAskedForOnce()
    {
        for (var show = 31; show <= 34; show++) await LibraryShowAsync(Show(show, 1, 2), Season(1, 3)); // season 2 answers 404
        var last = await LibraryShowAsync(Show(35, 1, 2), Season(1, 3));
        _tmdb.OnSeason(35, Season(2, 3));

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        await _backfill.RunAsync(Ct);

        Assert.Equal([1, 2], _titles.StoredSeasons(last));
        Assert.Equal(5, _tmdb.SeasonFetches.Count);
    }

    [Fact]
    public async Task WhenTheRequestLimitStopsARun_ItRunsAgainOnceTheLimitFrees()
    {
        var held = new HeldClock { Now = _clock.GetUtcNow() };
        using var backfill = new SeasonsBackfill(_cache, _titles, _hub, held);
        var id = await LibraryShowAsync(Show(7, 1, 2), Season(1, 3));
        _tmdb.OnSeason(7, Season(2, 3));
        _tmdb.Unavailable = UnavailableReason.RateLimited;
        _tmdb.RetryAt = held.Now.AddMinutes(20);

        Assert.Equal(0, await backfill.RunAsync(Ct));
        var (due, fire) = Assert.Single(held.Timers);
        Assert.InRange(due, TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(21));

        _tmdb.Unavailable = null;
        var stored = new TaskCompletionSource();
        backfill.Stored += () => stored.TrySetResult();
        fire();
        await stored.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal([1, 2], _titles.StoredSeasons(id));
    }

    [Fact]
    public async Task WhenTheAppIsOffline_TheRunWaitsForTheNextOne_WithoutATimer()
    {
        var held = new HeldClock { Now = _clock.GetUtcNow() };
        using var backfill = new SeasonsBackfill(_cache, _titles, _hub, held);
        await LibraryShowAsync(Show(8, 1, 2), Season(1, 3));
        _tmdb.Unavailable = UnavailableReason.Offline;

        Assert.Equal(0, await backfill.RunAsync(Ct));
        Assert.Empty(held.Timers);
    }

    [Fact]
    public async Task FillingOneShow_StoresItsMissingSeasons_AndLeavesTheOthers()
    {
        var opened = await LibraryShowAsync(Show(9, 1, 2, 3), Season(1, 3));
        var other = await LibraryShowAsync(Show(10, 1, 2), Season(1, 3));
        _tmdb.OnSeason(9, Season(2, 3)).OnSeason(9, Season(3, 4)).OnSeason(10, Season(2, 3));

        Assert.True(await _backfill.FillAsync(opened, 9, Ct));

        Assert.Equal([1, 2, 3], _titles.StoredSeasons(opened));
        Assert.Equal([1], _titles.StoredSeasons(other));
        Assert.Equal([(9, 2), (9, 3)], _tmdb.SeasonFetches);
    }

    [Fact]
    public async Task FillingOneShow_WhenTheSourceCannotBeAsked_StoresNothing_AndThrowsNothing()
    {
        var id = await LibraryShowAsync(Show(11, 1, 2), Season(1, 3));
        _tmdb.Unavailable = UnavailableReason.RateLimited;

        Assert.False(await _backfill.FillAsync(id, 11, Ct));
        Assert.Equal([1], _titles.StoredSeasons(id));
    }

    [Fact]
    public async Task ASeasonTheSourceKeepsRejecting_IsLoggedOnce()
    {
        var id = await LibraryShowAsync(Show(12, 1, 2), Season(1, 3)); // season 2 answers 404

        await _backfill.FillAsync(id, 12, Ct);
        await _backfill.FillAsync(id, 12, Ct);

        Assert.Single(_hub.Recent, e => e.Message == "Couldn't load season 2 of Show 12.");
    }

    /// <summary>A clock whose timers never fire by themselves. A test fires them.</summary>
    private sealed class HeldClock : TimeProvider
    {
        public List<(TimeSpan Due, Action Fire)> Timers { get; } = [];

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timers.Add((dueTime, () => callback(state)));
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
