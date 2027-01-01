using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

// The field names (imdbRating, imdbVotes, Episodes) were checked against live OMDb answers on 2026-11-15. The two
// "Live shape" tests below keep trimmed copies of those answers. The other bodies are short hand-written variants.
public sealed class OmdbClientTests : IDisposable
{
    private const string Key = "a1b2c3d4";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-omdb-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private sealed record Rig(OmdbClient Client, ActivityHub Hub, FakeClock Clock);

    private static Rig Build(HttpMessageHandler handler, string? key = Key, ApiBudget? budget = null) => Build(handler, () => key, budget);

    private static Rig Build(HttpMessageHandler handler, Func<string?> key, ApiBudget? budget = null)
    {
        var hub = new ActivityHub();
        var clock = new FakeClock();
        return new Rig(new OmdbClient(new HttpClient(handler), key, hub, budget, clock), hub, clock);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static StubHandler Answer(string body) => new((_, _) => Json(body));

    private static async Task<MetadataUnavailableException> Unavailable(Func<Task> call) =>
        await Assert.ThrowsAsync<MetadataUnavailableException>(call);

    [Fact]
    public async Task Title_ReadsTheRatingAndTheVotesWithThousandsSeparators()
    {
        var handler = new StubHandler((_, _) => Json("""{"Title":"Dune","imdbRating":"8.1","imdbVotes":"1,234,567","Response":"True"}"""));
        var rig = Build(handler);

        var rating = await rig.Client.GetTitleAsync("tt1160419", Ct);

        Assert.Equal(new ImdbRating(8.1, 1234567), rating);
        Assert.Equal(KeyState.Ok, rig.Hub.Current.RatingsKeyState);
    }

    [Fact]
    public async Task Title_LiveShape_ReadsTheMovieAnswerOmdbGives()
    {
        var rig = Build(Answer(
            """
            {"Title":"Dune","Year":"2021","Rated":"PG-13","Runtime":"155 min","Ratings":[{"Source":"Internet Movie Database","Value":"8.0/10"},
            {"Source":"Rotten Tomatoes","Value":"83%"}],"Metascore":"74","imdbRating":"8.0","imdbVotes":"1,094,313",
            "imdbID":"tt1160419","Type":"movie","DVD":"N/A","BoxOffice":"$108,897,830","Response":"True"}
            """));

        Assert.Equal(new ImdbRating(8.0, 1094313), await rig.Client.GetTitleAsync("tt1160419", Ct));
    }

    [Fact]
    public async Task Season_LiveShape_KeepsEpisodeZeroOutWhenItHasNoRating_AndHasNoVotesPerEpisode()
    {
        var rig = Build(Answer(
            """
            {"Title":"Game of Thrones","Season":"1","totalSeasons":"8","Episodes":[
            {"Title":"Game of Thrones: Unaired Original Pilot","Released":"2009-11-19","Episode":"0","imdbRating":"N/A","imdbID":"tt31321401"},
            {"Title":"Winter Is Coming","Released":"2011-04-17","Episode":"1","imdbRating":"8.9","imdbID":"tt1480055"},
            {"Title":"Baelor","Released":"2011-06-12","Episode":"9","imdbRating":"9.6","imdbID":"tt1851398"}],"Response":"True"}
            """));

        var ratings = await rig.Client.GetSeasonAsync("tt0944947", 1, Ct);

        Assert.Equal([1, 9], ratings.Keys.Order());
        Assert.Equal(new ImdbRating(9.6, 0), ratings[9]); // OMDb gives no vote count per episode
    }

    [Fact]
    public async Task Title_AnIdOmdbDoesNotHave_IsNull_WhateverTheErrorText()
    {
        var rig = Build(Answer("""{"Response":"False","Error":"Error getting data."}"""));

        Assert.Null(await rig.Client.GetTitleAsync("tt0000000", Ct));
        Assert.Equal(KeyState.Ok, rig.Hub.Current.RatingsKeyState);
    }

    [Fact]
    public async Task Title_AsksByImdbId_WithTheKey()
    {
        Uri? asked = null;
        var rig = Build(new StubHandler((_, request) =>
        {
            asked = request.RequestUri;
            return Json("""{"imdbRating":"7.0","imdbVotes":"10","Response":"True"}""");
        }));

        await rig.Client.GetTitleAsync("tt0944947", Ct);

        Assert.Equal("www.omdbapi.com", asked!.Host);
        Assert.Contains($"apikey={Key}", asked.Query);
        Assert.Contains("i=tt0944947", asked.Query);
    }

    [Fact]
    public async Task Title_WithNaRating_IsNull_NotZero()
    {
        var rig = Build(Answer("""{"Title":"New","imdbRating":"N/A","imdbVotes":"N/A","Response":"True"}"""));

        Assert.Null(await rig.Client.GetTitleAsync("tt1", Ct));
    }

    [Fact]
    public async Task Title_OmdbDoesNotKnow_IsNull()
    {
        var rig = Build(Answer("""{"Response":"False","Error":"Incorrect IMDb ID."}"""));

        Assert.Null(await rig.Client.GetTitleAsync("tt0", Ct));
    }

    [Fact]
    public async Task InvalidKey_IsKeyRejected_AndSetsTheHubState()
    {
        var rig = Build(Answer("""{"Response":"False","Error":"Invalid API key!"}"""));

        var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(UnavailableReason.KeyRejected, ex.Reason);
        Assert.Equal(KeyState.Rejected, rig.Hub.Current.RatingsKeyState);
    }

    [Fact]
    public async Task Unauthorized_IsKeyRejected()
    {
        var rig = Build(StubHandler.Status(HttpStatusCode.Unauthorized));

        var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(UnavailableReason.KeyRejected, ex.Reason);
    }

    private const string LimitReached = """{"Response":"False","Error":"Request limit reached!"}""";
    private const string Heat = """{"Title":"Heat","imdbRating":"8.3","imdbVotes":"1","Response":"True"}""";

    // OMDb counts by the day and does not say when the count starts over.
    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task RequestLimitReached_IsRateLimited_AndNothingIsSentForAnHour(HttpStatusCode status)
    {
        var handler = new StubHandler((call, _) => call == 1 ? Json(LimitReached, status) : Json(Heat));
        var rig = Build(handler);
        var until = rig.Clock.GetUtcNow().AddHours(1);

        var first = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));
        var second = await Unavailable(() => rig.Client.GetTitleAsync("tt2", Ct));

