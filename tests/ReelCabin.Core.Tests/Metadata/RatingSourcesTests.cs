using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class MetadataSourcesTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-sources-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeMetadataProvider _omdb = new();
    private readonly FakeTitleSource _tmdbTitles = new(TitleSource.Tmdb);
    private readonly FakeTitleSource _omdbTitles = new(TitleSource.Omdb);
    private readonly TitleIdStore _ids;
    private readonly SourceAnswerStore _answers;
    private readonly LibraryDatabase _db;
    private bool _tmdbKey;
    private bool _omdbKey;

    public MetadataSourcesTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _ids = new TitleIdStore(_db);
        _answers = new SourceAnswerStore(_db);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private MetadataSources Sources => new(_tmdb, _omdb, () => _tmdbKey, () => _omdbKey,
        new TitleAssembler([_tmdbTitles, _omdbTitles], _ids, _answers), _ids);

    private static MetadataUnavailableException Limited(ApiService service, int minutes) =>
        new(UnavailableReason.RateLimited, retryAt: At + TimeSpan.FromMinutes(minutes), service: service);

    private static readonly DateTimeOffset At = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static void Fail(FakeMetadataProvider provider, MetadataUnavailableException? e) =>
        (provider.Unavailable, provider.Service, provider.RetryAt) = (e?.Reason, e?.Service, e?.RetryAt);

    private static SearchCandidate Candidate(int id, TitleKind kind) => new(id, kind, "Game of Thrones", null, 2011, 90, 8.4, null, null);

    [Theory]
    [InlineData(true, true, "tmdb")]
    [InlineData(true, false, "tmdb")]
    [InlineData(false, true, "omdb")]
    public async Task ASearch_GoesToTmdbWhileItHasAKey_ElseToOmdb(bool tmdbKey, bool omdbKey, string asked)
    {
        (_tmdbKey, _omdbKey) = (tmdbKey, omdbKey);

        await Sources.SearchAsync("Heat", 1995, TitleKind.Movie, Ct);

        Assert.Equal(asked == "tmdb" ? 1 : 0, _tmdb.Searches.Count);
        Assert.Equal(asked == "omdb" ? 1 : 0, _omdb.Searches.Count);
    }

    [Fact]
    public async Task ASearch_WithNoKeyAtAll_AsksNobody_AndNamesNoService()
    {
        (_tmdbKey, _omdbKey) = (false, false);

        var e = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Sources.SearchAsync("Heat", 1995, TitleKind.Movie, Ct));

        Assert.Equal(new MetadataProblem(UnavailableReason.NoKey), e.Problem); // a key for either service would do
        Assert.Empty(_tmdb.Searches);
        Assert.Empty(_omdb.Searches);
    }

    [Theory]
    [InlineData(UnavailableReason.RateLimited)]
    [InlineData(UnavailableReason.KeyRejected)]
    public async Task ASearchTmdbTurnsDown_GoesToOmdb_AndBackToTmdbOnceItAnswers(UnavailableReason reason)
    {
        (_tmdbKey, _omdbKey) = (true, true);
        _omdb.OnSearchAny("thrones", Candidate(-944947, TitleKind.Show)).OnImdb("tt0944947", -944947, TitleKind.Show);
        _tmdb.OnSearchAny("thrones", Candidate(1399, TitleKind.Show));
        Fail(_tmdb, new MetadataUnavailableException(reason, service: ApiService.Tmdb));
        var sources = Sources;

        Assert.Equal(-944947, Assert.Single(await sources.SearchAnyAsync("thrones", Ct)).TmdbId);
        Assert.Equal(-944947, Assert.Single((await sources.SearchEverythingAsync("thrones", Ct)).Titles).TmdbId);
        Assert.Equal((-944947, TitleKind.Show), await sources.FindByImdbIdAsync("tt0944947", Ct));
        Assert.Equal(new MetadataProblem(reason, ApiService.Tmdb), sources.StandingInFor);

        Fail(_tmdb, null);

        Assert.Equal(1399, Assert.Single(await sources.SearchAnyAsync("thrones", Ct)).TmdbId);
        Assert.Null(sources.StandingInFor);
    }

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    [InlineData(UnavailableReason.ServerError)]
    public async Task ASearchTmdbFailsToAnswer_IsNotSentToOmdb(UnavailableReason reason)
    {
        (_tmdbKey, _omdbKey) = (true, true);
        Fail(_tmdb, new MetadataUnavailableException(reason, service: ApiService.Tmdb));

        var e = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Sources.SearchAnyAsync("thrones", Ct));

        Assert.Equal(reason, e.Reason);
        Assert.Empty(_omdb.AnySearches);
    }

    [Theory]
    [InlineData(30, 10, ApiService.Omdb)]
    [InlineData(10, 30, ApiService.Tmdb)]
    public async Task WithBothLimitsUsedUp_TheOneThatFreesUpFirstIsNamed(int tmdbMinutes, int omdbMinutes, ApiService named)
    {
        (_tmdbKey, _omdbKey) = (true, true);
        Fail(_tmdb, Limited(ApiService.Tmdb, tmdbMinutes));
        Fail(_omdb, Limited(ApiService.Omdb, omdbMinutes));

        var e = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Sources.SearchAnyAsync("thrones", Ct));

        Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, named, At + TimeSpan.FromMinutes(10)), e.Problem);
    }

    [Fact]
    public async Task ATitleHeldUnderItsTmdbKey_ThatOmdbFinds_ComesBackUnderThatKey()
    {
        (_tmdbKey, _omdbKey) = (true, true);
        var show = new TitleDetails(1399, TitleKind.Show, "Game of Thrones", 2011, 2019, null, 8.4, null, 57, [1], ImdbId: "tt0944947");
        new TitleStore(_db).Upsert(show);
        new MetadataCacheStore(_db).PutTitle(CacheScope.Library, show, At, null);
        Fail(_tmdb, Limited(ApiService.Tmdb, 10));
        _omdb.OnSearchAny("thrones", Candidate(-944947, TitleKind.Show), Candidate(-5, TitleKind.Show)).OnImdb("tt0944947", -944947, TitleKind.Show);

        Assert.Equal([1399, -5], (await Sources.SearchAnyAsync("thrones", Ct)).Select(c => c.TmdbId));
        Assert.Equal((1399, TitleKind.Show), await Sources.FindByImdbIdAsync("tt0944947", Ct));
    }

    [Fact]
    public async Task ATitleOmdbFoundDuringTheLimit_IsTheSameTitleWhenTmdbFindsItLater()
    {
        (_tmdbKey, _omdbKey) = (true, true);
        new TitleStore(_db).Upsert(new TitleDetails(-944947, TitleKind.Show, "Game of Thrones", 2011, 2019, null, null, null, 57, [1]));
        new TitleStore(_db).Upsert(new TitleDetails(-113277, TitleKind.Movie, "Heat", 1995, null, null, null, null, 170, []));
        _tmdbTitles.OnFind("tt0944947", 1399);
        _tmdb.OnSearchAny("thrones", Candidate(1399, TitleKind.Show)).OnImdb("tt0113277", 949, TitleKind.Movie);
        var sources = Sources;

        Assert.Equal(-944947, Assert.Single(await sources.SearchAnyAsync("thrones", Ct)).TmdbId);
        Assert.Equal(-944947, Assert.Single(await sources.SearchAnyAsync("thrones", Ct)).TmdbId);
        Assert.Single(_tmdbTitles.Resolves); // looked up once, and only the title of that name

        Assert.Equal((-113277, TitleKind.Movie), await sources.FindByImdbIdAsync("tt0113277", Ct));
        Assert.Equal(949, _ids.Get(-113277, TitleKind.Movie).TmdbId);
    }

    [Fact]
    public async Task ATitleAndASeason_AreReadThroughTheAssembler()
    {
        _tmdbTitles.OnTitle(new TitleDetails(1399, TitleKind.Show, "Game of Thrones", 2011, 2019, null, 8.4, null, 57, [1]))
            .OnSeason(1399, new SeasonDetails(1, []));

        var title = await Sources.GetTitleAsync(1399, TitleKind.Show, Ct);
        var season = await Sources.GetSeasonAsync(1399, 1, Ct);

        Assert.Equal((1399, 1), (title.TmdbId, season.Season));
        Assert.Empty(_tmdb.TitleFetches);
        Assert.Empty(_tmdb.SeasonFetches);
    }

    [Fact]
    public async Task ASearchResult_ForATitleHeldUnderItsImdbKey_ComesBackUnderThatKey()
    {
        (_tmdbKey, _omdbKey) = (true, true);
        _ids.Link(-944947, TitleKind.Show, 1399);
        _tmdb.OnSearchAny("thrones", Candidate(1399, TitleKind.Show), Candidate(1399, TitleKind.Movie));
        _tmdb.OnSearch("thrones", 2011, TitleKind.Show, Candidate(1399, TitleKind.Show), Candidate(60, TitleKind.Show));

        var any = await Sources.SearchAnyAsync("thrones", Ct);
        var everything = await Sources.SearchEverythingAsync("thrones", Ct);
        var exact = await Sources.SearchAsync("thrones", 2011, TitleKind.Show, Ct);

        Assert.Equal([-944947, 1399], any.Select(c => c.TmdbId));
        Assert.Equal([-944947, 1399], everything.Titles.Select(c => c.TmdbId));
        Assert.Equal([-944947, 60], exact.Select(c => c.TmdbId));
    }

    [Fact]
    public async Task AnImdbIdTmdbFinds_ForATitleHeldUnderItsImdbKey_GivesThatKey()
    {
        (_tmdbKey, _omdbKey) = (true, false);
        _ids.Link(-944947, TitleKind.Show, 1399);
        _tmdb.OnImdb("tt0944947", 1399, TitleKind.Show).OnImdb("tt0113277", 949, TitleKind.Movie);

        Assert.Equal((-944947, TitleKind.Show), await Sources.FindByImdbIdAsync("tt0944947", Ct));
        Assert.Equal((949, TitleKind.Movie), await Sources.FindByImdbIdAsync("tt0113277", Ct));
        Assert.Null(await Sources.FindByImdbIdAsync("tt0000001", Ct));
    }

    [Fact]
    public async Task APersonOmdbNamed_HasNoCreditsToLookUp()
    {
        var credits = await Sources.GetPersonCreditsAsync(-5, Ct);

        Assert.Empty(credits.Acting);
        Assert.Empty(credits.Directing);
    }
}

