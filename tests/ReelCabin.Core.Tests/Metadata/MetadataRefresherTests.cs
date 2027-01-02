using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class MetadataRefresherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-refresh-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _imdb = new();
    private readonly LibraryDatabase _db;
    private readonly ActivityHub _hub;
    private readonly TitleStore _titles;
    private readonly Connectivity _connectivity;
    private RatingSource _source = RatingSource.Tmdb;
    private volatile bool _networkUp = true;

    public MetadataRefresherTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _hub = new ActivityHub(_clock);
        _titles = new TitleStore(_db, _clock);
        // The delay keeps the retry loop from spinning while the fake clock makes every wait instant.
        _connectivity = new Connectivity(
            async ct =>
            {
                await Task.Delay(5, ct);
                return _networkUp;
            },
            _clock,
            _hub);
    }

    public void Dispose()
    {
        _connectivity.Dispose();
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MetadataCache CacheOver(IMetadataProvider provider) => new(
        provider, new MetadataCacheStore(_db, _clock), (id, kind) => _titles.ByTmdb(id, kind) is not null, () => _source, _imdb, _clock);

    private MetadataRefresher Refresher(IMetadataProvider? provider = null) =>
        new(CacheOver(provider ?? _tmdb), _titles, _connectivity, _hub, _clock);

    private static TitleDetails Film(int id, string name, double rating = 7.0) =>
        new(id, TitleKind.Movie, name, 2001, null, "A film.", rating, "/f.jpg", 120, [], Ongoing: false, ImdbId: $"tt{id}");

    private static TitleDetails Show(int id, string name, bool ongoing, params int[] seasons) =>
        new(id, TitleKind.Show, name, 2010, ongoing ? null : 2020, "A show.", 8.0, "/s.jpg", 45, seasons, Ongoing: ongoing, ImdbId: $"tt{id}");

    private static SeasonDetails Season(int season, params string[] names) =>
        new(season, names.Select((n, i) => new EpisodeDetails(season, i + 1, n, 45, new DateOnly(2020, 1, 1))).ToList());

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>A library show whose details and seasons the cache already holds.</summary>
    private async Task<int> LibraryShowAsync(TitleDetails show, params SeasonDetails[] seasons)
    {
        _tmdb.OnTitle(show);
        foreach (var season in seasons) _tmdb.OnSeason(show.TmdbId, season);
        var id = _titles.Upsert(show);
        var cache = CacheOver(_tmdb);
        await cache.GetTitleAsync(show.TmdbId, TitleKind.Show, Ct);
        foreach (var season in seasons)
        {
            await cache.GetSeasonAsync(show.TmdbId, season.Season, Ct);
            _titles.UpsertEpisodes(id, season);
        }

        _tmdb.TitleFetches.Clear();
        _tmdb.SeasonFetches.Clear();
        return id;
    }

    private async Task GoOfflineAsync()
    {
        _networkUp = false;
        await _connectivity.CheckAsync(Ct);
        Assert.False(_connectivity.IsOnline);
    }

    // ---- Refresh ----

    [Fact]
    public async Task Refresh_UpdatesTheLibraryTitle_AndReturnsUpdatedWithTheDetails()
    {
        var id = _titles.Upsert(Film(10, "Old Name", rating: 6.0));
        _tmdb.OnTitle(Film(10, "New Name", rating: 8.5));

        var outcome = await Refresher().RefreshAsync(10, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.Updated, outcome.State);
        Assert.Equal("New Name", outcome.Details!.Name);
        var row = _titles.Get(id)!;
        Assert.Equal("New Name", row.Name);
        Assert.Equal(8.5, row.Rating);
    }

    [Fact]
    public async Task Refresh_Show_UpdatesStoredSeasonsAndKeepsEpisodeIds()
    {
        var id = await LibraryShowAsync(Show(20, "Show", ongoing: true, 1, 2), Season(1, "Pilot", "Second"));
        var before = _titles.EpisodeIds(id, [(1, 1), (1, 2)]);
        _tmdb.OnSeason(20, Season(1, "Pilot (renamed)", "Second", "Third")).OnSeason(20, Season(2, "No file"));

        await Refresher().RefreshAsync(20, TitleKind.Show, Ct);

        Assert.Equal(["Pilot (renamed)", "Second", "Third"], _titles.GetSeason(id, 1)!.Episodes.Select(e => e.Name));
        Assert.Equal(before, _titles.EpisodeIds(id, [(1, 1), (1, 2)]));
        Assert.Equal(["No file"], _titles.GetSeason(id, 2)!.Episodes.Select(e => e.Name));
    }

    [Fact]
    public async Task Refresh_Show_StoresTheSeasonsItHasNoFilesOf_ButNotTheSpecials()
    {
        var id = await LibraryShowAsync(Show(21, "Show", ongoing: false, 0, 1, 2, 3), Season(1, "Pilot"));
        _tmdb.OnSeason(21, Season(0, "Special")).OnSeason(21, Season(2, "Two")).OnSeason(21, Season(3, "Three"));

        await Refresher().RefreshAsync(21, TitleKind.Show, Ct);

        Assert.Equal([1, 2, 3], _titles.StoredSeasons(id));
    }

    [Fact]
    public async Task Confirm_StoresANewSeason_AsWellAsTheNewestKnownOne()
    {
        var id = await LibraryShowAsync(Show(22, "Show", ongoing: true, 1, 2), Season(1, "Pilot"), Season(2, "Two"));
        _tmdb.OnTitle(Show(22, "Show", ongoing: true, 1, 2, 3)).OnSeason(22, Season(3, "Renewed"));

        await Refresher().ConfirmAsync(22, TitleKind.Show, Ct);

        Assert.Equal([(22, 2), (22, 3)], _tmdb.SeasonFetches);
        Assert.Equal(["Renewed"], _titles.GetSeason(id, 3)!.Episodes.Select(e => e.Name));
    }

    [Fact]
    public async Task Refresh_OfATitleNotInTheLibrary_LeavesTheTitlesTableAlone()
    {
        _tmdb.OnTitle(Film(30, "Searched"));

        var outcome = await Refresher().RefreshAsync(30, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.Updated, outcome.State);
        Assert.Null(_titles.ByTmdb(30, TitleKind.Movie));
    }

    [Fact]
    public async Task Refresh_TwiceWithinAMinute_IsCooldown_UntilTheMinuteIsUp()
    {
        _titles.Upsert(Film(10, "Film"));
        _tmdb.OnTitle(Film(10, "Film"));
        var refresher = Refresher();
        var first = _clock.GetUtcNow();
        await refresher.RefreshAsync(10, TitleKind.Movie, Ct);
        _clock.Advance(TimeSpan.FromSeconds(30));

        var second = await refresher.RefreshAsync(10, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.Cooldown, second.State);
        Assert.Equal(first + TimeSpan.FromMinutes(1), second.RetryAt);
        Assert.Single(_tmdb.TitleFetches);

        _clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(RefreshState.Updated, (await refresher.RefreshAsync(10, TitleKind.Movie, Ct)).State);
    }

    [Fact]
    public async Task TheCooldown_IsPerTitle()
    {
        _tmdb.OnTitle(Film(10, "A")).OnTitle(Film(11, "B"));
        var refresher = Refresher();
        await refresher.RefreshAsync(10, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.Updated, (await refresher.RefreshAsync(11, TitleKind.Movie, Ct)).State);
    }

    [Fact]
    public async Task Refresh_Offline_IsOffline_WithoutAnyRequest_AndDoesNotUseUpTheCooldown()
    {
        _titles.Upsert(Film(10, "Old"));
        _tmdb.OnTitle(Film(10, "New"));
        var refresher = Refresher();
        await GoOfflineAsync();

        var outcome = await refresher.RefreshAsync(10, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.Offline, outcome.State);
        Assert.Empty(_tmdb.TitleFetches);
        Assert.Equal("Old", _titles.ByTmdb(10, TitleKind.Movie)!.Name);

        _networkUp = true;
        await _connectivity.CheckAsync(Ct);
        Assert.Equal(RefreshState.Updated, (await refresher.RefreshAsync(10, TitleKind.Movie, Ct)).State);
    }

    [Fact]
    public async Task ARefreshThatFails_LogsOneLineForTheTitle_GoneAfterARefreshThatWorked()
    {
        _titles.Upsert(Film(10, "Old"));
        var broken = Refresher(new FailingProvider(UnavailableReason.ServerError));

        await broken.RefreshAsync(10, TitleKind.Movie, Ct);
        await broken.RefreshAsync(10, TitleKind.Movie, Ct);

        var line = Assert.Single(_hub.Recent, e => e.Level == ActivityLevel.Warning);
        Assert.Equal("Couldn't refresh Old.", line.Message);
        Assert.NotNull(line.Hint);

        _tmdb.OnTitle(Film(10, "New"));
        await Refresher().RefreshAsync(10, TitleKind.Movie, Ct);
        Assert.DoesNotContain(_hub.Recent, e => e.Level == ActivityLevel.Warning);
    }

    [Fact]
    public async Task Offline_TheRefreshButtonIsLogged_AndOpeningATitleIsNot()
    {
        _titles.Upsert(Film(10, "Old"));
        var refresher = Refresher();
        await GoOfflineAsync();
        var before = _hub.Recent.Count;

        await refresher.ConfirmAsync(10, TitleKind.Movie, Ct);
        Assert.Equal(before, _hub.Recent.Count);

        await refresher.RefreshAsync(10, TitleKind.Movie, Ct);
        Assert.Equal("Couldn't refresh Old.", _hub.Recent[^1].Message);
        Assert.Equal("The app is offline.", _hub.Recent[^1].Hint);
    }

    [Theory]
    [InlineData(UnavailableReason.NoKey, RefreshState.NoKey)]
    [InlineData(UnavailableReason.KeyRejected, RefreshState.KeyRejected)]
    [InlineData(UnavailableReason.ServerError, RefreshState.Failed)]
    public async Task Refresh_MapsWhyTheSourceCouldNotAnswer(UnavailableReason reason, RefreshState expected)
    {
        _titles.Upsert(Film(10, "Old"));

        var outcome = await Refresher(new FailingProvider(reason)).RefreshAsync(10, TitleKind.Movie, Ct);

        Assert.Equal(expected, outcome.State);
        Assert.Equal("Old", _titles.ByTmdb(10, TitleKind.Movie)!.Name);
    }

    [Fact]
    public async Task Refresh_OverTheLimit_IsLimited_WithWhenItFrees_AndKeepsTheOldData()
    {
        _titles.Upsert(Film(10, "Old"));
        var frees = _clock.GetUtcNow() + TimeSpan.FromMinutes(20);

        var outcome = await Refresher(new FailingProvider(UnavailableReason.RateLimited, frees)).RefreshAsync(10, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.Limited, outcome.State);
        Assert.Equal(frees, outcome.RetryAt);
        Assert.Equal("Old", _titles.ByTmdb(10, TitleKind.Movie)!.Name);
    }

    [Fact]
    public async Task Refresh_WhenASeasonFails_KeepsTheOldRows()
    {
        var id = await LibraryShowAsync(Show(31, "Show", ongoing: true, 1), Season(1, "Pilot"));
        _tmdb.OnTitle(Show(31, "Show renamed", ongoing: true, 1));
        _tmdb.OnSeason(31, Season(1, "Pilot")); // the title answers. The season is then taken away
        var provider = new SeasonFailsProvider(_tmdb);

        var outcome = await Refresher(provider).RefreshAsync(31, TitleKind.Show, Ct);

        Assert.Equal(RefreshState.Failed, outcome.State);
        Assert.Equal("Show", _titles.Get(id)!.Name);
    }

    // ---- Daily check and confirm ----

    [Fact]
    public async Task RefreshIfDue_IsNotDueForAFinishedShow_AndUpdatedForAnOngoingOneOverADayOld()
    {
        await LibraryShowAsync(Show(40, "Done", ongoing: false, 1));
        await LibraryShowAsync(Show(41, "Running", ongoing: true, 1));
        _clock.Advance(TimeSpan.FromDays(3));
        var refresher = Refresher();

        Assert.Equal(RefreshState.NotDue, (await refresher.RefreshIfDueAsync(40, TitleKind.Show, Ct)).State);
        Assert.Equal(RefreshState.Updated, (await refresher.RefreshIfDueAsync(41, TitleKind.Show, Ct)).State);
        Assert.Equal([(41, TitleKind.Show)], _tmdb.TitleFetches);
    }

    [Fact]
    public async Task Confirm_RefetchesAFinishedLibraryShow_AndPicksUpANewStatus()
    {
        var id = await LibraryShowAsync(Show(50, "Show", ongoing: false, 1));
        _tmdb.OnTitle(Show(50, "Show", ongoing: true, 1, 2));
        var refresher = Refresher();

        var outcome = await refresher.ConfirmAsync(50, TitleKind.Show, Ct);

        Assert.Equal(RefreshState.Updated, outcome.State);
        Assert.True(outcome.Details!.Ongoing);
        Assert.Null(_titles.Get(id)!.EndYear);

        // From now on the show is checked daily.
        _clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RefreshState.Updated, (await refresher.RefreshIfDueAsync(50, TitleKind.Show, Ct)).State);
    }

    [Fact]
    public async Task Confirm_ForATitleNotInTheLibrary_IsNotDue_AndFetchesNothing()
    {
        _tmdb.OnTitle(Film(60, "Searched"));

        var outcome = await Refresher().ConfirmAsync(60, TitleKind.Movie, Ct);

        Assert.Equal(RefreshState.NotDue, outcome.State);
        Assert.Empty(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task Confirm_WithinTheCooldown_IsCooldown_AndKeepsTheCachedData()
    {
        await LibraryShowAsync(Show(50, "Show", ongoing: false, 1));
        var refresher = Refresher();
        await refresher.ConfirmAsync(50, TitleKind.Show, Ct);
        _tmdb.TitleFetches.Clear();

        var outcome = await refresher.ConfirmAsync(50, TitleKind.Show, Ct);

        Assert.Equal(RefreshState.Cooldown, outcome.State);
        Assert.Empty(_tmdb.TitleFetches);
    }

    // ---- Keeping the library's own ratings in step ----

    [Fact]
    public async Task SyncRatings_SetsTitlesRatingFromTheChosenSource_AndNeverInsertsATitle()
    {
        var id = _titles.Upsert(Show(70, "Show", ongoing: false, 1) with { Rating = 7.0 });
        _tmdb.OnTitle(Show(70, "Show", ongoing: false, 1) with { Rating = 7.0 }).OnTitle(Film(71, "Searched", rating: 5.0));
        _imdb.OnTitle("tt70", 8.1);
        _source = RatingSource.Imdb;
        var cache = CacheOver(_tmdb);
        await cache.GetTitleAsync(70, TitleKind.Show, Ct);
        await cache.GetTitleAsync(71, TitleKind.Movie, Ct); // searched only
        var refresher = new MetadataRefresher(cache, _titles, _connectivity, _hub, _clock);

        refresher.SyncRatings(RatingSource.Imdb);
        Assert.Equal(8.1, _titles.Get(id)!.Rating);

        refresher.SyncRatings(RatingSource.Tmdb);
        Assert.Equal(7.0, _titles.Get(id)!.Rating);
        Assert.Null(_titles.ByTmdb(71, TitleKind.Movie));
    }

    [Fact]
    public async Task SyncRatings_WithNoImdbData_KeepsTheTmdbRating()
    {
        var id = _titles.Upsert(Film(80, "Film", rating: 6.5));
        _tmdb.OnTitle(Film(80, "Film", rating: 6.5));
        var cache = CacheOver(_tmdb);
        await cache.GetTitleAsync(80, TitleKind.Movie, Ct);

        new MetadataRefresher(cache, _titles, _connectivity, _hub, _clock).SyncRatings(RatingSource.Imdb);

        Assert.Equal(6.5, _titles.Get(id)!.Rating);
    }

    private sealed class FailingProvider(UnavailableReason reason, DateTimeOffset? retryAt = null) : IMetadataProvider
    {
        public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
            throw new MetadataUnavailableException(reason, null, retryAt);

        public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    /// <summary>Answers titles from the inner provider and refuses every season.</summary>
    private sealed class SeasonFailsProvider(IMetadataProvider inner) : IMetadataProvider
    {
        public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => inner.GetTitleAsync(tmdbId, kind, ct);

        public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
            inner.SearchAsync(title, year, kind, ct);

        public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) => inner.SearchAnyAsync(query, ct);

        public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
            inner.FindByImdbIdAsync(imdbId, ct);

        public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) =>
            throw new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 500.");
    }
}