        Assert.All([first, second], e => Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb, until), e.Problem));
        Assert.Equal(1, handler.Calls);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(await rig.Client.GetTitleAsync("tt1", Ct));
    }

    [Fact]
    public async Task Http429_WithRetryAfter_IsRateLimited_UntilThen()
    {
        var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        reply.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(3));
        var rig = Build(new StubHandler((_, _) => reply));

        var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(rig.Clock.GetUtcNow().AddMinutes(3), ex.RetryAt);
    }

    [Fact]
    public async Task TheLimitOfOneKey_DoesNotHoldForAnother()
    {
        var key = Key;
        var rig = Build(new StubHandler((_, request) => Json(request.RequestUri!.Query.Contains(Key, StringComparison.Ordinal) ? LimitReached : Heat)), () => key);
        await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        key = "ffffffff";

        Assert.NotNull(await rig.Client.GetTitleAsync("tt1", Ct));
    }

    [Fact]
    public async Task AKeyCheckOmdbAnswers_EndsTheWait()
    {
        var rig = Build(new StubHandler((call, _) => Json(call == 1 ? LimitReached : Heat)));
        await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(KeyCheckStatus.Valid, (await rig.Client.VerifyKeyAsync(Key, Ct)).Status);

        Assert.NotNull(await rig.Client.GetTitleAsync("tt1", Ct));
    }

    // OMDb answers 401 for a key past its day's limit as it does for a wrong one.
    [Fact]
    public async Task VerifyKey_PastTheLimit_IsNotARejectedKey()
    {
        var rig = Build(new StubHandler((_, _) => Json(LimitReached, HttpStatusCode.Unauthorized)));

        var check = await rig.Client.VerifyKeyAsync(Key, Ct);

        Assert.Equal(new KeyCheckResult(KeyCheckStatus.Error, "OMDb request limit reached."), check);
        Assert.NotEqual(KeyState.Rejected, rig.Hub.Current.RatingsKeyState);
    }

    [Fact]
    public async Task Http400_IsARefusal()
    {
        var rig = Build(StubHandler.Status(HttpStatusCode.BadRequest));

        Assert.Equal(UnavailableReason.Refused, (await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct))).Reason);
    }

    [Fact]
    public async Task MissingKey_IsNoKey_AndSendsNothing()
    {
        var handler = Answer("{}");
        var rig = Build(handler, key: "  ");

        var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(UnavailableReason.NoKey, ex.Reason);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(KeyState.Missing, rig.Hub.Current.RatingsKeyState);
    }

    [Fact]
    public async Task Season_ReturnsRatingsByEpisodeNumber_SkippingNa()
    {
        Uri? asked = null;
        var rig = Build(new StubHandler((_, request) =>
        {
            asked = request.RequestUri;
            return Json(
                """
                {"Title":"Show","Season":"1","totalSeasons":"3","Response":"True","Episodes":[
                  {"Title":"One","Released":"2011-04-17","Episode":"1","imdbRating":"9.0","imdbID":"tt1"},
                  {"Title":"Two","Released":"2011-04-24","Episode":"2","imdbRating":"N/A","imdbID":"tt2"},
                  {"Title":"Three","Released":"N/A","Episode":"3","imdbRating":"8.5","imdbID":"tt3"}]}
                """);
        }));

        var ratings = await rig.Client.GetSeasonAsync("tt0944947", 1, Ct);

        Assert.Equal([1, 3], ratings.Keys.Order());
        Assert.Equal(9.0, ratings[1].Value);
        Assert.Equal(8.5, ratings[3].Value);
        Assert.Contains("Season=1", asked!.Query);
        Assert.Contains("i=tt0944947", asked.Query);
    }

    [Fact]
    public async Task Season_OmdbDoesNotKnow_IsEmpty()
    {
        var rig = Build(Answer("""{"Response":"False","Error":"Series or season not found!"}"""));

        Assert.Empty(await rig.Client.GetSeasonAsync("tt1", 9, Ct));
    }

    [Fact]
    public async Task ANetworkFailure_IsOffline_WithoutTheKeyInTheMessageOrLog()
    {
        var rig = Build(new StubHandler((_, request) =>
            throw new HttpRequestException($"Failed: {request.RequestUri}", new IOException($"inner: {request.RequestUri}"))));

        var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(UnavailableReason.Offline, ex.Reason);
        Assert.DoesNotContain(Key, ex.ToString(), StringComparison.Ordinal);
        foreach (var entry in rig.Hub.Recent) Assert.DoesNotContain(Key, entry.Message + entry.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryFailure_KeepsTheKeyOutOfTheMessageAndTheLog()
    {
        var failures = new Func<HttpMessageHandler>[]
        {
            () => StubHandler.Status(HttpStatusCode.Unauthorized),
            () => StubHandler.Status(HttpStatusCode.InternalServerError),
            () => Answer("<html>oops</html>"),
            () => Answer("""{"Response":"False","Error":"Invalid API key! apikey=a1b2c3d4"}"""),
        };

        foreach (var handler in failures)
        {
            var rig = Build(handler());
            var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

            Assert.DoesNotContain(Key, ex.ToString(), StringComparison.Ordinal);
            foreach (var entry in rig.Hub.Recent) Assert.DoesNotContain(Key, entry.Message + entry.Hint, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ARefusedBudget_IsRateLimited_WithoutARequest()
    {
        Directory.CreateDirectory(_dir);
        var clock = new FakeClock();
        var budget = new ApiBudget(new LibraryDatabase(Path.Combine(_dir, "library.db")), clock);
        for (var i = 0; i < ApiBudget.OmdbPerHour; i++) Assert.True(budget.TryTake(ApiService.Omdb));
        var handler = Answer("{}");
        var rig = Build(handler, budget: budget);

        var ex = await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));

        Assert.Equal(UnavailableReason.RateLimited, ex.Reason);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromHours(1), ex.RetryAt);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task EveryRequestRefusedByTheBudget_SharesOneActivityLine()
    {
        Directory.CreateDirectory(_dir);
        var budget = new ApiBudget(new LibraryDatabase(Path.Combine(_dir, "library.db")), new FakeClock());
        for (var i = 0; i < ApiBudget.OmdbPerHour; i++) Assert.True(budget.TryTake(ApiService.Omdb));
        var rig = Build(Answer("{}"), budget: budget);

        for (var season = 1; season <= 26; season++) await Unavailable(() => rig.Client.GetSeasonAsync("tt1", season, Ct));

        var line = Assert.Single(rig.Hub.Recent);
        Assert.Equal(("OMDb request limit reached.", "Try again at 13:00."), (line.Message, line.Hint));
    }

    [Fact]
    public async Task ARequestRefusedForBackgroundWork_ThrowsWithItsOwnRetryTime_AndLeavesTheLogToTheJobThatWaits()
    {
        Directory.CreateDirectory(_dir);
        var clock = new FakeClock();
        var budget = new ApiBudget(new LibraryDatabase(Path.Combine(_dir, "library.db")), clock);
        var allowance = (int)(ApiBudget.OmdbPerHour * ApiBudget.BackgroundShare);
        for (var i = 0; i < allowance; i++) Assert.True(budget.TryTake(ApiService.Omdb));
        var rig = Build(Answer("{}"), budget: budget);

        MetadataUnavailableException refused;
        using (ApiBudget.BackgroundScope()) refused = await Unavailable(() => rig.Client.GetSeasonAsync("tt1", 1, Ct));

        Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb, clock.GetUtcNow() + TimeSpan.FromHours(1)), refused.Problem);
        Assert.Empty(rig.Hub.Recent);
    }

    [Fact]
    public async Task ErrorsAndUnreachable_AreOneLineEach_GoneWhenOmdbAnswersAgain()
    {
        var mode = "500";
        var rig = Build(new StubHandler((_, _) => mode switch
        {
            "500" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            "down" => throw new HttpRequestException("no route"),
            _ => Json("""{"Title":"Heat","imdbRating":"8.3","imdbVotes":"1","Response":"True"}"""),
        }));

        for (var i = 0; i < 5; i++) await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));
        Assert.Equal("OMDb is temporarily unavailable.", Assert.Single(rig.Hub.Recent).Message);

        mode = "down";
        for (var i = 0; i < 5; i++) await Unavailable(() => rig.Client.GetTitleAsync("tt1", Ct));
        Assert.Equal(2, rig.Hub.Recent.Count);

        mode = "ok";
        await rig.Client.GetTitleAsync("tt1", Ct);
        Assert.Empty(rig.Hub.Recent);
    }

    [Fact]
    public async Task MalformedKey_IsRejectedWithoutHttp_AndVerifyKeyAsyncChecksStatus()
    {
        var handler = StubHandler.Status(HttpStatusCode.OK);
        var badRig = Build(handler, key: "bad key with spaces");
        var ex = await Unavailable(() => badRig.Client.GetTitleAsync("tt1", Ct));
        Assert.Equal(UnavailableReason.KeyRejected, ex.Reason);
        Assert.Equal(0, handler.Calls);

        Assert.Equal(KeyCheckStatus.InvalidFormat, (await Build(StubHandler.Status(HttpStatusCode.OK)).Client.VerifyKeyAsync("not valid", Ct)).Status);
        Assert.Equal(KeyCheckStatus.Valid, (await Build(Answer("""{"Title":"The Matrix","Response":"True"}""")).Client.VerifyKeyAsync(Key, Ct)).Status);
        Assert.Equal(KeyCheckStatus.Rejected, (await Build(StubHandler.Status(HttpStatusCode.Unauthorized)).Client.VerifyKeyAsync(Key, Ct)).Status);
        Assert.Equal(KeyCheckStatus.Offline, (await Build(new StubHandler((_, _) => throw new HttpRequestException("down"))).Client.VerifyKeyAsync(Key, Ct)).Status);
    }
}