public sealed class RatingProjectionTests
{
    [Fact]
    public void VoteCountsStayWithTheirSource_WhenOrderOrVisibilityChanges()
    {
        var ratings = RatingProjection.Of(8, RatingSource.Imdb, 7, 8, tmdbVotes: 500, imdbVotes: 20);

        Assert.Equal([20, 500], ratings.Select(r => r.Votes));
        Assert.Equal([0, 0], new RatingVisibility().Shown(ratings).Select(r => r.Votes));
        var visible = new RatingVisibility { ShowVoteCounts = true, Imdb = false, TmdbIcon = false };
        var tmdb = Assert.Single(visible.Shown(ratings));
        Assert.Null(tmdb.Icon);
        Assert.Equal(500, tmdb.Votes);
    }

    [Theory]
    [InlineData(RatingSource.Imdb, 7.0, 8.0, 8.0, RatingSource.Imdb)]
    [InlineData(RatingSource.Tmdb, 7.0, 8.0, 7.0, RatingSource.Tmdb)]
    [InlineData(RatingSource.Imdb, 7.0, null, 7.0, RatingSource.Tmdb)]
    [InlineData(RatingSource.Tmdb, null, 8.0, 8.0, RatingSource.Imdb)]
    public void TheChosenSourceLeads_WhenItHasARating(RatingSource lead, double? tmdb, double? imdb, double shown, RatingSource from) =>
        Assert.Equal(new RatingPick(shown, from), RatingProjection.Pick(tmdb, imdb, lead));

