using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class MetadataCacheTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-mcache-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _imdb = new();
    private readonly LibraryDatabase _db;
    private readonly MetadataCacheStore _store;
    private readonly MetadataCache _cache;
    private readonly HashSet<int> _library = [];
    private RatingSource _source = RatingSource.Tmdb;

    public MetadataCacheTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new MetadataCacheStore(_db, _clock);
        _cache = new MetadataCache(_tmdb, _store, (id, _) => _library.Contains(id), () => _source, _imdb, _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static TitleDetails Show(int id, bool ongoing, double? rating = 7.0, string? imdbId = "tt100", params int[] seasons) =>
        new(id, TitleKind.Show, "Show", 2011, ongoing ? null : 2019, "Overview", rating, "/p.jpg", 60,
            seasons.Length == 0 ? [1, 2] : seasons, Ongoing: ongoing, ImdbId: imdbId);

    private static TitleDetails Movie(int id) =>
        new(id, TitleKind.Movie, "Movie", 2021, null, null, 7.0, null, 100, [], Ongoing: false, ImdbId: "tt200");

    private static SeasonDetails Season(int number, params (int Episode, double? Rating)[] episodes) => new(number,
        (episodes.Length == 0 ? [(1, 6.0), (2, 6.5)] : episodes)
        .Select(e => new EpisodeDetails(number, e.Episode, $"E{e.Episode}", 50, null, null, e.Rating, e.Rating is null ? 0 : 10)).ToList());

    private static SeasonDetails Aired(SeasonDetails season) =>
        season with { Episodes = [.. season.Episodes.Select(e => e with { AirDate = new DateOnly(2020, 1, 1) })] };

    private void InLibrary(int id) => _library.Add(id);

    // ---- freshness ------------------------------------------------------------------------------

    [Fact]
    public async Task AFinishedShowInTheLibrary_IsFetchedOnce_AndServedFromTheCacheForever()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromDays(400));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Single(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task AMovieInTheLibrary_IsNeverRefetched()
    {
        InLibrary(2);
        _tmdb.OnTitle(Movie(2));

        await _cache.GetTitleAsync(2, TitleKind.Movie, Ct);
        _clock.Advance(TimeSpan.FromDays(100));
        await _cache.GetTitleAsync(2, TitleKind.Movie, Ct);

        Assert.Single(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task AnOngoingShowInTheLibrary_IsRefetchedAfter24Hours_AndNotBefore()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromHours(23));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Single(_tmdb.TitleFetches);

        _clock.Advance(TimeSpan.FromHours(2));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Equal(2, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task ASearchScopeTitle_ExpiresAfterOneDay_EvenWhenFinished()
    {
        _tmdb.OnTitle(Show(1, ongoing: false));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromHours(23));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Single(_tmdb.TitleFetches);

        _clock.Advance(TimeSpan.FromHours(2));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Equal(2, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task OnlyTheNewestSeasonOfAnOngoingShow_GoesStale()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true, seasons: [1, 2])).OnSeason(1, Season(1)).OnSeason(1, Season(2));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);
        await _cache.GetSeasonAsync(1, 2, Ct);
        _clock.Advance(TimeSpan.FromHours(30));
        await _cache.GetSeasonAsync(1, 1, Ct);
        await _cache.GetSeasonAsync(1, 2, Ct);

        Assert.Equal([(1, 1), (1, 2), (1, 2)], _tmdb.SeasonFetches);
    }

    [Fact]
    public async Task ASeasonOfAFinishedShow_IsFetchedOnce()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Season(2));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 2, Ct);
        _clock.Advance(TimeSpan.FromDays(60));
        await _cache.GetSeasonAsync(1, 2, Ct);

        Assert.Single(_tmdb.SeasonFetches);
    }

    // ---- when the source cannot answer ----------------------------------------------------------

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    [InlineData(UnavailableReason.RateLimited)]
    [InlineData(UnavailableReason.ServerError)]
    public async Task WhenTheSourceCannotAnswer_AStaleCopyIsServed(UnavailableReason reason)
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true, rating: 7.5));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromDays(2));
        _tmdb.Unavailable = reason;

        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(7.5, title.Rating);
    }

    [Fact]
    public async Task WithNothingCached_AnUnavailableSourceThrows()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;

        var ex = await Assert.ThrowsAsync<MetadataUnavailableException>(() => _cache.GetTitleAsync(1, TitleKind.Show, Ct));

        Assert.Equal(UnavailableReason.Offline, ex.Reason);
    }

    // ---- the two scopes -------------------------------------------------------------------------

    [Fact]
    public async Task ATitleOpenedFromSearch_StaysOutOfTheLibraryTables()
    {
        _tmdb.OnTitle(Show(1, ongoing: false));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        using var connection = _db.Open();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM titles"));
        Assert.NotNull(_store.GetTitle(CacheScope.Search, 1, TitleKind.Show));
        Assert.Null(_store.GetTitle(CacheScope.Library, 1, TitleKind.Show));
    }

    [Fact]
    public async Task ATitleInTheLibrary_IsStoredInTheLibraryScope()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.NotNull(_store.GetTitle(CacheScope.Library, 1, TitleKind.Show));
        Assert.Null(_store.GetTitle(CacheScope.Search, 1, TitleKind.Show));
    }

    [Fact]
    public async Task ASearchEntry_IsPromotedWhenItsTitleJoinsTheLibrary_WithoutARefetch()
    {
        _tmdb.OnTitle(Show(1, ongoing: false));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        InLibrary(1);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Single(_tmdb.TitleFetches);
        Assert.NotNull(_store.GetTitle(CacheScope.Library, 1, TitleKind.Show));
        Assert.Null(_store.GetTitle(CacheScope.Search, 1, TitleKind.Show));
    }

    [Fact]
    public async Task ExpiredSearchRows_GoOnTheNextSearchWrite_ButLibraryRowsStay()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false)).OnTitle(Show(2, ongoing: false)).OnTitle(Show(3, ongoing: false));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetTitleAsync(2, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromDays(2));

        await _cache.GetTitleAsync(3, TitleKind.Show, Ct);

        Assert.Null(_store.GetTitle(CacheScope.Search, 2, TitleKind.Show));
        Assert.NotNull(_store.GetTitle(CacheScope.Search, 3, TitleKind.Show));
        Assert.NotNull(_store.GetTitle(CacheScope.Library, 1, TitleKind.Show));
    }

    // ---- the rating source ----------------------------------------------------------------------

    [Fact]
    public async Task FlippingTheSource_ChangesTheRating_WithoutFetching()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0));
        _imdb.OnTitle("tt100", 8.1, 5000);
        var imdbMode = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        _source = RatingSource.Tmdb;
        var tmdbMode = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(8.1, imdbMode.Rating);
        Assert.Equal(7.0, tmdbMode.Rating);
        Assert.Equal(8.1, tmdbMode.ImdbRating);
        Assert.Single(_tmdb.TitleFetches);
        Assert.Single(_imdb.TitleCalls);
    }

    [Fact]
    public async Task InTmdbMode_NoImdbRequestIsMade()
    {
        _tmdb.OnTitle(Show(1, ongoing: false));
        _imdb.OnTitle("tt100", 8.1);

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Empty(_imdb.TitleCalls);
    }

    [Fact]
    public async Task InImdbMode_WithNoImdbData_TheTmdbRatingStays()
    {
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0));

        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(7.0, title.Rating);
        Assert.Null(title.ImdbRating);
    }

    [Theory]
    [InlineData(UnavailableReason.NoKey)]
    [InlineData(UnavailableReason.KeyRejected)]
    [InlineData(UnavailableReason.RateLimited)]
    [InlineData(UnavailableReason.Offline)]
    public async Task InImdbMode_AFailingLookup_StillGivesTheTitleWithItsTmdbRating(UnavailableReason reason)
    {
        _source = RatingSource.Imdb;
        _imdb.Unavailable = reason;
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0));

        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(7.0, title.Rating);
    }

    [Fact]
    public async Task ACachedTitleWithNoImdbData_IsCompleted_WhenTheSourceBecomesImdb_WithoutATmdbRefetch()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0));
        _imdb.OnTitle("tt100", 8.1);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Empty(_imdb.TitleCalls);

        _source = RatingSource.Imdb;
        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(8.1, title.Rating);
        Assert.Single(_tmdb.TitleFetches);
        Assert.Single(_imdb.TitleCalls);
    }

    [Fact]
    public async Task ATitleIMDbHasNoRatingFor_IsNotAskedAboutAgain()
    {
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Single(_imdb.TitleCalls);
    }

    [Fact]
    public async Task SeasonRatings_FollowTheSource_PerEpisode_AndMissingOnesKeepTheTmdbValue()
    {
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Season(1, (1, 6.0), (2, 6.5)));
        _imdb.OnSeason("tt100", 1, (1, 9.0));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        var imdbMode = await _cache.GetSeasonAsync(1, 1, Ct);
        _source = RatingSource.Tmdb;
        var tmdbMode = await _cache.GetSeasonAsync(1, 1, Ct);

        Assert.Equal([9.0, 6.5], imdbMode.Episodes.Select(e => e.Rating));
        Assert.Equal([6.0, 6.5], tmdbMode.Episodes.Select(e => e.Rating));
    }

    // TMDB lists each 11-minute segment, IMDb each half-hour holding two of them (SpongeBob SquarePants).
    private static SeasonDetails Segments() => new(1,
    [
        new EpisodeDetails(1, 1, "Fear of a Krabby Patty", 11, new DateOnly(2005, 5, 6), Rating: 9.1, VoteCount: 10),
        new EpisodeDetails(1, 2, "Shell of a Man", 11, new DateOnly(2005, 5, 6), Rating: 7.8, VoteCount: 10),
        new EpisodeDetails(1, 3, "The Lost Mattress", 11, new DateOnly(2005, 5, 13), Rating: 8.7, VoteCount: 10),
        new EpisodeDetails(1, 4, "Krabs vs. Plankton", 11, new DateOnly(2005, 5, 13), Rating: 9.2, VoteCount: 10),
    ]);

    private void HalfHours() => _imdb.OnSeason("tt100", 1, (1, 7.9), (2, 8.6)).OnEpisodeList("tt100", 1,
        new ImdbListedEpisode(1, "Fear of a Krabby Patty/Shell of a Man", new DateOnly(2005, 5, 6)),
        new ImdbListedEpisode(2, "The Lost Mattress/Krabs vs. Plankton", new DateOnly(2005, 5, 13)));

    [Fact]
    public async Task SegmentsTmdbListsApart_TakeTheRatingOfTheirImdbEpisode_ListedOnce()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Segments());
        HalfHours();
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        var season = await _cache.GetSeasonAsync(1, 1, Ct);
        await _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct);
        var refreshed = await _cache.GetSeasonAsync(1, 1, Ct);

        Assert.Equal([7.9, 7.9, 8.6, 8.6], season.Episodes.Select(e => e.ImdbRating));
        Assert.Equal([7.9, 7.9, 8.6, 8.6], refreshed.Episodes.Select(e => e.ImdbRating));
        Assert.Single(_imdb.ListCalls); // the refresh kept the numbers it found
    }

    [Fact]
    public async Task SegmentsStoredWithRatingsByNumber_AreRenumberedAtTheWeeklyRecheck_AsBackgroundWork()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Segments());
        _imdb.OnSeason("tt100", 1, (1, 7.9), (2, 8.6)); // no list: OMDb has no key yet
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Equal([7.9, 8.6, null, null], (await _cache.GetSeasonAsync(1, 1, Ct)).Episodes.Select(e => e.ImdbRating));

        HalfHours();
        _clock.Advance(TimeSpan.FromDays(7));
        var season = await _cache.GetSeasonAsync(1, 1, Ct);

        Assert.Equal([7.9, 7.9, 8.6, 8.6], season.Episodes.Select(e => e.ImdbRating));
        Assert.True(_imdb.ListCalls[^1].Background);
    }

    [Fact]
    public async Task APartialImdbRefresh_KeepsThePreviousScoreForTheOmittedEpisode()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Season(1));
        _imdb.OnSeason("tt100", 1, (1, 8.4), (2, 8.7));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);

        _imdb.OnSeason("tt100", 1, (2, 8.8));
        await _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct);
        var season = await _cache.GetSeasonAsync(1, 1, Ct);

        Assert.Equal([8.4, 8.8], season.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public async Task AnIncompleteCachedSeason_ChecksImdbAgainTheNextDayWithoutFetchingTmdb()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Season(1));
        _imdb.OnSeason("tt100", 1, (2, 8.7));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);

        _imdb.OnSeason("tt100", 1, (1, 8.4), (2, 8.7));
        Assert.Null((await _cache.GetSeasonAsync(1, 1, Ct)).Episodes[0].ImdbRating);
        _clock.Advance(TimeSpan.FromDays(1));
        var season = await _cache.GetSeasonAsync(1, 1, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        await _cache.GetSeasonAsync(1, 1, Ct);

        Assert.Equal(8.4, season.Episodes[0].ImdbRating);
        Assert.Equal(2, _imdb.SeasonCalls.Count);
        Assert.Single(_tmdb.SeasonFetches);
    }

    // A season stored with IMDb scores for all but episode 1, which TMDB has votes for.
    private async Task StoreSeasonWithAGap(int season, DateOnly? aired)
    {
        _tmdb.OnSeason(1, new SeasonDetails(season,
        [
            new EpisodeDetails(season, 1, "E1", 50, aired, Rating: 6.0, VoteCount: 10),
            new EpisodeDetails(season, 2, "E2", 50, aired, Rating: 6.5, VoteCount: 10),
        ]));
        _imdb.OnSeason("tt100", season, (2, 8.7));
        await _cache.GetSeasonAsync(1, season, Ct);
    }

    [Fact]
    public async Task AnIncompleteSeasonOfOldEpisodes_ChecksImdbAgainOnlyAfterAWeek()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await StoreSeasonWithAGap(1, DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime).AddDays(-MetadataCache.NewEpisodeDays - 1));
        _imdb.OnSeason("tt100", 1, (1, 8.4), (2, 8.7));

        _clock.Advance(TimeSpan.FromDays(6));
        Assert.Null((await _cache.GetSeasonAsync(1, 1, Ct)).Episodes[0].ImdbRating);
        Assert.Single(_imdb.SeasonAttempts);

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(8.4, (await _cache.GetSeasonAsync(1, 1, Ct)).Episodes[0].ImdbRating);
        Assert.Equal([(1, false), (1, true)], _imdb.SeasonAttempts); // the first look is the viewer's, the second background work
        Assert.Single(_tmdb.SeasonFetches);
    }

    [Fact]
    public async Task ARecheckOmdbRefuses_ShowsTheStoredSeasons_AsksForNoOtherSeason_AndLogsNothingOfItsOwn()
    {
        var hub = new ActivityHub();
        var cache = new MetadataCache(_tmdb, _store, (id, _) => _library.Contains(id), () => _source, _imdb, _clock, hub: hub);
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false, seasons: Enumerable.Range(1, 26).ToArray()));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        for (var season = 1; season <= 26; season++) await StoreSeasonWithAGap(season, aired: null);
        _imdb.SeasonAttempts.Clear();

        _clock.Advance(TimeSpan.FromDays(1));
        _imdb.Unavailable = UnavailableReason.RateLimited;
        _imdb.RetryAt = _clock.GetUtcNow() + TimeSpan.FromHours(2);
        var seasons = new List<SeasonDetails>();
        for (var season = 1; season <= 26; season++) seasons.Add(await cache.GetSeasonAsync(1, season, Ct));

        Assert.Equal([(1, true)], _imdb.SeasonAttempts);
        Assert.All(seasons, s =>
        {
            Assert.Null(s.RatingsIssue);
            Assert.Equal([null, 8.7], s.Episodes.Select(e => e.ImdbRating));
        });
        Assert.Empty(hub.Recent);

        _imdb.Unavailable = null;
        _clock.Advance(TimeSpan.FromHours(1));
        await cache.GetSeasonAsync(1, 2, Ct);
        Assert.Single(_imdb.SeasonAttempts); // OMDb said two hours

        _clock.Advance(TimeSpan.FromHours(1));
        await cache.GetSeasonAsync(1, 2, Ct);
        Assert.Equal([(1, true), (2, true)], _imdb.SeasonAttempts);
    }

    [Fact]
    public async Task SeasonsWhoseFirstImdbLookupFails_LogOneLineForTheShow_GoneOnceImdbAnswers()
    {
        var hub = new ActivityHub();
        var cache = new MetadataCache(_tmdb, _store, (id, _) => _library.Contains(id), () => _source, _imdb, _clock, hub: hub);
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Season(1)).OnSeason(1, Season(2));
        await cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await cache.GetSeasonAsync(1, 1, Ct); // stored in TMDB mode, so IMDb was never asked
        await cache.GetSeasonAsync(1, 2, Ct);

        _source = RatingSource.Imdb;
        _imdb.Unavailable = UnavailableReason.ServerError;
        var first = await cache.GetSeasonAsync(1, 1, Ct);
        var second = await cache.GetSeasonAsync(1, 2, Ct);

        Assert.Equal(SeasonRatingsIssue.ImdbUnavailable, first.RatingsIssue);
        Assert.Equal(SeasonRatingsIssue.ImdbUnavailable, second.RatingsIssue);
        var line = Assert.Single(hub.Recent);
        Assert.Equal("Couldn't load IMDb ratings for Show.", line.Message);

        _imdb.Unavailable = null;
        _imdb.OnSeason("tt100", 1, (1, 8.4));
        Assert.Null((await cache.GetSeasonAsync(1, 1, Ct)).RatingsIssue);
        Assert.Empty(hub.Recent);
    }

    [Theory]
    [InlineData(UnavailableReason.RateLimited)]
    [InlineData(UnavailableReason.KeyRejected)]
    [InlineData(UnavailableReason.NoKey)]
    [InlineData(UnavailableReason.Offline)]
    public async Task AConditionThatHoldsForEveryTitle_LogsNoLinePerTitle(UnavailableReason reason)
    {
        var hub = new ActivityHub();
        var cache = new MetadataCache(_tmdb, _store, (id, _) => _library.Contains(id), () => RatingSource.Imdb, _imdb, _clock, hub: hub);
        _imdb.Unavailable = reason;
        for (var id = 1; id <= 5; id++)
        {
            InLibrary(id);
            _tmdb.OnTitle(Show(id, ongoing: true)).OnSeason(id, Season(1));
            await cache.GetTitleAsync(id, TitleKind.Show, Ct);
            Assert.Equal(SeasonRatingsIssue.ImdbUnavailable, (await cache.GetSeasonAsync(id, 1, Ct)).RatingsIssue);
        }

        // The stale copies are served the same way when the title source is the one that cannot answer.
        _clock.Advance(TimeSpan.FromDays(2));
        _tmdb.Unavailable = reason;
        for (var id = 1; id <= 5; id++) await cache.GetTitleAsync(id, TitleKind.Show, Ct);

        Assert.Empty(hub.Recent); // the client, or the job that waits, reports the condition once
    }

    [Fact]
    public async Task ASourceThatStopsAnswering_LogsOneStoredDetailsLineForTheShow_GoneAfterTheNextFetch()
    {
        var hub = new ActivityHub();
        var cache = new MetadataCache(_tmdb, _store, (id, _) => _library.Contains(id), () => _source, _imdb, _clock, hub: hub);
        _tmdb.OnTitle(Show(1, ongoing: true)).OnSeason(1, Season(1)).OnSeason(1, Season(2));
        await cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await cache.GetSeasonAsync(1, 1, Ct);
        await cache.GetSeasonAsync(1, 2, Ct);

        _clock.Advance(TimeSpan.FromDays(2));
        _tmdb.Unavailable = UnavailableReason.ServerError;
        await cache.GetTitleAsync(1, TitleKind.Show, Ct);
        Assert.Equal(SeasonRatingsIssue.RefreshFailed, (await cache.GetSeasonAsync(1, 1, Ct)).RatingsIssue);
        await cache.GetSeasonAsync(1, 2, Ct);

        Assert.Equal("Showing stored details for Show.", Assert.Single(hub.Recent).Message);

        _tmdb.Unavailable = null;
        await cache.GetSeasonAsync(1, 1, Ct);
        Assert.Empty(hub.Recent);
    }

    [Fact]
    public async Task SearchAny_UsesTheCachedImdbRating_AndTheTmdbOneOtherwise_WithoutAskingImdb()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false) with { Facts = new([], [], [], EpisodeCount: 19) }).OnSearchAny("show",
            new SearchCandidate(1, TitleKind.Show, "Show", null, 2011, 5, 7.0, null, null),
            new SearchCandidate(9, TitleKind.Show, "Other", null, 2012, 5, 6.0, null, null));
        _imdb.OnTitle("tt100", 8.1);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _imdb.TitleCalls.Clear();

        var found = await _cache.SearchAnyAsync("show", Ct);

        Assert.Equal([8.1, 6.0], found.Select(c => c.Rating));
        Assert.Equal(19, found[0].ShowEpisodes);
        Assert.Null(found[1].ShowEpisodes);
        Assert.Empty(_imdb.TitleCalls);
    }

    [Fact]
    public async Task SearchAny_InTmdbMode_ChangesNothing()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSearchAny("show",
            new SearchCandidate(1, TitleKind.Show, "Show", null, 2011, 5, 7.0, null, null));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        var found = await _cache.SearchAnyAsync("show", Ct);

        Assert.Equal(7.0, Assert.Single(found).Rating);
    }

    // ---- refresh --------------------------------------------------------------------------------

    [Fact]
    public async Task Refresh_Full_RefetchesTheTitleAndEveryCachedSeason_AndMovesUpdatedAt()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false)).OnSeason(1, Season(1)).OnSeason(1, Season(2));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);
        await _cache.GetSeasonAsync(1, 2, Ct);
        _clock.Advance(TimeSpan.FromDays(10));
        var before = _clock.GetUtcNow();

        var result = await _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct);

        Assert.Equal(2, _tmdb.TitleFetches.Count);
        Assert.Equal([(1, 1), (1, 2), (1, 1), (1, 2)], _tmdb.SeasonFetches);
        Assert.Equal([1, 2], result.Seasons.Select(s => s.Season));
        Assert.Equal(before, _cache.UpdatedAt(1, TitleKind.Show));
        Assert.Equal(before, result.Details.FetchedAt);
    }

    [Fact]
    public async Task Refresh_Partial_RefetchesTheTitleAndTheNewestCachedSeasonOnly()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true)).OnSeason(1, Season(1)).OnSeason(1, Aired(Season(2)));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);
        await _cache.GetSeasonAsync(1, 2, Ct);
        _tmdb.SeasonFetches.Clear();

        var result = await _cache.RefreshAsync(1, TitleKind.Show, full: false, Ct);

        Assert.Equal([(1, 2)], _tmdb.SeasonFetches);
        Assert.Equal([2], result.Seasons.Select(s => s.Season));
    }

    [Fact]
    public async Task Refresh_RereadsTheStatus_AFinishedShowThatReturnsIsCheckedDailyAgain()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _tmdb.OnTitle(Show(1, ongoing: true));

        await _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct);
        _clock.Advance(TimeSpan.FromHours(25));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(3, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task Refresh_RereadsTheStatus_AnOngoingShowThatEndsStopsBeingChecked()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _tmdb.OnTitle(Show(1, ongoing: false));

        await _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct);
        _clock.Advance(TimeSpan.FromDays(400));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(2, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task Refresh_ThatFails_WritesNothing_AndKeepsTheUpdatedTime()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true, rating: 7.0)).OnSeason(1, Season(1));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);
        var updated = _cache.UpdatedAt(1, TitleKind.Show);
        _clock.Advance(TimeSpan.FromDays(3));
        _tmdb.OnTitle(Show(1, ongoing: true, rating: 9.9));
        _tmdb.Unavailable = UnavailableReason.Offline;

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct));

        Assert.Equal(updated, _cache.UpdatedAt(1, TitleKind.Show));
        Assert.Equal(7.0, _store.GetTitle(CacheScope.Library, 1, TitleKind.Show)!.Details.Rating);
    }

    [Fact]
    public async Task Refresh_KeepsTheImdbRatingItAlreadyHas_WhenTheSourceIsTmdb()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false));
        _imdb.OnTitle("tt100", 8.1);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        _source = RatingSource.Tmdb;
        await _cache.RefreshAsync(1, TitleKind.Show, full: true, Ct);
        _source = RatingSource.Imdb;
        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(8.1, title.Rating);
    }

    // ---- the daily check ------------------------------------------------------------------------

    [Fact]
    public async Task TheDailyCheck_RefetchesTheTitleAndTheNewestCachedSeason_WhenDue()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true)).OnSeason(1, Season(1)).OnSeason(1, Aired(Season(2)));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);
        await _cache.GetSeasonAsync(1, 2, Ct);
        _tmdb.SeasonFetches.Clear();

        Assert.Null(await _cache.RefreshIfDueAsync(1, TitleKind.Show, Ct)); // fetched a moment ago
        _clock.Advance(TimeSpan.FromHours(25));
        var due = await _cache.RefreshIfDueAsync(1, TitleKind.Show, Ct);

        Assert.NotNull(due);
        Assert.Equal([(1, 2)], _tmdb.SeasonFetches);
    }

    [Fact]
    public async Task TheDailyCheck_IsNotDueForAFinishedShow_NorForATitleThatIsNotCached()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromDays(100));

        Assert.Null(await _cache.RefreshIfDueAsync(1, TitleKind.Show, Ct));
        Assert.Null(await _cache.RefreshIfDueAsync(99, TitleKind.Show, Ct));
    }

    [Fact]
    public async Task TheDailyCheck_OfAShowWithNoSeasons_DoesNotThrow()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: true) with { SeasonNumbers = [] });
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromHours(25));

        var due = await _cache.RefreshIfDueAsync(1, TitleKind.Show, Ct);

        Assert.NotNull(due);
        Assert.Empty(due.Seasons);
    }

    // ---- the updated time and the display ratings -----------------------------------------------

    [Fact]
    public async Task UpdatedAt_IsNullBeforeAFetch_AndTheFetchTimeAfter()
    {
        _tmdb.OnTitle(Show(1, ongoing: false));
        Assert.Null(_cache.UpdatedAt(1, TitleKind.Show));

        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal(_clock.GetUtcNow(), _cache.UpdatedAt(1, TitleKind.Show));
        Assert.Equal(_clock.GetUtcNow(), title.FetchedAt);
    }

    [Fact]
    public async Task StoredRatings_GiveBothRatings_ForLibraryTitlesOnly()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0)).OnTitle(Show(2, ongoing: false, rating: 6.0));
        _imdb.OnTitle("tt100", 8.1);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetTitleAsync(2, TitleKind.Show, Ct);

        Assert.Equal([(1, TitleKind.Show, (double?)7.0, (double?)8.1)], _cache.StoredRatings());
    }

    // ---- which rating leads ---------------------------------------------------------------------

    [Fact]
    public async Task TheShownRating_SaysWhoseItIs_AndBothAreKept()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0));
        _imdb.OnTitle("tt100", 8.1);

        var imdbFirst = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _source = RatingSource.Tmdb;
        var tmdbFirst = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal((8.1, RatingSource.Imdb, 7.0, 8.1), (imdbFirst.Rating, imdbFirst.RatingFrom, imdbFirst.TmdbRating, imdbFirst.ImdbRating));
        Assert.Equal((7.0, RatingSource.Tmdb, 7.0, 8.1), (tmdbFirst.Rating, tmdbFirst.RatingFrom, tmdbFirst.TmdbRating, tmdbFirst.ImdbRating));
    }

    [Fact]
    public async Task ATitleOnlyImdbRated_ShowsThatRating_WhateverLeads()
    {
        InLibrary(1);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(1, ongoing: false, rating: null));
        _imdb.OnTitle("tt100", 8.1);
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        _source = RatingSource.Tmdb;
        var title = await _cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal((8.1, RatingSource.Imdb), (title.Rating, title.RatingFrom));
    }

    [Fact]
    public async Task ATitleReadFromOmdb_BringsItsImdbRating_WithNoSecondRequest()
    {
        InLibrary(-100);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(-100, ongoing: false, rating: null) with { ImdbRating = 8.0 });

        var title = await _cache.GetTitleAsync(-100, TitleKind.Show, Ct);

        Assert.Empty(_imdb.TitleCalls);
        Assert.Equal((8.0, RatingSource.Imdb), (title.Rating, title.RatingFrom));
        Assert.Empty(_cache.MissingImdb());
    }

    [Fact]
    public async Task AnImdbKeyedTitleThatTmdbAnswered_GetsItsImdbRatingLookedUp()
    {
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(new TitleDetails(-113277, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, [],
            ImdbId: "tt0113277", From: TitleSource.Tmdb));
        _imdb.OnTitle("tt0113277", 8.3, 700_000);

        var title = await _cache.GetTitleAsync(-113277, TitleKind.Movie, Ct);

        Assert.Equal(8.3, title.ImdbRating);
        Assert.Equal(["tt0113277"], _imdb.TitleCalls);
    }

    [Fact]
    public async Task ATitleOmdbAnswered_IsNotLookedUpAgain_WhateverItsKey()
    {
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, [],
            ImdbId: "tt0113277", ImdbRating: 8.3, From: TitleSource.Tmdb | TitleSource.Omdb));

        var title = await _cache.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(8.3, title.ImdbRating);
        Assert.Empty(_imdb.TitleCalls);
    }

    [Fact]
    public async Task ASeasonTmdbAnsweredForAnImdbKeyedShow_GetsItsImdbScoresLookedUp()
    {
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Show(-100, ongoing: false) with { From = TitleSource.Tmdb })
            .OnSeason(-100, Season(1) with { From = TitleSource.Tmdb });
        _imdb.OnTitle("tt100", 8.1).OnSeason("tt100", 1, (1, 9.0));
        await _cache.GetTitleAsync(-100, TitleKind.Show, Ct);

        var season = await _cache.GetSeasonAsync(-100, 1, Ct);

        Assert.Equal(9.0, season.Episodes[0].ImdbRating);
        Assert.Equal([("tt100", 1)], _imdb.SeasonCalls);
    }

    [Fact]
    public async Task StoredWithoutImdb_TitlesAndSeasons_AreListed_AndCompletedOneByOne()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0)).OnSeason(1, Season(1));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);
        Assert.Empty(_imdb.TitleCalls); // TMDB leads and no OMDb key: nothing was looked up

        Assert.Equal([(1, TitleKind.Show, (int?)null), (1, TitleKind.Show, (int?)1)], _cache.MissingImdb());

        _source = RatingSource.Imdb;
        _imdb.OnTitle("tt100", 8.1).OnSeason("tt100", 1, (1, 9.0));
        Assert.Null(await _cache.CompleteImdbAsync(1, TitleKind.Show, null, Ct));
        Assert.Null(await _cache.CompleteImdbAsync(1, TitleKind.Show, 1, Ct));

        Assert.Empty(_cache.MissingImdb());
        Assert.Single(_tmdb.TitleFetches); // TMDB was not asked again
        Assert.Equal(9.0, (await _cache.GetSeasonAsync(1, 1, Ct)).Episodes[0].ImdbRating);
    }

    [Fact]
    public async Task CompletingImdb_WhenOmdbCannotAnswer_SaysSo_AndListsItStill()
    {
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false));
        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        _source = RatingSource.Imdb;
        _imdb.Unavailable = UnavailableReason.RateLimited;

        Assert.Equal(UnavailableReason.RateLimited, (await _cache.CompleteImdbAsync(1, TitleKind.Show, null, Ct))?.Reason);
        Assert.Single(_cache.MissingImdb());
    }

    [Fact]
    public async Task WithAnOmdbKey_ImdbRatingsAreFetched_EvenWhileTmdbLeads()
    {
        var cache = new MetadataCache(_tmdb, _store, (id, _) => _library.Contains(id), () => RatingSource.Tmdb, _imdb, _clock,
            imdbWanted: () => true);
        InLibrary(1);
        _tmdb.OnTitle(Show(1, ongoing: false, rating: 7.0));
        _imdb.OnTitle("tt100", 8.1);

        var title = await cache.GetTitleAsync(1, TitleKind.Show, Ct);

        Assert.Equal((7.0, RatingSource.Tmdb, 8.1), (title.Rating, title.RatingFrom, title.ImdbRating));
    }

    // ---- numbering ------------------------------------------------------------------------------

    private static ShowNumbering Numbering(string name) => new([new SeasonNames(2, [name])], []);

    [Fact]
    public async Task Numbering_IsFetchedOnce_AndServedFromStorageForAMonth()
    {
        _tmdb.Numberings[7] = Numbering("Arc");

        await _cache.GetNumberingAsync(7, Ct);
        _clock.Advance(MetadataCache.NumberingLifetime - TimeSpan.FromHours(1));
        var again = await _cache.GetNumberingAsync(7, Ct);

        Assert.Single(_tmdb.NumberingFetches);
        Assert.Equal("Arc", again!.Seasons.Single().Names.Single());
    }

    [Fact]
    public async Task Numbering_OlderThanAMonth_IsAskedForAgain()
    {
        _tmdb.Numberings[7] = Numbering("Arc");
        await _cache.GetNumberingAsync(7, Ct);

        _tmdb.Numberings[7] = Numbering("Renamed arc");
        _clock.Advance(MetadataCache.NumberingLifetime + TimeSpan.FromHours(1));
        var renewed = await _cache.GetNumberingAsync(7, Ct);

        Assert.Equal(2, _tmdb.NumberingFetches.Count);
        Assert.Equal("Renamed arc", renewed!.Seasons.Single().Names.Single());
    }

    [Fact]
    public async Task Numbering_SourceOutOfReach_ServesTheOlderCopy()
    {
        _tmdb.Numberings[7] = Numbering("Arc");
        await _cache.GetNumberingAsync(7, Ct);
        _clock.Advance(MetadataCache.NumberingLifetime + TimeSpan.FromHours(1));

        _tmdb.Unavailable = UnavailableReason.Offline;
        var stored = await _cache.GetNumberingAsync(7, Ct);

        Assert.Equal("Arc", stored!.Seasons.Single().Names.Single());
    }

    [Fact]
    public async Task Numbering_NeverStoredAndOutOfReach_Throws()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => _cache.GetNumberingAsync(7, Ct));
    }

    // ---- a TMDB title OMDb only filled ------------------------------------------------------------

    private static TitleDetails Filled(TitleDetails title) =>
        title with { From = TitleSource.Tmdb | TitleSource.Omdb, ImdbRating = 8.0, ImdbVotes = 100 };

    [Fact]
    public async Task ATitleOmdbFilled_KeepsTheFilesRating_AndTakesOmdbsWithoutOne()
    {
        InLibrary(2);
        _source = RatingSource.Imdb;
        _tmdb.OnTitle(Filled(Movie(2)));

        Assert.Equal((8.0, 100), ImdbOf(await _cache.GetTitleAsync(2, TitleKind.Movie, Ct)));

        _imdb.Local = new ImdbRating(8.4, 5000);
        Assert.Equal((8.4, 5000), ImdbOf((await _cache.RefreshAsync(2, TitleKind.Movie, full: false, Ct)).Details));
        Assert.Empty(_imdb.TitleCalls);

        static (double?, int) ImdbOf(TitleDetails title) => (title.ImdbRating, title.ImdbVotes);
    }

    // OMDb sent the show's rating along with its fields. Its seasons still come from TMDB, without IMDb's scores.
    [Fact]
    public async Task TheSeasonsOfAShowOmdbFilled_StillMissTheirImdbRatings()
    {
        InLibrary(1);
        _tmdb.OnTitle(Filled(Show(1, ongoing: false))).OnSeason(1, Season(1));

        await _cache.GetTitleAsync(1, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(1, 1, Ct);

        Assert.Equal([(1, TitleKind.Show, (int?)1)], _cache.MissingImdb());
    }
}
