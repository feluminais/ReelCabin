using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

public class TmdbClientTests
{
    private const string V3Key = "0123456789abcdef0123456789abcdef";
    private const string BearerKey = "eyJhbGciOiJIUzI1NiJ9.eyJhdWQiOiJ0ZXN0In0.c2lnbmF0dXJl";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed record Rig(TmdbClient Client, ActivityHub Hub, FakeClock Clock);

    private static Rig Build(HttpMessageHandler handler, string? key = V3Key)
    {
        var hub = new ActivityHub();
        var clock = new FakeClock();
        var client = new TmdbClient(new HttpClient(handler), () => key, hub, clock);
        return new Rig(client, hub, clock);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<MetadataUnavailableException> Unavailable(Func<Task> call) =>
        await Assert.ThrowsAsync<MetadataUnavailableException>(call);

    // --- mapping ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(TitleKind.Movie, "/3/movie/5/images")]
    [InlineData(TitleKind.Show, "/3/tv/5/images")]
    public async Task Posters_AsksForEnglishAndUntaggedOnes_AndKeepsPlainNames(TitleKind kind, string path)
    {
        Uri? asked = null;
        var rig = Build(new StubHandler((_, request) =>
        {
            asked = request.RequestUri;
            return Json("""
                {"id":5,"posters":[{"file_path":"/first.jpg"},{"file_path":"/../x.jpg"},{"file_path":null},
                 {"file_path":"/first.jpg"},{"file_path":"/vector.svg"},{"file_path":"/second.png"}],"backdrops":[{"file_path":"/b.jpg"}]}
                """);
        }));

        var posters = await rig.Client.GetPostersAsync(5, kind, Ct);

        Assert.Equal(["/first.jpg", "/second.png"], posters);
        Assert.Equal(path, asked!.AbsolutePath);
        Assert.Contains("include_image_language=en%2Cnull", asked.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Posters_StopAtSixty_AndATitleWithNoneGivesNone()
    {
        var many = string.Join(',', Enumerable.Range(0, 90).Select(i => $$"""{"file_path":"/p{{i}}.jpg"}"""));
        var rig = Build(new StubHandler((call, _) => call == 1 ? Json($$"""{"posters":[{{many}}]}""") : Json("""{"id":5}""")));

        Assert.Equal(60, (await rig.Client.GetPostersAsync(5, TitleKind.Movie, Ct)).Count);
        Assert.Empty(await rig.Client.GetPostersAsync(5, TitleKind.Movie, Ct));
    }

    [Fact]
    public async Task Search_MapsCandidates()
    {
        var rig = Build(new FixtureHandler());

        var results = await rig.Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);

        Assert.Equal(2, results.Count);
        Assert.Equal(
            new SearchCandidate(438631, TitleKind.Movie, "Dune", "Dune", 2021, 87.123, 7.8,
                "/d5NXSklXo0qyIYkgV94XAgMIckC.jpg",
                "Paul Atreides, a brilliant and gifted young man born into a great destiny, must travel to the most dangerous planet in the universe.",
                VoteCount: 11000),
            results[0]);

        // Empty release date, no poster, no votes: all become null rather than "" or 0.
        var sparse = results[1];
        Assert.Null(sparse.Year);
        Assert.Null(sparse.Rating);
        Assert.Null(sparse.PosterPath);
        Assert.Null(sparse.Overview);
        Assert.Equal(0, sparse.VoteCount);
    }

    [Fact]
    public async Task Search_Show_UsesTvEndpointAndFirstAirDateYear()
    {
        var handler = new FixtureHandler();
        var rig = Build(handler);

        var results = await rig.Client.SearchAsync("Game of Thrones", 2011, TitleKind.Show, Ct);

        var show = Assert.Single(results);
        Assert.Equal((1399, TitleKind.Show, "Game of Thrones", 2011), (show.TmdbId, show.Kind, show.Name, show.Year));
        Assert.Equal("/3/search/tv", handler.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Discover_UsesGenreAndInclusiveDateRange_AndCachesGenreLists()
    {
        var requests = new List<Uri>();
        var rig = Build(new StubHandler((_, request) =>
        {
            requests.Add(request.RequestUri!);
            return request.RequestUri!.AbsolutePath switch
            {
                "/3/genre/movie/list" => Json("""{"genres":[{"id":35,"name":"Comedy"}]}"""),
                "/3/genre/tv/list" => Json("""{"genres":[{"id":35,"name":"Comedy"}]}"""),
                _ => Json("""{"results":[{"id":10,"title":"Example","release_date":"1995-01-01"}]}""")
            };
        }));

        var genres = await rig.Client.GetGenresAsync(Ct);
        var results = await rig.Client.DiscoverAsync(TitleKind.Movie,
            new DiscoverQuery(new TitleFilter(Genre: "Comedy", YearFrom: 1995, YearTo: 2004)), Ct);

        Assert.Equal(2, genres.Count);
        Assert.Equal("Example", Assert.Single(results.Titles).Name);
        Assert.Equal(3, requests.Count); // genre lists are fetched once each
        var request = requests[^1];
        Assert.Equal("/3/discover/movie", request.AbsolutePath);
        Assert.Contains("with_genres=35", request.Query, StringComparison.Ordinal);
        Assert.Contains("primary_release_date.gte=1995-01-01", Uri.UnescapeDataString(request.Query), StringComparison.Ordinal);
        Assert.Contains("primary_release_date.lte=2004-12-31", Uri.UnescapeDataString(request.Query), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discover_DecadeUsesTvAirDates_AndRejectsAnEmptyIntersection()
    {
        var requests = new List<Uri>();
        var rig = Build(new StubHandler((_, request) =>
        {
            requests.Add(request.RequestUri!);
            return request.RequestUri!.AbsolutePath switch
            {
                "/3/genre/movie/list" or "/3/genre/tv/list" => Json("""{"genres":[]}"""),
                _ => Json("""{"results":[]}""")
            };
        }));

        await rig.Client.DiscoverAsync(TitleKind.Show, new DiscoverQuery(new TitleFilter(Decade: 1990)), Ct);
        await rig.Client.DiscoverAsync(TitleKind.Show, new DiscoverQuery(new TitleFilter(Decade: 1990, YearFrom: 2000)), Ct);

        Assert.Equal("/3/discover/tv", requests[^1].AbsolutePath);
        Assert.Contains("first_air_date.gte=1990-01-01", Uri.UnescapeDataString(requests[^1].Query), StringComparison.Ordinal);
        Assert.Contains("first_air_date.lte=1999-12-31", Uri.UnescapeDataString(requests[^1].Query), StringComparison.Ordinal);
        Assert.Single(requests); // the reversed decade/year intersection makes no request
    }

    [Fact]
    public async Task Discover_DirectorUsesActualCreditsForShows_AndAppliesTextAndYears()
    {
        var requests = new List<Uri>();
        var rig = Build(new StubHandler((_, request) =>
        {
            requests.Add(request.RequestUri!);
            return Json("""
                {"cast":[],"crew":[
                  {"id":1,"media_type":"tv","name":"Wanted","first_air_date":"1995-01-01","job":"Director"},
                  {"id":2,"media_type":"tv","name":"Other","first_air_date":"1995-01-01","job":"Director"},
                  {"id":3,"media_type":"tv","name":"Wanted Later","first_air_date":"2010-01-01","job":"Director"},
                  {"id":4,"media_type":"tv","name":"Wanted Crew","first_air_date":"1995-01-01","job":"Writer"}]}
                """);
        }));

        var results = await rig.Client.DiscoverAsync(TitleKind.Show,
            new DiscoverQuery(new TitleFilter(Text: "Wanted", Director: "Person", YearFrom: 1990, YearTo: 1999), 7, Directing: true), Ct);

        Assert.Equal("Wanted", Assert.Single(results.Titles).Name);
        Assert.Equal("/3/person/7/combined_credits", Assert.Single(requests).AbsolutePath);
    }

    [Fact]
    public async Task SearchAny_UsesMultiEndpoint_AndDropsPeople()
    {
        var handler = new FixtureHandler();
        var rig = Build(handler);

        var results = await rig.Client.SearchAnyAsync("ford", Ct);

        Assert.Equal([(603, TitleKind.Movie, "Ford v Ferrari"), (1399, TitleKind.Show, "Fordland")],
            results.Select(r => (r.TmdbId, r.Kind, r.Name)));
        Assert.Equal("Le Mans '66", results[0].OriginalName);
        Assert.Equal("/3/search/multi", handler.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task FindByImdbId_ReturnsMovie_OrNullWhenNothingMatches()
    {
        var rig = Build(new FixtureHandler());

        Assert.Equal((603, TitleKind.Movie), await rig.Client.FindByImdbIdAsync("tt0133093", Ct));
        Assert.Null(await rig.Client.FindByImdbIdAsync("tt0000000", Ct));
    }

    // --- as one of the title sources ---------------------------------------------------------------

    [Fact]
    public async Task ResolveAsync_FindsTheTmdbIdOfAnImdbKeyedTitle()
    {
        Uri? asked = null;
        var rig = Build(new StubHandler((_, request) =>
        {
            asked = request.RequestUri;
            return Json("""{"movie_results":[],"tv_results":[{"id":1399,"name":"Game of Thrones"}]}""");
        }));

        var ids = await ((ITitleSource)rig.Client).ResolveAsync(TitleIds.Of(-944947, TitleKind.Show), Ct);

        Assert.Equal(new TitleIds(-944947, TitleKind.Show, "tt0944947", 1399), ids);
        Assert.Equal("/3/find/tt0944947", asked!.AbsolutePath);
    }

    // A film and a series can share nothing but the IMDb id typed for one of them: the title keeps its own source.
    [Fact]
    public async Task ResolveAsync_LeavesATitleFoundAsTheOtherKindUnlinked()
    {
        var rig = Build(new StubHandler((_, _) =>
            Json("""{"movie_results":[{"id":1399,"title":"Game of Thrones"}],"tv_results":[]}""")));

        var ids = await ((ITitleSource)rig.Client).ResolveAsync(TitleIds.Of(-944947, TitleKind.Show), Ct);

        Assert.Null(ids.TmdbId);
    }

    [Fact]
    public async Task ResolveAsync_AsksNothing_WhenTheTmdbIdIsKnown()
    {
        var handler = new StubHandler((_, _) => Json("{}"));
        var source = (ITitleSource)Build(handler).Client;

        var ids = await source.ResolveAsync(TitleIds.Of(1399, TitleKind.Show), Ct);

        Assert.Equal(1399, ids.TmdbId);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void ATitleSource_KnowsATitleByItsTmdbId_AndIsOnWithAKey()
    {
        var source = (ITitleSource)Build(new FixtureHandler()).Client;

        Assert.Equal(TitleSource.Tmdb, source.Id);
        Assert.True(source.IsOn);
        Assert.False(((ITitleSource)Build(new FixtureHandler(), key: " ").Client).IsOn);
        Assert.True(source.Knows(new TitleIds(-944947, TitleKind.Show, "tt0944947", 1399)));
        Assert.False(source.Knows(TitleIds.Of(-944947, TitleKind.Show)));
    }

    [Fact]
    public async Task GetTitle_Movie_MapsRuntimeAndYear()
    {
        var rig = Build(new FixtureHandler());

        var title = await rig.Client.GetTitleAsync(438631, TitleKind.Movie, Ct);

        Assert.Equal(TitleKind.Movie, title.Kind);
        Assert.Equal("Dune", title.Name);
        Assert.Equal(2021, title.Year);
        Assert.Null(title.EndYear);
        Assert.Equal(155, title.RuntimeMin);
        Assert.Equal(7.8, title.Rating);
        Assert.Empty(title.SeasonNumbers);
    }

    [Fact]
    public async Task GetTitle_EndedShow_HasEndYearFirstRuntimeAndSeasons()
    {
        var rig = Build(new FixtureHandler());

        var title = await rig.Client.GetTitleAsync(1399, TitleKind.Show, Ct);

        Assert.Equal(TitleKind.Show, title.Kind);
        Assert.Equal((2011, 2019), (title.Year, title.EndYear));
        Assert.Equal(60, title.RuntimeMin);
        Assert.Equal([0, 1, 2], title.SeasonNumbers);
    }

    [Fact]
    public async Task GetTitle_ReturningShow_HasNoEndYearRuntimeOrRating()
    {
        var rig = Build(new FixtureHandler());

        var title = await rig.Client.GetTitleAsync(95396, TitleKind.Show, Ct);

        Assert.Equal(2022, title.Year);
        Assert.Null(title.EndYear);
        Assert.Null(title.RuntimeMin);
        Assert.Null(title.Rating);
    }

    [Theory]
    [InlineData(24, 24)]
    [InlineData(0, null)]
    [InlineData(null, null)]
    public async Task GetTitle_Show_CarriesThePublishedEpisodeTotal(int? supplied, int? expected)
    {
        var payload = $$"""{"id":1399,"name":"Show","number_of_episodes":{{supplied?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}}}""";
        var rig = Build(new StubHandler((_, _) => Json(payload)));

        var title = await rig.Client.GetTitleAsync(1399, TitleKind.Show, Ct);

        Assert.Equal(expected, title.Facts!.EpisodeCount);
    }

    [Fact]
    public async Task GetTitle_Movie_CarriesTheImdbId_AndIsNeverOngoing()
    {
        var rig = Build(new StubHandler((_, _) => Json(
            """{"id":11,"title":"Star Wars","release_date":"1977-05-25","imdb_id":"tt0076759","vote_average":8.2,"vote_count":100}""")));

        var title = await rig.Client.GetTitleAsync(11, TitleKind.Movie, Ct);

        Assert.Equal("tt0076759", title.ImdbId);
        Assert.False(title.Ongoing);
    }

    [Fact]
    public async Task GetTitle_Show_AsksForExternalIds_AndCarriesTheImdbId()
    {
        var requests = new List<Uri>();
        var rig = Build(new StubHandler((_, request) =>
        {
            requests.Add(request.RequestUri!);
            return Json("""{"id":1399,"name":"Game of Thrones","status":"Ended","external_ids":{"imdb_id":"tt0944947"}}""");
        }));

        var title = await rig.Client.GetTitleAsync(1399, TitleKind.Show, Ct);

        Assert.Equal("tt0944947", title.ImdbId);
        Assert.Contains("append_to_response=external_ids%2Caggregate_credits", Assert.Single(requests).Query);
    }

    [Fact]
    public async Task GetTitle_Show_WithoutExternalIds_HasNoImdbId()
    {
        var rig = Build(new StubHandler((_, _) => Json("""{"id":5,"name":"Obscure","status":"Ended"}""")));

        var title = await rig.Client.GetTitleAsync(5, TitleKind.Show, Ct);

        Assert.Null(title.ImdbId);
    }

    [Fact]
    public async Task GetTitle_Show_KeepsCustomSeasonNames_AndDropsGenericOnes()
    {
        var rig = Build(new StubHandler((_, _) => Json(
            """
            {
              "id": 30984,
              "name": "Bleach",
              "seasons": [
                {"season_number": 0, "name": "Specials"},
                {"season_number": 1, "name": "Season 1"},
                {"season_number": 2, "name": "Thousand-Year Blood War"}
              ]
            }
            """)));

        var title = await rig.Client.GetTitleAsync(30984, TitleKind.Show, Ct);

        Assert.Equal([0, 1, 2], title.SeasonNumbers);
        Assert.NotNull(title.SeasonNames);
        Assert.Equal(new Dictionary<int, string> { [2] = "Thousand-Year Blood War" }, title.SeasonNames);
    }

    [Theory]
    [InlineData(2, "Thousand-Year Blood War", "Thousand-Year Blood War")]
    [InlineData(1, "Season 1", null)]
    [InlineData(0, "Specials", null)]
    [InlineData(2, "  ", null)]
    public async Task GetSeason_KeepsCustomName_AndDropsGenericOnes(int number, string raw, string? expected)
    {
        var payload = $$"""{"season_number":{{number}},"name":"{{raw}}","episodes":[]}""";
        var rig = Build(new StubHandler((_, _) => Json(payload)));

        var season = await rig.Client.GetSeasonAsync(30984, number, Ct);

        Assert.Equal(expected, season.Name);
    }

    [Theory]
    [InlineData("Ended", false)]
    [InlineData("Canceled", false)]
    [InlineData("Returning Series", true)]
    [InlineData("In Production", true)]
    [InlineData("Some New Status", true)]
    [InlineData(null, true)]
    public async Task GetTitle_Show_IsOngoing_UnlessTmdbSaysEndedOrCanceled(string? status, bool ongoing)
    {
        var body = status is null
            ? """{"id":7,"name":"Show"}"""
            : $$"""{"id":7,"name":"Show","status":"{{status}}"}""";
        var rig = Build(new StubHandler((_, _) => Json(body)));

        var title = await rig.Client.GetTitleAsync(7, TitleKind.Show, Ct);

        Assert.Equal(ongoing, title.Ongoing);
    }

    [Fact]
    public async Task GetSeason_MapsEpisodes()
    {
        var rig = Build(new FixtureHandler());

        var season = await rig.Client.GetSeasonAsync(1399, 1, Ct);

        Assert.Equal(1, season.Season);
        Assert.Equal(
        [
            new EpisodeDetails(1, 1, "Winter Is Coming", 62, new DateOnly(2011, 4, 17)),
            new EpisodeDetails(1, 2, "The Kingsroad", 56, new DateOnly(2011, 4, 24)),
            new EpisodeDetails(1, 3, "Lord Snow", null, null),
        ], season.Episodes);
    }

    [Fact]
    public async Task GetSeason_KeepsRatingVotesOverviewAndStill_AndNullsWhatNobodyFilledIn()
    {
        var rig = Build(new FixtureHandler());

        var season = await rig.Client.GetSeasonAsync(9001, 1, Ct);

        Assert.Equal(
        [
            new EpisodeDetails(1, 1, "Pilot", 44, new DateOnly(2020, 1, 5), "A town wakes up.", 8.46, 120, "/pilot.jpg"),
            new EpisodeDetails(1, 2, "Unrated", null, null, null, null, 0, null),
        ], season.Episodes);
    }

    // --- request shape ---------------------------------------------------------------------------

    [Fact]
    public async Task BearerVsApiKey_ChosenByShape()
    {
        var plain = new FixtureHandler();
        await Build(plain, V3Key).Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);

        var request = Assert.Single(plain.Requests);
        Assert.Null(request.Authorization);
        Assert.Contains($"api_key={V3Key}", request.Uri.Query);

        var jwt = new FixtureHandler();
        await Build(jwt, BearerKey).Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);

        request = Assert.Single(jwt.Requests);
        Assert.Equal($"Bearer {BearerKey}", request.Authorization);
        Assert.DoesNotContain("api_key", request.Uri.Query);
        Assert.DoesNotContain(BearerKey, request.Uri.ToString());
    }

    [Fact]
    public async Task EveryRequest_AsksForEnglish()
    {
        var handler = new FixtureHandler();
        var rig = Build(handler);

        await rig.Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);
        await rig.Client.SearchAnyAsync("ford", Ct);
        await rig.Client.FindByImdbIdAsync("tt0133093", Ct);
        await rig.Client.GetTitleAsync(438631, TitleKind.Movie, Ct);
        await rig.Client.GetTitleAsync(1399, TitleKind.Show, Ct);
        await rig.Client.GetSeasonAsync(1399, 1, Ct);

        Assert.Equal(6, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Contains("language=en-US", r.Uri.Query));
    }

    // --- failures --------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task NoKey_ThrowsNoKey_WithoutHttpCall(string? key)
    {
        var handler = StubHandler.Status(HttpStatusCode.OK);
        var rig = Build(handler, key);
        rig.Hub.SetKeyState(KeyState.Ok);

        var ex = await Unavailable(() => rig.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct));

        Assert.Equal(new MetadataProblem(UnavailableReason.NoKey, ApiService.Tmdb), ex.Problem);
        Assert.Equal(0, handler.Calls);
        // Titles can come from OMDb, so a call without a TMDB key says nothing about the keys that are set.
        Assert.Equal(KeyState.Ok, rig.Hub.Current.KeyState);
    }

    [Fact]
    public async Task Http401_ThrowsKeyRejected_AndSetsHubKeyState()
    {
        var handler = StubHandler.Status(HttpStatusCode.Unauthorized);
        var rig = Build(handler);

        var ex = await Unavailable(() => rig.Client.GetTitleAsync(603, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.KeyRejected, ex.Reason);
        Assert.Equal(KeyState.Rejected, rig.Hub.Current.KeyState);
        Assert.Equal(1, handler.Calls); // no retry
        Assert.Empty(rig.Clock.Delays);
        Assert.True(rig.Hub.Current.Online); // TMDB answered, so we are online
    }

    [Fact]
    public async Task Http429_RetriesAfterDelay()
    {
        var handler = new StubHandler((call, _) => call <= 2
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5)) },
            }
            : Json("""{"results": [{"id": 1, "title": "Heat", "release_date": "1995-12-15"}]}"""));
        var rig = Build(handler);

        var results = await rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct);

        Assert.Equal("Heat", Assert.Single(results).Name);
        Assert.Equal(3, handler.Calls);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], rig.Clock.Delays);
        Assert.Equal(KeyState.Ok, rig.Hub.Current.KeyState);
    }

    [Fact]
    public async Task Http429_WithoutRetryAfter_WaitsTwoSeconds()
    {
        var handler = new StubHandler((call, _) => call == 1
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            : Json("""{"results": []}"""));
        var rig = Build(handler);

        await rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct);

        Assert.Equal([TimeSpan.FromSeconds(2)], rig.Clock.Delays);
    }

    [Fact]
    public async Task Http429_WithHttpDate_WaitsUntilThatTime()
    {
        var rig = Build(new StubHandler((call, _) => call == 1
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(new FakeClock().GetUtcNow().AddSeconds(7)) },
            }
            : Json("""{"results": []}""")));

        await rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct);

        Assert.Equal([TimeSpan.FromSeconds(7)], rig.Clock.Delays);
    }

    // TMDB that never says how long to wait is asked less and less often.
    [Fact]
    public async Task Http429_WithoutRetryAfter_IsAskedAgainAfterLongerAndLongerWaits_ThenGivenUpOn()
    {
        var handler = StubHandler.Status(HttpStatusCode.TooManyRequests);
        var rig = Build(handler);

        var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], rig.Clock.Delays);
        Assert.Equal(3, handler.Calls);
        Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, rig.Clock.GetUtcNow().AddSeconds(8)), ex.Problem);

        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(4, handler.Calls);
        Assert.Equal(rig.Clock.GetUtcNow().AddSeconds(16), ex.RetryAt);
    }

    private static HttpResponseMessage AskToWait(HttpStatusCode status, TimeSpan wait) =>
        new(status) { Headers = { RetryAfter = new RetryConditionHeaderValue(wait) } };

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ALongRetryAfter_FailsAtOnce_AndNothingIsSentUntilItEnds(HttpStatusCode status)
    {
        var handler = new StubHandler((call, _) => call == 1 ? AskToWait(status, TimeSpan.FromHours(1)) : Json("""{"results": []}"""));
        var rig = Build(handler);
        var until = rig.Clock.GetUtcNow().AddHours(1);

        var first = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));
        rig.Clock.Advance(TimeSpan.FromMinutes(59));
        var later = await Unavailable(() => rig.Client.GetTitleAsync(1, TitleKind.Movie, Ct));

        Assert.All([first, later], e => Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, until), e.Problem));
        Assert.Empty(rig.Clock.Delays);
        Assert.Equal(1, handler.Calls);

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ARetryAfterOfYears_IsKeptToADay()
    {
        var rig = Build(new StubHandler((_, _) => AskToWait(HttpStatusCode.TooManyRequests, TimeSpan.FromDays(900))));

        var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(rig.Clock.GetUtcNow().AddDays(1), ex.RetryAt);
    }

    [Fact]
    public async Task AKeyCheckTmdbAnswers_EndsTheWait()
    {
        var rig = Build(new StubHandler((call, _) => call == 1 ? AskToWait(HttpStatusCode.TooManyRequests, TimeSpan.FromHours(1)) : Json("""{"results": []}""")));
        await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(KeyCheckStatus.Valid, (await rig.Client.VerifyKeyAsync(V3Key, Ct)).Status);

        await rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct);
    }

    [Fact]
    public async Task Http500_ThrowsServerError_WithoutRetry()
    {
        var handler = StubHandler.Status(HttpStatusCode.BadGateway);
        var rig = Build(handler);

        var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.ServerError, ex.Reason);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Http400_IsARefusal()
    {
        var rig = Build(StubHandler.Status(HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<MetadataUnavailableException>(() => rig.Client.GetTitleAsync(1, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.Refused, ex.Reason);
    }

    [Fact]
    public async Task GarbageBody_ThrowsServerError()
    {
        var rig = Build(new StubHandler((_, _) => Json("<html>oops</html>")));

        var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.ServerError, ex.Reason);
    }

    [Fact]
    public async Task NetworkFailure_ThrowsOffline_AndSetsHubOffline()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("No such host is known."));
        var rig = Build(handler);
        rig.Hub.SetOnline(true);

        var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.Offline, ex.Reason);
        Assert.False(rig.Hub.Current.Online);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Timeout_ThrowsOffline()
    {
        var rig = Build(new StubHandler((_, _) => throw new TaskCanceledException("The request timed out.")));
        rig.Hub.SetOnline(true);

        var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.Offline, ex.Reason);
        Assert.False(rig.Hub.Current.Online);
    }

    [Fact]
    public async Task CancelledByCaller_PropagatesCancellation_AndLeavesStatusAlone()
    {
        var rig = Build(new FixtureHandler());
        rig.Hub.SetOnline(true);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => rig.Client.SearchAsync("Dune", 2021, TitleKind.Movie, cts.Token));

        Assert.True(rig.Hub.Current.Online);
    }

    [Fact]
    public async Task Success_SetsHubOnlineAndKeyOk()
    {
        var rig = Build(new FixtureHandler());
        rig.Hub.SetKeyState(KeyState.Rejected);

        await rig.Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);

        Assert.True(rig.Hub.Current.Online);
        Assert.Equal(KeyState.Ok, rig.Hub.Current.KeyState);
    }

    [Theory]
    [InlineData(V3Key)] // sent as api_key= in the URL, so an echoed URL would carry it
    [InlineData(BearerKey)]
    public async Task TheKey_NeverAppearsInLogsOrExceptions(string key)
    {
        string? echoedUri = null;
        var failures = new (string Name, Func<HttpMessageHandler> Handler)[]
        {
            ("network failure echoing the URL", () => new StubHandler((_, request) =>
            {
                echoedUri = request.RequestUri!.ToString();
                throw new HttpRequestException($"Failed: {echoedUri}", new IOException($"inner: {echoedUri}"));
            })),
            ("401", () => StubHandler.Status(HttpStatusCode.Unauthorized)),
            ("429 exhausted", () => StubHandler.Status(HttpStatusCode.TooManyRequests)),
            ("500", () => StubHandler.Status(HttpStatusCode.InternalServerError)),
            ("bad JSON", () => new StubHandler((_, _) => Json("<html>oops</html>"))),
        };

        foreach (var (name, handler) in failures)
        {
            var rig = Build(handler(), key);
            var ex = await Unavailable(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

            if (name.StartsWith("network", StringComparison.Ordinal) && key == V3Key)
                Assert.Contains(key, echoedUri); // the echoed URL really carries a v3 key

            Assert.True(!ex.Message.Contains(key, StringComparison.Ordinal), $"{name}: key in exception message");
            Assert.True(!ex.ToString().Contains(key, StringComparison.Ordinal), $"{name}: key in exception ToString");
            Assert.NotEmpty(rig.Hub.Recent);
            foreach (var entry in rig.Hub.Recent)
                Assert.True(!(entry.Message + entry.Hint).Contains(key, StringComparison.Ordinal),
                    $"{name}: key in activity log");
        }
    }

    // --- budget ----------------------------------------------------------------------------------

    [Fact]
    public async Task ARefusedBudget_IsRateLimited_WithoutARequest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "reelcabin-tmdb-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var clock = new FakeClock();
            var budget = new ApiBudget(new ReelCabin.Core.Storage.LibraryDatabase(Path.Combine(dir, "library.db")), clock);
            for (var i = 0; i < ApiBudget.TmdbPerHour; i++) Assert.True(budget.TryTake(ApiService.Tmdb));
            var handler = new StubHandler((_, _) => Json("{}"));
            var client = new TmdbClient(new HttpClient(handler), () => V3Key, new ActivityHub(), clock, budget);

            var ex = await Unavailable(() => client.SearchAsync("Heat", null, TitleKind.Movie, Ct));

            Assert.Equal(UnavailableReason.RateLimited, ex.Reason);
            Assert.Equal(clock.GetUtcNow() + TimeSpan.FromHours(1), ex.RetryAt);
            Assert.Equal(0, handler.Calls);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    // --- pacing ----------------------------------------------------------------------------------

    [Fact]
    public async Task RequestQueue_AllowsTwentyPerSecond_ThenWaitsForTheWindow()
    {
        var rig = Build(new FixtureHandler());

        for (var i = 0; i < 20; i++) await rig.Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);
        Assert.Empty(rig.Clock.Delays);

        await rig.Client.SearchAsync("Dune", 2021, TitleKind.Movie, Ct);

        Assert.Equal([TimeSpan.FromSeconds(1)], rig.Clock.Delays);
    }

    [Fact]
    public async Task RequestQueue_SendsOneRequestAtATime()
    {
        var inFlight = 0;
        var peak = 0;
        var handler = new StubHandler((_, _) =>
        {
            var now = Interlocked.Increment(ref inFlight);
            peak = Math.Max(peak, now);
            Thread.Sleep(10);
            Interlocked.Decrement(ref inFlight);
            return Json("""{"results": []}""");
        });
        var rig = Build(handler);

        await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => rig.Client.SearchAsync("Heat", null, TitleKind.Movie, Ct))));

        Assert.Equal(8, handler.Calls);
        Assert.Equal(1, peak);
    }

    [Fact]
    public async Task ErrorsAndUnreachable_AreOneLineEach_GoneWhenTmdbAnswersAgain()
    {
        var mode = "500";
        var rig = Build(new StubHandler((_, _) => mode switch
        {
            "500" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            "down" => throw new HttpRequestException("no route"),
            _ => Json("""{"results":[]}"""),
        }));

        for (var i = 0; i < 5; i++) await Unavailable(() => rig.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct));
        Assert.Equal("TMDB is temporarily unavailable.", Assert.Single(rig.Hub.Recent).Message);

        mode = "down";
        for (var i = 0; i < 5; i++) await Unavailable(() => rig.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct));
        Assert.Equal(2, rig.Hub.Recent.Count);

        mode = "ok";
        await rig.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct);
        Assert.Empty(rig.Hub.Recent);
    }

    [Fact]
    public async Task EveryRequestRefusedByTheBudget_SharesOneLineWithTheTimeItEnds_GoneWhenARequestFitsAgain()
    {
        var dir = Path.Combine(Path.GetTempPath(), "reelcabin-tmdb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var hub = new ActivityHub();
            var clock = new FakeClock();
            var budget = new ApiBudget(new ReelCabin.Core.Storage.LibraryDatabase(Path.Combine(dir, "library.db")), clock);
            for (var i = 0; i < ApiBudget.TmdbPerHour; i++) Assert.True(budget.TryTake(ApiService.Tmdb));
            var client = new TmdbClient(new HttpClient(new StubHandler((_, _) => Json("""{"results":[]}"""))), () => V3Key, hub, clock, budget);

            for (var i = 0; i < 20; i++)
            {
                var refused = await Unavailable(() => client.SearchAsync("Dune", null, TitleKind.Movie, Ct));
                Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, clock.GetUtcNow() + TimeSpan.FromHours(1)), refused.Problem);
            }

            var line = Assert.Single(hub.Recent);
            Assert.Equal(("TMDB request limit reached.", "Try again at 13:00."), (line.Message, line.Hint));

            clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
            await client.SearchAsync("Dune", null, TitleKind.Movie, Ct);
            Assert.Empty(hub.Recent);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("eyJ foo")]
    [InlineData("https://api.themoviedb.org/3/movie/1")]
    [InlineData("ключ")]
    public async Task MalformedKey_IsKeyRejected_WithoutHttpOrFormatException(string badKey)
    {
        var handler = StubHandler.Status(HttpStatusCode.OK);
        var rig = Build(handler, badKey);

        var ex = await Unavailable(() => rig.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.KeyRejected, ex.Reason);
        Assert.Equal(KeyState.Rejected, rig.Hub.Current.KeyState);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task BearerPrefix_IsNormalized_AndSentOnce()
    {
        string? auth = null;
        var rig = Build(new StubHandler((_, request) =>
        {
            auth = request.Headers.Authorization?.ToString();
            return Json("""{"results":[]}""");
        }), $"Bearer {BearerKey}");

        await rig.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct);

        Assert.Equal($"Bearer {BearerKey}", auth);
    }

    [Fact]
    public async Task SuspendedStatusCode_And404_ClassifyCleanly()
    {
        var suspended = Build(new StubHandler((_, _) => Json("""{"success":false,"status_code":10,"status_message":"Account suspended."}""", HttpStatusCode.Unauthorized)));
        var ex10 = await Unavailable(() => suspended.Client.SearchAsync("Dune", null, TitleKind.Movie, Ct));
        Assert.Equal(UnavailableReason.KeyRejected, ex10.Reason);
        Assert.Contains("suspended", ex10.Message, StringComparison.OrdinalIgnoreCase);

        var missing = Build(new StubHandler((_, _) => Json("""{"success":false,"status_code":34,"status_message":"The resource you requested could not be found."}""", HttpStatusCode.NotFound)));
        var ex404 = await Unavailable(() => missing.Client.GetTitleAsync(999, TitleKind.Movie, Ct));
        Assert.Equal(UnavailableReason.NotFound, ex404.Reason);
        Assert.Empty(missing.Hub.Recent); // a single missing resource must not add a global error banner
    }

    [Fact]
    public async Task VerifyKeyAsync_MapsValidRejectedSuspendedOfflineAndBadFormat()
    {
        Assert.Equal(KeyCheckStatus.InvalidFormat, (await Build(StubHandler.Status(HttpStatusCode.OK)).Client.VerifyKeyAsync("not a key", Ct)).Status);
        Assert.Equal(KeyCheckStatus.Valid, (await Build(new StubHandler((_, _) => Json("""{"success":true}"""))).Client.VerifyKeyAsync($"Bearer {BearerKey}", Ct)).Status);
        Assert.Equal(KeyCheckStatus.Suspended, (await Build(new StubHandler((_, _) => Json("""{"status_code":10}""", HttpStatusCode.Unauthorized))).Client.VerifyKeyAsync(V3Key, Ct)).Status);
        Assert.Equal(KeyCheckStatus.Rejected, (await Build(new StubHandler((_, _) => Json("""{"status_code":7}""", HttpStatusCode.Unauthorized))).Client.VerifyKeyAsync(V3Key, Ct)).Status);
        Assert.Equal(KeyCheckStatus.Offline, (await Build(new StubHandler((_, _) => throw new HttpRequestException("offline"))).Client.VerifyKeyAsync(V3Key, Ct)).Status);
    }

    // --- numbering -------------------------------------------------------------------------------

    [Fact]
    public async Task Numbering_ReadsSeasonNamesAliasesAndGroups_AndSkipsWhatTmdbCannotServe()
    {
        var paths = new List<string>();
        var handler = new StubHandler((_, request) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            return path switch
            {
                "/3/tv/30984" => Json("""
                    {"name":"Bleach","seasons":[{"season_number":0,"name":"Specials"},{"season_number":1,"name":"Bleach"},
                      {"season_number":2,"name":"Thousand-Year Blood War"}],
                     "alternative_titles":{"results":[{"title":"Bleach Sennen Kessen Hen","type":""},
                      {"title":"Burīchi: Sennen Kessen-hen","type":"second series hepburn romazination"}]},
                     "episode_groups":{"results":[{"id":"g1","name":"Hulu","type":4},{"id":"g2","name":"Gone","type":1}]}}
                    """),
                "/3/tv/30984/season/1/translations" => Json("""{"translations":[{"data":{"name":"Season 1"}}]}"""),
                "/3/tv/30984/season/2/translations" => Json("""
                    {"translations":[{"data":{"name":"Тисячолітня кривава війна"}},{"data":{"name":""}}]}
                    """),
                "/3/tv/episode_group/g1" => Json("""
                    {"name":"Hulu","type":4,"groups":[
                      {"name":"The Separation","order":2,"episodes":[{"season_number":2,"episode_number":14}]},
                      {"name":"The Blood Warfare","order":1,"episodes":[{"season_number":2,"episode_number":1}]},
                      {"name":"Empty","order":3,"episodes":[]}]}
                    """),
                _ => Json("""{"status_code":34}""", HttpStatusCode.NotFound),
            };
        });

        var numbering = await Build(handler).Client.GetNumberingAsync(30984, Ct);

        Assert.Equal(["Bleach"], numbering!.Seasons.Single(s => s.Season == 1).Names);
        Assert.Equal(["Thousand-Year Blood War", "Тисячолітня кривава війна", "Burīchi: Sennen Kessen-hen"],
            numbering.Seasons.Single(s => s.Season == 2).Names);
        var order = Assert.Single(numbering.Orders);
        Assert.Equal(4, order.Type);
        Assert.Equal(["The Blood Warfare", "The Separation"], order.Parts.Select(p => p.Name));
        Assert.Equal(new EpisodeKey(2, 14), order.Parts[1].Episodes.Single());
        Assert.DoesNotContain("/3/tv/30984/season/0/translations", paths);
    }
}