    [Fact]
    public void NoRatingAtAll_IsNone()
    {
        Assert.Null(RatingProjection.Pick(null, null, RatingSource.Imdb));
        Assert.Empty(RatingProjection.Both(null, null, RatingSource.Imdb));
    }

    [Fact]
    public void Both_PutsTheLeadingOneFirst() =>
        Assert.Equal([new RatingPick(8.0, RatingSource.Imdb), new RatingPick(7.0, RatingSource.Tmdb)],
            RatingProjection.Both(7.0, 8.0, RatingSource.Imdb));

    [Fact]
    public void Applying_Twice_KeepsBothValues()
    {
        var raw = new TitleDetails(1, TitleKind.Movie, "M", 2020, null, null, 7.0, null, 90, [], ImdbRating: 8.0);

        var imdb = RatingProjection.Apply(raw, RatingSource.Imdb);
        var tmdb = RatingProjection.Apply(imdb, RatingSource.Tmdb);

        Assert.Equal((8.0, RatingSource.Imdb), (imdb.Rating, imdb.RatingFrom));
        Assert.Equal((7.0, RatingSource.Tmdb, 8.0), (tmdb.Rating, tmdb.RatingFrom, tmdb.ImdbRating));
        Assert.Equal(raw, RatingProjection.Raw(imdb));
    }
}

