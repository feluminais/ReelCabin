using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

public sealed class SearchServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeLibrary _library = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly Connectivity _connectivity;
    private readonly SearchService _service;

    public SearchServiceTests()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _connectivity = new Connectivity(_ => Task.FromResult(false), _clock, new ActivityHub(_clock));
        _service = new SearchService(_library, _tmdb, _connectivity, _titles);
    }

    public void Dispose()
    {
        _connectivity.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TitleCard Card(int id, string name, TitleKind kind = TitleKind.Movie) =>
        new(id, kind, name, 2021, null, "/p.jpg", 7.8, false, false, false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    private static SearchCandidate Hit(int tmdbId, string name, TitleKind kind = TitleKind.Movie) =>
        new(tmdbId, kind, name, null, 2021, 50, 8.1, "/o.jpg", null);

    private static TitleDetails Details(int tmdbId, string name, TitleKind kind = TitleKind.Movie) =>
        new(tmdbId, kind, name, 2021, null, "An overview.", 8.1, "/o.jpg", 155, []);

    // ---- Confirming a library title, and refreshing ----

    private sealed record Wired(SearchService Service, MetadataCache Cache, MetadataRefresher Refresher);

    private Wired WireWithRefresher(Viewer? viewer = null)
    {
        var cache = new MetadataCache(
            _tmdb, new MetadataCacheStore(_db, _clock), (id, kind) => _titles.ByTmdb(id, kind) is not null,
            () => RatingSource.Tmdb, null, _clock);
        var refresher = new MetadataRefresher(cache, _titles, _connectivity, new ActivityHub(_clock), _clock);
        var service = new SearchService(_library, cache, _connectivity, _titles, viewer: viewer, refresher: refresher);
        return new Wired(service, cache, refresher);
    }

    private static TitleDetails Show(int id, bool ongoing, params int[] seasons) =>
        new(id, TitleKind.Show, "Show", 2011, ongoing ? null : 2019, "An overview.", 8.1, "/o.jpg", 60, seasons, Ongoing: ongoing);

    [Fact]
    public async Task OnlineDetails_ForALibraryTitle_ConfirmWithTmdb_InsteadOfUsingTheCache()
    {
        var wired = WireWithRefresher();
        _titles.Upsert(Show(1399, ongoing: false, 1));
        _tmdb.OnTitle(Show(1399, ongoing: false, 1));
        await wired.Cache.GetTitleAsync(1399, TitleKind.Show, Ct);
        _tmdb.OnTitle(Show(1399, ongoing: true, 1, 2)); // renewed since

        var details = (await wired.Service.GetOnlineDetailsAsync(1399, TitleKind.Show, Ct)).Value;

        Assert.True(details!.Ongoing);
        Assert.Equal(2, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task DetailsWithCast_FetchATitleStoredBeforeTheCastOnce_AndConfirmNothing()
    {
        var wired = WireWithRefresher();
        _titles.Upsert(Show(1399, ongoing: false, 1));
        _tmdb.OnTitle(Show(1399, ongoing: false, 1) with { From = TitleSource.Tmdb });
        await wired.Cache.GetTitleAsync(1399, TitleKind.Show, Ct);
        _tmdb.OnTitle(Show(1399, ongoing: false, 1) with { From = TitleSource.Tmdb, Cast = [new CastMember(3, "Lee", "Walt", 62)], SeasonNames = new Dictionary<int, string>() });

        var first = (await wired.Service.GetDetailsWithCastAsync(1399, TitleKind.Show, Ct)).Value;
        var again = (await wired.Service.GetDetailsWithCastAsync(1399, TitleKind.Show, Ct)).Value;

        Assert.Equal("Walt", first!.Cast!.Single().Role);
        Assert.Equal(first.Cast, again!.Cast);
        Assert.Equal(2, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task DetailsWithCast_Offline_AnswerFromWhatIsStored()
    {
        var wired = WireWithRefresher();
        _titles.Upsert(Show(1399, ongoing: false, 1));
        _tmdb.OnTitle(Show(1399, ongoing: false, 1) with { Cast = [new CastMember(3, "Lee")] });
        await wired.Cache.GetTitleAsync(1399, TitleKind.Show, Ct);
        _connectivity.ReportOffline();

        var answer = await wired.Service.GetDetailsWithCastAsync(1399, TitleKind.Show, Ct);

        Assert.Equal("Lee", answer.Value!.Cast!.Single().Name);
        Assert.Single(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task OnlineDetails_ForATitleNotInTheLibrary_UseTheCacheForADay()
    {
        var wired = WireWithRefresher();
        _tmdb.OnTitle(Show(1399, ongoing: false, 1));

        await wired.Service.GetOnlineDetailsAsync(1399, TitleKind.Show, Ct);
        await wired.Service.GetOnlineDetailsAsync(1399, TitleKind.Show, Ct);

        Assert.Single(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task OnlineSeason_RetriesAnImdbFailureThroughTheMetadataCache()
    {
        const string imdbId = "tt0944947";
        var imdb = new FakeRatingLookup { Unavailable = UnavailableReason.RateLimited };
        var cache = new MetadataCache(_tmdb, new MetadataCacheStore(_db, _clock), (_, _) => false,
            () => RatingSource.Imdb, imdb, _clock);
        var service = new SearchService(_library, cache, _connectivity, _titles);
        _tmdb.OnTitle(Show(1399, ongoing: false, 1) with { ImdbId = imdbId })
            .OnSeason(1399, new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 50, null, Rating: 8.1)]));
        await cache.GetTitleAsync(1399, TitleKind.Show, Ct);

        var first = (await service.GetOnlineSeasonAsync(1399, 1, Ct)).Value;
        imdb.Unavailable = null;
        imdb.OnSeason(imdbId, 1, (1, 9.2));
        var second = (await service.GetOnlineSeasonAsync(1399, 1, Ct)).Value;

        Assert.Equal(8.1, first!.Episodes[0].Rating);
        Assert.Equal(9.2, second!.Episodes[0].Rating);
        Assert.Single(_tmdb.SeasonFetches);
    }

    [Fact]
    public async Task AConfirmThatUpdated_ClearsTheKeptSeasonsOfThatShow()
    {
        var wired = WireWithRefresher();
        _titles.Upsert(Show(1399, ongoing: true, 1));
        _tmdb.OnTitle(Show(1399, ongoing: true, 1))
            .OnSeason(1399, new SeasonDetails(1, [new EpisodeDetails(1, 1, "Old", 50, null)]));
        await wired.Cache.GetTitleAsync(1399, TitleKind.Show, Ct);
        var first = (await wired.Service.GetOnlineSeasonAsync(1399, 1, Ct)).Value;
        _tmdb.OnSeason(1399, new SeasonDetails(1, [new EpisodeDetails(1, 1, "New", 50, null)]));

        await wired.Service.ConfirmTitleAsync(1399, TitleKind.Show, Ct);
        var second = (await wired.Service.GetOnlineSeasonAsync(1399, 1, Ct)).Value;

        Assert.Equal("Old", first!.Episodes[0].Name);
        Assert.Equal("New", second!.Episodes[0].Name);
    }

    [Fact]
    public async Task AViewersSearch_NeverConfirms_AndCannotRefresh()
    {
        var wired = WireWithRefresher(viewer: new Viewer(2, null, OverNetwork: true));
        _titles.Upsert(Show(1399, ongoing: false, 1));
        _tmdb.OnTitle(Show(1399, ongoing: false, 1));
        await wired.Cache.GetTitleAsync(1399, TitleKind.Show, Ct);

        await wired.Service.GetOnlineDetailsAsync(1399, TitleKind.Show, Ct);
        var confirm = await wired.Service.ConfirmTitleAsync(1399, TitleKind.Show, Ct);
        var refresh = await wired.Service.RefreshTitleAsync(1399, TitleKind.Show, Ct);

        Assert.Single(_tmdb.TitleFetches);
        Assert.Equal(RefreshState.NotAllowed, confirm.State);
        Assert.Equal(RefreshState.NotAllowed, refresh.State);
        Assert.False(wired.Service.CanRefresh);
    }

    [Fact]
    public async Task CanRefresh_IsTrueForTheOwnerWithARefresher_AndFalseWithoutOne()
    {
        var wired = WireWithRefresher();

        Assert.True(wired.Service.CanRefresh);
        Assert.False(_service.CanRefresh);
        Assert.Equal(RefreshState.NotAllowed, (await _service.RefreshTitleAsync(1, TitleKind.Show, Ct)).State);
        Assert.Equal(RefreshState.NotAllowed, (await _service.RefreshIfDueAsync(1, TitleKind.Show, Ct)).State);
    }

    [Fact]
    public async Task RefreshTitleAsync_RefetchesAndReturnsUpdated()
    {
        var wired = WireWithRefresher();
        _tmdb.OnTitle(Show(1399, ongoing: false, 1));

        var outcome = await wired.Service.RefreshTitleAsync(1399, TitleKind.Show, Ct);

        Assert.Equal(RefreshState.Updated, outcome.State);
        Assert.Single(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task ASearchOverTheTmdbLimit_ReportsLimited()
    {
        _tmdb.Unavailable = UnavailableReason.RateLimited;

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Equal(OnlineState.Limited, results.State);
        Assert.Empty(results.Online);
    }

    [Fact]
    public void RememberSearch_ThenRecentSearches_RoundTrips_NewestFirst()
    {
        var service = new SearchService(_library, _tmdb, _connectivity, _titles, recents: new RecentSearchStore(_db, _clock));

        service.RememberSearch("Dune");
        service.RememberSearch("  Severance ");

        Assert.Equal(["Severance", "Dune"], service.RecentSearches());
    }

    [Fact]
    public void WithoutAStore_NothingIsRemembered()
    {
        _service.RememberSearch("Dune");

        Assert.Empty(_service.RecentSearches());
    }

    [Fact]
    public void ARemoteSearch_RemembersInMemory_WithTheSameRules()
    {
        var remote = new RemoteSearchService(null!); // remembering never touches the client

        remote.RememberSearch("dune");
        remote.RememberSearch("Severance");
        remote.RememberSearch("DUNE");
        remote.RememberSearch("   ");

        Assert.Equal(["DUNE", "Severance"], remote.RecentSearches());
    }

    [Fact]
    public void ARemoteSearch_KeepsAtMost20()
    {
        var remote = new RemoteSearchService(null!);

        for (var i = 1; i <= 25; i++) remote.RememberSearch($"query {i}");

        Assert.Equal(RecentSearchStore.Max, remote.RecentSearches().Count);
        Assert.Equal("query 25", remote.RecentSearches()[0]);
    }

    [Fact]
    public async Task LibraryResults_ComeFirst_AndWorkOffline()
    {
        _library.Add(Card(1, "Dune"));
        _library.Add(Card(2, "Arrival"));
        _connectivity.ReportOffline();

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Equal([1], results.Library.Select(c => c.TitleId));
        Assert.Empty(results.Online);
        Assert.Equal(OnlineState.Offline, results.State);
        Assert.Empty(_tmdb.AnySearches);
    }

    [Fact]
    public async Task Offline_StateOffline_NoThrow()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Equal(OnlineState.Offline, results.State);
        Assert.Empty(results.Online);
        Assert.False(_connectivity.IsOnline);
    }

    [Theory]
    [InlineData(UnavailableReason.NoKey, OnlineState.NoKey)]
    [InlineData(UnavailableReason.KeyRejected, OnlineState.KeyRejected)]
    [InlineData(UnavailableReason.ServerError, OnlineState.Failed)]
    [InlineData(UnavailableReason.RateLimited, OnlineState.Limited)]
    public async Task ProviderFailure_MapsToState_AndCarriesTheServiceAndTheRetryTime(UnavailableReason reason, OnlineState expected)
    {
        _library.Add(Card(1, "Dune"));
        _tmdb.Unavailable = reason;
        _tmdb.Service = ApiService.Omdb;
        _tmdb.RetryAt = new DateTimeOffset(2026, 10, 28, 14, 32, 0, TimeSpan.Zero);

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Equal(expected, results.State);
        Assert.Equal(new MetadataProblem(reason, ApiService.Omdb, _tmdb.RetryAt), results.Problem);
        Assert.True(_connectivity.IsOnline); // the service answered, or was never asked
        Assert.Equal([1], results.Library.Select(c => c.TitleId));
        Assert.Empty(results.Online);
    }

    [Fact]
    public async Task QueryUnder2Chars_SkipsOnline()
    {
        _library.Add(Card(1, "Alien"));
        _tmdb.OnSearchAny("a", Hit(10, "Avatar"));

        var results = await _service.SearchAsync("  a ", Ct);

        Assert.Equal(OnlineState.TooShort, results.State);
        Assert.Empty(results.Online);
        Assert.Equal([1], results.Library.Select(c => c.TitleId));
        Assert.Empty(_tmdb.AnySearches);
    }

    [Fact]
    public async Task Online_AnswersWithTrimmedQuery()
    {
        _tmdb.OnSearchAny("dune", Hit(438631, "Dune"));

        var results = await _service.SearchAsync("  dune ", Ct);

        Assert.Equal(OnlineState.Ok, results.State);
        var online = Assert.Single(results.Online);
        Assert.Equal(438631, online.Candidate.TmdbId);
        Assert.Null(online.LibraryTitleId);
    }

    [Fact]
    public async Task OnlineSearch_ReturnsGenresAlongsideTitles()
    {
        _tmdb.OnSearchAny("crime", Hit(10, "Crime Story"));
        _tmdb.Genres = [new GenreCandidate(80, TitleKind.Movie, "Crime"), new GenreCandidate(10759, TitleKind.Show, "Action & Adventure")];

        var results = await _service.SearchAsync("crime", Ct);

        Assert.Equal(["Crime", "Action & Adventure"], results.Genres);
        Assert.Single(results.Online);
    }

    [Fact]
    public async Task Discover_SearchesBothKindsAndKeepsLocalResultsAvailableOnFailure()
    {
        var movie = Hit(10, "Crime Story");
        var show = Hit(11, "Crime Show", TitleKind.Show);
        _tmdb.Discoveries[TitleKind.Movie] = [movie];
        _tmdb.Discoveries[TitleKind.Show] = [show];
        var filter = new TitleFilter(Genre: "Crime", YearFrom: 1990, YearTo: 1999);

        var query = new DiscoverQuery(filter, 5, Directing: true);

        var found = await _service.DiscoverAsync(query, Ct);
        _tmdb.Unavailable = UnavailableReason.Offline;
        var unavailable = await _service.DiscoverAsync(query, Ct);

        Assert.Equal([movie, show], found.Value);
        Assert.Equal(2, _tmdb.DiscoveryRequests.Count);
        Assert.All(_tmdb.DiscoveryRequests, request => Assert.Equal(query, request.Query));
        Assert.Null(unavailable.Value);
        Assert.Equal(UnavailableReason.Offline, unavailable.Problem?.Reason);
    }

    [Fact]
    public async Task Discover_KeepsTheKindThatAnswered_AndSaysWhyTheOtherIsMissing()
    {
        var movie = Hit(10, "Crime Story");
        _tmdb.Discoveries[TitleKind.Movie] = [movie];
        _tmdb.DiscoveryFailures[TitleKind.Show] = new MetadataUnavailableException(UnavailableReason.ServerError, service: ApiService.Tmdb);

        var found = await _service.DiscoverAsync(new DiscoverQuery(new TitleFilter(Genre: "Crime")), Ct);

        Assert.Equal([movie], found.Value);
        Assert.Equal(UnavailableReason.ServerError, found.Problem?.Reason);
    }

    [Fact]
    public async Task Discover_WithNothingFoundAndOneKindFailing_IsNoAnswer()
    {
        _tmdb.DiscoveryFailures[TitleKind.Movie] = new MetadataUnavailableException(UnavailableReason.ServerError, service: ApiService.Tmdb);

        var found = await _service.DiscoverAsync(new DiscoverQuery(new TitleFilter(Kind: TitleKind.Movie)), Ct);

        Assert.Null(found.Value);
        Assert.Equal(UnavailableReason.ServerError, found.Problem?.Reason);
    }

    [Fact]
    public async Task Discover_ResolvesALocalPersonWithoutAnOnlineId()
    {
        _tmdb.People = [new PersonCandidate(42, "Michael Mann", "Directing")];
        var movie = Hit(10, "Heat");
        _tmdb.Discoveries[TitleKind.Movie] = [movie];

        var result = await _service.DiscoverAsync(new DiscoverQuery(new TitleFilter(Genre: "Crime", Director: "Michael Mann")), Ct);

        Assert.Equal(movie, Assert.Single(result.Value!));
        Assert.All(_tmdb.DiscoveryRequests, request => Assert.Equal((42, false, true), (request.Query.PersonId, request.Query.Acting, request.Query.Directing)));
    }

    [Fact]
    public async Task Discover_TakesANetworksIdFromAShowInTheLibrary()
    {
        _library.Add(Card(1, "Breaking Bad", TitleKind.Show) with { Facts = new TitleFacts([], [], []) { Studios = [new StudioRef("AMC", 174)] } });

        await _service.DiscoverAsync(new DiscoverQuery(new TitleFilter { Tags = [new TitleTag(TitleFields.Studios, "AMC")] }), Ct);

        Assert.All(_tmdb.DiscoveryRequests, request => Assert.Equal(174, request.Query.NetworkId));
    }

    // Gives the title a file row, which puts it in the library.
    private void AddFile(int titleId)
    {
        using var connection = _db.Open();
        connection.Execute("INSERT OR IGNORE INTO folders(id, path, added_at) VALUES (1, 'X:\\Media', '2026-01-01')");
        connection.Execute(
            """
            INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, parsed_json) VALUES (1, @name, 1, 1, '2026-01-01', '{}');
            INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (last_insert_rowid(), @titleId, 1, 'auto');
            """,
            new { titleId, name = $"{titleId}.mkv" });
    }

    [Fact]
    public async Task OnlineHitInLibrary_LinksLocalTitle()
    {
        var localId = _titles.Upsert(Details(438631, "Dune"));
        AddFile(localId);
        _tmdb.OnSearchAny("dune", Hit(438631, "Dune"), Hit(841, "Dune"), Hit(438631, "Dune", TitleKind.Show));

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Equal(OnlineState.Ok, results.State);
        Assert.Equal(localId, results.Online[0].LibraryTitleId);
        Assert.Null(results.Online[1].LibraryTitleId);
        Assert.Null(results.Online[2].LibraryTitleId); // same TMDB id, other kind
    }

    [Fact]
    public async Task OnlineHit_KeptOutOfTheLibrary_LinksNoLocalTitle()
    {
        new WatchlistStore(_db, _clock).Add(Details(438631, "Dune")); // saved: a title row with no file
        _tmdb.OnSearchAny("dune", Hit(438631, "Dune"));

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Null(Assert.Single(results.Online).LibraryTitleId);
    }

    [Fact]
    public async Task PopularSubtitleBeyondTheFirstTen_ReachesThePalette()
    {
        var matches = Enumerable.Range(1, 12).Select(i => Hit(i, "Mad Max") with { Popularity = i });
        _tmdb.OnSearchAny("mad max", [.. matches, Hit(13, "Furiosa: A Mad Max Saga") with { Popularity = 100 }]);

        var results = await _service.SearchAsync("mad max", Ct);

        Assert.Equal([12, 13], results.Online.Take(2).Select(r => r.Candidate.TmdbId));
    }

    [Fact]
    public async Task ResultsAreLimitedToTen()
    {
        for (var i = 1; i <= 14; i++) _library.Add(Card(i, $"Dune {i}"));
        _tmdb.OnSearchAny("dune", Enumerable.Range(1, 14).Select(i => Hit(i, $"Dune {i}")).ToArray());

        var results = await _service.SearchAsync("dune", Ct);

        Assert.Equal(10, results.Library.Count);
        Assert.Equal(10, results.Online.Count);
    }

    [Fact]
    public async Task TitleSearch_AsksForOneKind_AndReturnsTheWholePage()
    {
        _tmdb.OnSearch("dune", null, TitleKind.Movie, Enumerable.Range(1, 20).Select(i => Hit(i, $"Dune {i}")).ToArray());

        var found = await _service.SearchTitlesAsync(" dune ", TitleKind.Movie, Ct);

        Assert.Equal(20, found.Value!.Count);
        Assert.Equal([("dune", null, TitleKind.Movie)], _tmdb.Searches);
        Assert.Empty(_tmdb.AnySearches);
    }

    [Theory]
    [InlineData("Heat 1995")]
    [InlineData("Heat (1995)")]
    public async Task TitleSearch_WithAYearThatFindsNothing_ReadsItAsTheTitlesYear(string query)
    {
        _tmdb.OnSearch("Heat", 1995, TitleKind.Movie, Hit(949, "Heat"));

        var found = await _service.SearchTitlesAsync(query, TitleKind.Movie, Ct);

        Assert.Equal([949], found.Value!.Select(c => c.TmdbId));
    }

    [Fact]
    public async Task TitleSearch_ForATitleThatEndsInAYear_AsksOnce()
    {
        _tmdb.OnSearch("Wonder Woman 1984", null, TitleKind.Movie, Hit(464052, "Wonder Woman 1984"));

        Assert.Single((await _service.SearchTitlesAsync("Wonder Woman 1984", TitleKind.Movie, Ct)).Value!);
        Assert.Single(_tmdb.Searches);
    }

    [Fact]
    public async Task TitleSearch_OfBothKinds_KeepsTheTitlesOfTheYear()
    {
        _tmdb.OnSearchAny("Heat", Hit(1, "Heat") with { Year = 1986 }, Hit(949, "Heat") with { Year = 1995 });

        var found = await _service.SearchTitlesAsync("Heat 1995", null, Ct);

        Assert.Equal([949], found.Value!.Select(c => c.TmdbId));
    }

    [Fact]
    public async Task TitleSearch_SaysWhyItHasNoAnswer()
    {
        _tmdb.Unavailable = UnavailableReason.RateLimited;

        var found = await _service.SearchTitlesAsync("dune", TitleKind.Movie, Ct);

        Assert.Null(found.Value);
        Assert.Equal(UnavailableReason.RateLimited, found.Problem!.Reason);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.SearchAsync("dune", cts.Token));
    }

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    public async Task OnlineDetails_Unavailable_ReturnsNull(UnavailableReason reason)
    {
        _tmdb.OnTitle(Details(438631, "Dune"));
        _tmdb.Unavailable = reason;

        Assert.Null((await _service.GetOnlineDetailsAsync(438631, TitleKind.Movie, Ct)).Value);
    }

    [Fact]
    public async Task OnlineSeason_WithOmdbScores_AsksTheProviderForThem_WhateverWasKeptWithout()
    {
        _tmdb.OnSeason(1399, new SeasonDetails(2, [new EpisodeDetails(2, 1, "Pilot", null, null)]));

        Assert.NotNull((await _service.GetOnlineSeasonAsync(1399, 2, Ct)).Value);
        Assert.Empty(_tmdb.OmdbScoreFetches);

        Assert.NotNull((await _service.GetOnlineSeasonAsync(1399, 2, omdbScores: true, Ct)).Value);
        Assert.Equal([(1399, 2)], _tmdb.OmdbScoreFetches);
    }

    [Fact]
    public async Task OnlineSeason_IsAskedOnce_AndKept()
    {
        var season = new SeasonDetails(2, [new EpisodeDetails(2, 1, "Pilot", null, null, "Plot.", 8.4, 90, "/s.jpg")]);
        _tmdb.OnSeason(1399, season);

        Assert.Same(season, (await _service.GetOnlineSeasonAsync(1399, 2, Ct)).Value);
        Assert.Same(season, (await _service.GetOnlineSeasonAsync(1399, 2, Ct)).Value);

        Assert.Equal([(1399, 2)], _tmdb.SeasonFetches);
    }

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    public async Task OnlineSeason_Unavailable_ReturnsNull(UnavailableReason reason)
    {
        _tmdb.OnSeason(1399, new SeasonDetails(1, []));
        _tmdb.Unavailable = reason;

        Assert.Null((await _service.GetOnlineSeasonAsync(1399, 1, Ct)).Value);
    }

    // With no internet the episode list still has its descriptions and stills, which were stored while there was one.
    [Fact]
    public async Task OnlineSeason_Offline_AnswersWhatIsStored_WithoutAsking()
    {
        var wired = WireWithRefresher();
        _titles.Upsert(Show(1399, ongoing: true, 1));
        _tmdb.OnTitle(Show(1399, ongoing: true, 1));
        _tmdb.OnSeason(1399, new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", null, null, StillPath: "/s.jpg")]));
        await wired.Cache.GetSeasonAsync(1399, 1, Ct);
        _tmdb.SeasonFetches.Clear();
        _clock.Advance(TimeSpan.FromDays(30));
        _connectivity.ReportOffline();

        var stored = (await wired.Service.GetOnlineSeasonAsync(1399, 1, Ct)).Value;

        Assert.Equal("/s.jpg", Assert.Single(stored!.Episodes).StillPath);
        Assert.Null((await wired.Service.GetOnlineSeasonAsync(1399, 2, Ct)).Value);
        Assert.Empty(_tmdb.SeasonFetches);
    }

    [Fact]
    public async Task OnlineSeason_AFailureIsNotKept()
    {
        _tmdb.OnSeason(1399, new SeasonDetails(1, []));
        _tmdb.Unavailable = UnavailableReason.ServerError;
        Assert.Null((await _service.GetOnlineSeasonAsync(1399, 1, Ct)).Value);

        _tmdb.Unavailable = null;

        Assert.NotNull((await _service.GetOnlineSeasonAsync(1399, 1, Ct)).Value);
    }

    [Theory]
    [InlineData("re", new[] { "rescan" })]
    [InlineData("RES", new[] { "rescan" })]
    [InlineData("lib", new[] { "rescan" })] // a prefix of any word in the label
    [InlineData("o", new[] { "settings" })]
    [InlineData("s", new[] { "settings", "hidden" })] // "settings" and "Show"
    [InlineData("hid", new[] { "hidden" })]
    [InlineData("items", new[] { "hidden" })]
    [InlineData("scan", new string[0])] // not a prefix of any word
    [InlineData("   ", new[] { "rescan", "settings", "hidden" })] // a blank filter lists every command
    public void Commands_FilterByPrefix(string filter, string[] expectedIds)
    {
        Assert.Equal(expectedIds, _service.Commands(filter).Select(c => c.Id));
    }

    private sealed class FakeLibrary : ILibrary
    {
        private readonly List<TitleCard> _cards = [];

        public event Action? Changed
        {
            add { }
            remove { }
        }

        public void Add(TitleCard card) => _cards.Add(card);

        public IReadOnlyList<TitleCard> SearchLocal(string query, int limit) =>
            _cards.Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(limit).ToList();

        public IReadOnlyList<ContinueItem> ContinueWatching(int limit, TitleKind? kind = null) => throw new NotSupportedException();

        public void DismissContinue(int titleId) => throw new NotSupportedException();
        public void RestoreContinue(int titleId) => throw new NotSupportedException();
        public void DismissRecent(int titleId) => throw new NotSupportedException();
        public void RestoreRecent(int titleId) => throw new NotSupportedException();
        public void ResetTitles(IReadOnlyCollection<int> titleIds) => throw new NotSupportedException();
        public IReadOnlyList<TitleCard> RecentlyAdded(int limit, TitleKind? kind = null) => throw new NotSupportedException();
        public IReadOnlyList<UpcomingEpisode> Upcoming(DateOnly from, int limit) => throw new NotSupportedException();
        public IReadOnlyList<TitleCard> Titles(TitleKind kind, TitleSort sort, bool includeHidden) => _cards.Where(c => c.Kind == kind).ToList();

        public TitleDetailsView? Title(int titleId) => throw new NotSupportedException();
        public IReadOnlyList<TitleCard> SimilarTo(int titleId, int limit) => throw new NotSupportedException();
        public IReadOnlyList<ReviewItem> NeedsReview() => throw new NotSupportedException();
        public int NeedsReviewCount() => throw new NotSupportedException();
        public IReadOnlyList<FolderRow> Folders() => throw new NotSupportedException();
        public int? NextEpisodeFileId(int titleId) => throw new NotSupportedException();
        public void SetWatched(int fileId, bool watched) => throw new NotSupportedException();
        public void ResetProgress(int fileId) => throw new NotSupportedException();
        public void SetShowWatched(int titleId, bool watched) => throw new NotSupportedException();
        public void SetShowEpisodesWatched(int titleId, bool watched) => throw new NotSupportedException();
        public void SetTitleWatched(int titleId, IReadOnlyCollection<int> fileIds, bool watched) => throw new NotSupportedException();

        public IReadOnlyList<CollectionView> Collections(bool includeHidden) => throw new NotSupportedException();
        public void MarkWatched(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> fileIds, bool watched) => throw new NotSupportedException();

    }
}