public sealed class LibraryRatingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-ratings-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _imdb = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly SettingsStore _settings;
    private readonly MetadataCache _cache;

    public LibraryRatingsTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _cache = new MetadataCache(_tmdb, new MetadataCacheStore(_db, _clock), (id, kind) => _titles.ByTmdb(id, kind) is not null,
            () => _settings.Load().LeadRating, _imdb, _clock, () => _settings.Load().HasOmdbKey);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static TitleDetails Heat(double? tmdb = 7.9) =>
        new(949, TitleKind.Movie, "Heat", 1995, null, null, tmdb, null, 170, [], Ongoing: false, ImdbId: "tt0113277");

    [Fact]
    public void Upsert_KeepsBothRatings_AndWhoseTheShownOneIs()
    {
        _titles.Upsert(RatingProjection.Apply(Heat() with { ImdbRating = 8.3 }, RatingSource.Imdb));

        var row = _titles.ByTmdb(949, TitleKind.Movie)!;

        Assert.Equal((8.3, RatingSource.Imdb, 7.9, 8.3), (row.Rating, row.RatingFrom, row.TmdbRating, row.ImdbRating));
    }

    [Fact]
    public void LibrarySnapshot_ReadsCountsFromTheMatchingCachedTitle_WhenAvailable()
    {
        var heat = Heat() with { ImdbRating = 8.3, ImdbVotes = 2000, TmdbVotes = 500 };
        var movieId = _titles.Upsert(heat);
        var showId = _titles.Upsert(heat with { Kind = TitleKind.Show });
        new MetadataCacheStore(_db).PutTitle(CacheScope.Library, heat, _clock.GetUtcNow(), null);

        var titles = LibraryBase.Read(_db).Titles;

        Assert.Equal((500, 2000), (titles[movieId].TmdbVotes, titles[movieId].ImdbVotes));
        Assert.Equal((0, 0), (titles[showId].TmdbVotes, titles[showId].ImdbVotes));
    }

    [Fact]
    public void Upsert_OfARawOmdbTitle_ShowsItsImdbRating()
    {
        _titles.Upsert(new TitleDetails(-113277, TitleKind.Movie, "Heat", 1995, null, null, null, null, 170, [], ImdbRating: 8.3));

        var row = _titles.ByTmdb(-113277, TitleKind.Movie)!;

        Assert.Equal((8.3, RatingSource.Imdb), (row.Rating, row.RatingFrom));
    }

    [Fact]
    public async Task TheBackfill_FetchesMissingImdbRatings_AndCopiesThemToTheLibrary()
    {
        _titles.Upsert(Heat());
        _tmdb.OnTitle(Heat());
        await _cache.GetTitleAsync(949, TitleKind.Movie, CancellationToken.None); // stored before there was an OMDb key
        _settings.Update(s => s with { TmdbKey = "tmdb", OmdbKey = "omdb", RatingSource = RatingSource.Imdb });
        _imdb.OnTitle("tt0113277", 8.3);
        var hub = new ActivityHub(_clock);
        using var backfill = new ImdbBackfill(_cache, new MetadataRefresher(_cache, _titles, new Connectivity(_ => Task.FromResult(true), _clock, hub), hub, _clock),
            _settings, hub, _clock);
        var changed = 0;
        backfill.RatingsChanged += () => changed++;
        Assert.Single(_cache.MissingImdb());

        backfill.FillMissing();
        await backfill.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Empty(_cache.MissingImdb());
        Assert.True(changed > 0);
        var row = _titles.ByTmdb(949, TitleKind.Movie)!;
        Assert.Equal((8.3, RatingSource.Imdb, 7.9), (row.Rating, row.RatingFrom, row.TmdbRating));
    }

    [Fact]
    public async Task TheBackfill_OverOmdbsLimit_SaysWhenItGoesOn_WaitsUntilThen_AndFinishes()
    {
        _titles.Upsert(Heat());
        _tmdb.OnTitle(Heat());
        await _cache.GetTitleAsync(949, TitleKind.Movie, CancellationToken.None); // stored before there was an OMDb key
        _settings.Update(s => s with { TmdbKey = "tmdb", OmdbKey = "omdb", RatingSource = RatingSource.Imdb });
        _imdb.Unavailable = UnavailableReason.RateLimited; // what OMDb's client throws while a limit is reached
        _imdb.RetryAt = _clock.GetUtcNow().AddHours(1);
        var hub = new ActivityHub(_clock);
        var paused = new TaskCompletionSource<ActivityEntry>();
        hub.EntryReplaced += (_, entry) =>
        {
            if (!entry.Message.StartsWith("IMDb ratings paused", StringComparison.Ordinal)) return;

            // The wait that follows ends at once on the fake clock: OMDb answers from then on.
            _imdb.Unavailable = null;
            _imdb.OnTitle("tt0113277", 8.3);
            paused.TrySetResult(entry);
        };
        using var backfill = new ImdbBackfill(_cache, new MetadataRefresher(_cache, _titles, new Connectivity(_ => Task.FromResult(true), _clock, hub), hub, _clock),
            _settings, hub, _clock);

        backfill.FillMissing();
        await backfill.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var entry = await paused.Task;
        Assert.Equal(("IMDb ratings paused until 13:00.", "OMDb request limit reached. 1 left to fetch."), (entry.Message, entry.Hint));
        Assert.Contains(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1), _clock.Delays);
        Assert.Empty(_cache.MissingImdb());
        Assert.Equal("IMDb ratings are up to date.", Assert.Single(hub.Recent).Message);
    }

    // Library movies 1, 2, … as they are stored while there is no OMDb key, and the job that gives them a rating.
    private async Task<ImdbBackfill> BackfillOfAsync(int movies)
    {
        for (var id = 1; id <= movies; id++)
        {
            var movie = Heat() with { TmdbId = id, Name = $"Movie {id}", ImdbId = $"tt{id}" };
            _titles.Upsert(movie);
            _tmdb.OnTitle(movie);
            await _cache.GetTitleAsync(id, TitleKind.Movie, CancellationToken.None);
            _imdb.OnTitle($"tt{id}", 8.3);
        }

        _settings.Update(s => s with { TmdbKey = "tmdb", OmdbKey = "omdb", RatingSource = RatingSource.Imdb });
        var hub = new ActivityHub(_clock);
        return new ImdbBackfill(_cache, new MetadataRefresher(_cache, _titles, new Connectivity(_ => Task.FromResult(true), _clock, hub), hub, _clock),
            _settings, hub, _clock);
    }

    private static async Task RunAsync(ImdbBackfill backfill)
    {
        backfill.FillMissing();
        await backfill.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheBackfill_TriesATitleOmdbCannotAnswerForOnce_AndFetchesTheOthers()
    {
        using var backfill = await BackfillOfAsync(movies: 3);
        _imdb.FailingTitles.Add("tt1");

        await RunAsync(backfill);
        await RunAsync(backfill);

        Assert.Equal(1, Assert.Single(_cache.MissingImdb()).TmdbId);
        Assert.Equal(["tt1", "tt2", "tt3"], _imdb.TitleAttempts.Order());
        Assert.Empty(_clock.Delays);
    }

    [Fact]
    public async Task TheBackfill_AfterThreeErrorsInARow_WaitsBeforeItGoesOn()
    {
        using var backfill = await BackfillOfAsync(movies: 5);
        for (var id = 1; id <= 5; id++) _imdb.FailingTitles.Add($"tt{id}");

        await RunAsync(backfill);

        Assert.Equal(5, _imdb.TitleAttempts.Count);
        Assert.Equal([ImdbBackfill.RetryAfter], _clock.Delays);
    }

    // Saving another key starts the job again.
    [Fact]
    public async Task TheBackfill_WithAKeyOmdbRejects_Ends()
    {
        using var backfill = await BackfillOfAsync(movies: 5);
        _imdb.Unavailable = UnavailableReason.KeyRejected;

        await RunAsync(backfill);

        Assert.Single(_imdb.TitleAttempts);
        Assert.Empty(_clock.Delays);
    }

    [Fact]
    public async Task TheBackfill_WithNothingMissing_SaysNothing()
    {
        _settings.Update(s => s with { TmdbKey = "tmdb", OmdbKey = "omdb" });
        var hub = new ActivityHub(_clock);
        using var backfill = new ImdbBackfill(_cache, new MetadataRefresher(_cache, _titles, new Connectivity(_ => Task.FromResult(true), _clock, hub), hub, _clock),
            _settings, hub, _clock);

        backfill.FillMissing();
        await backfill.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Empty(hub.Recent);
    }
}
