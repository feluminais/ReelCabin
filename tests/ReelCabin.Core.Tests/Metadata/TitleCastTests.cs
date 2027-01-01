using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class TitleCastTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-cast-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _source = new();
    private readonly MetadataCache _cache;

    public TitleCastTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _cache = new MetadataCache(_source, new MetadataCacheStore(db, _clock), (_, _) => true, () => RatingSource.Tmdb, time: _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly IReadOnlyList<CastMember> Two =
        [new CastMember(1, "Al Pacino", "Vincent Hanna"), new CastMember(2, "Robert De Niro", "Neil McCauley")];

    private static TitleDetails Movie(IReadOnlyList<CastMember>? cast, TitleSource from = TitleSource.Tmdb, int id = 949) =>
        new(id, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, [], Ongoing: false, Cast: cast, From: from);

    private static TmdbClient Client(string json) => new(
        new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        })),
        () => "0123456789abcdef0123456789abcdef",
        new ActivityHub(new FakeClock()));

    [Fact]
    public async Task AMovie_KeepsItsWholeCast_InBillingOrder_WithRolesAndPhotos()
    {
        var cast = string.Join(',', Enumerable.Range(0, 25).Reverse().Select(i =>
            $$"""{"id":{{100 + i}},"name":"Actor {{i}}","order":{{i}},"character":"Role {{i}}","profile_path":"/p{{i}}.jpg"}"""));
        var json = """{"id":1,"title":"M","credits":{"cast":[CAST,{"id":9,"name":"Nobody","order":30,"character":""}]}}"""
            .Replace("CAST", cast, StringComparison.Ordinal);

        var title = await Client(json).GetTitleAsync(1, TitleKind.Movie, Ct);

        Assert.Equal(26, title.Cast!.Count);
        Assert.Equal(new CastMember(100, "Actor 0", "Role 0", null, "/p0.jpg"), title.Cast[0]);
        Assert.Equal(new CastMember(9, "Nobody"), title.Cast[^1]);
        Assert.Equal(TitleFacts.MaxCast, title.Facts!.Cast.Count); // the filters' list stays short
    }

    [Fact]
    public async Task AShow_TakesEachActorsMainRole_AndEpisodeCount_Once()
    {
        const string json = """
            {"id":2,"name":"S","aggregate_credits":{"cast":[
              {"id":3,"name":"Lee","order":0,"total_episode_count":62,"profile_path":"/lee.jpg",
               "roles":[{"character":"Walt","episode_count":60},{"character":"Heisenberg","episode_count":2}]},
              {"id":4,"name":"Kim","order":1,"total_episode_count":3,"roles":[]},
              {"id":3,"name":"Lee","order":5,"total_episode_count":62,"roles":[]}]}}
            """;

        var title = await Client(json).GetTitleAsync(2, TitleKind.Show, Ct);

        Assert.Equal(
            [new CastMember(3, "Lee", "Walt", 62, "/lee.jpg"), new CastMember(4, "Kim", null, 3)],
            title.Cast);
    }

    [Fact]
    public void Fill_TakesTheOtherSourcesCast_OnlyWhenItHasNone()
    {
        var omdb = Movie([new CastMember(-5, "Robert De Niro")], TitleSource.Omdb, -113277);

        Assert.Equal(omdb.Cast, TitleMerge.Fill(Movie(null), omdb).Cast);
        Assert.Equal(omdb.Cast, TitleMerge.Fill(Movie([]), omdb).Cast);
        Assert.Equal(Two, TitleMerge.Fill(Movie(Two), omdb).Cast);
    }

    [Fact]
    public async Task ATmdbTitleStoredBeforeItsCastWasKept_IsFetchedOnce()
    {
        _source.OnTitle(Movie(null));
        await _cache.GetTitleAsync(949, TitleKind.Movie, Ct);
        _source.OnTitle(Movie(Two));

        Assert.Equal(Two, (await _cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct)).Cast);
        Assert.Equal(Two, (await _cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct)).Cast);
        Assert.Equal(2, _source.TitleFetches.Count);
    }

    [Fact]
    public async Task ACastTmdbLeftEmpty_IsNotAskedForAgain()
    {
        _source.OnTitle(Movie([]));
        await _cache.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Empty((await _cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct)).Cast!);
        Assert.Single(_source.TitleFetches);
    }

    [Fact]
    public async Task ATitleOnlyOmdbAnswered_IsNotFetchedForACast()
    {
        _source.OnTitle(Movie(null, TitleSource.Omdb, -113277));
        await _cache.GetTitleAsync(-113277, TitleKind.Movie, Ct);

        Assert.Null((await _cache.GetTitleWithCastAsync(-113277, TitleKind.Movie, Ct)).Cast);
        Assert.Single(_source.TitleFetches);
    }

    [Fact]
    public async Task WhenTheSourceCannotAnswer_TheStoredTitleIsServed()
    {
        _source.OnTitle(Movie(null));
        await _cache.GetTitleAsync(949, TitleKind.Movie, Ct);
        _source.Unavailable = UnavailableReason.Offline;

        var title = await _cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct);

        Assert.Equal("Heat", title.Name);
        Assert.Null(title.Cast);
    }

    [Fact]
    public async Task ATitleASourceCouldNotFill_IsReadAgainOnlyAfterAWhile()
    {
        var cache = WithASourceThatFails(new MetadataProblem(UnavailableReason.ServerError, ApiService.Omdb));

        for (var open = 0; open < 3; open++) await cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct);
        Assert.Single(_source.TitleFetches);

        _clock.Advance(MetadataCache.RecheckPause);
        await cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct);
        Assert.Equal(2, _source.TitleFetches.Count);
    }

    [Fact]
    public async Task ATitleASourceCouldNotFill_WaitsAsLongAsTheSourceAsks()
    {
        var cache = WithASourceThatFails(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb, _clock.GetUtcNow().AddHours(1)));
        await cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct);

        _clock.Advance(TimeSpan.FromMinutes(59));
        await cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct);
        Assert.Single(_source.TitleFetches);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await cache.GetTitleWithCastAsync(949, TitleKind.Movie, Ct);
        Assert.Equal(2, _source.TitleFetches.Count);
    }

    private MetadataCache WithASourceThatFails(MetadataProblem problem)
    {
        _source.OnTitle(Movie(Two) with { Unfilled = problem });
        var store = new MetadataCacheStore(new LibraryDatabase(Path.Combine(_dir, "library.db")), _clock);
        return new MetadataCache(_source, store, (_, _) => true, () => RatingSource.Tmdb, time: _clock, lacks: _ => true);
    }

    [Fact]
    public async Task APersonsCredits_CarryTheirPart_PreferringAVoicePart_OncePerTitle()
    {
        const string json = """
            {"cast":[
              {"id":456,"media_type":"tv","name":"The Simpsons","vote_count":9,"character":"Barney"},
              {"id":456,"media_type":"tv","name":"The Simpsons","vote_count":9,"character":"Homer Simpson (voice)"},
              {"id":7,"media_type":"movie","title":"Nobody","vote_count":5,"character":"Hutch"}],
             "crew":[{"id":8,"media_type":"movie","title":"Made","vote_count":1,"job":"Director"}]}
            """;

        var credits = await Client(json).GetPersonCreditsAsync(59410, Ct);

        Assert.Equal(["Homer Simpson (voice)", "Hutch"], credits.Acting.Select(c => c.Role));
        Assert.True(credits.Acting[0].IsVoice);
        Assert.True(credits.Acting[0].IsOnScreen);
        Assert.False(credits.Acting[1].IsVoice);
        Assert.Equal("Director", credits.Directing.Single().Role);
    }

    [Fact]
    public async Task APersonsCredits_CarryTheSizeOfTheirPart_TheBiggestOfSeveral()
    {
        const string json = """
            {"cast":[
              {"id":7,"media_type":"movie","title":"Nobody","vote_count":9,"character":"Cook","order":12},
              {"id":7,"media_type":"movie","title":"Nobody","vote_count":9,"character":"Hutch","order":0},
              {"id":8,"media_type":"tv","name":"Better Call Saul","vote_count":5,"character":"Saul","episode_count":63}],
             "crew":[{"id":9,"media_type":"tv","name":"Made","vote_count":1,"job":"Creator","episode_count":4}]}
            """;

        var credits = await Client(json).GetPersonCreditsAsync(59410, Ct);

        Assert.Equal([0, null], credits.Acting.Select(c => c.Billing));
        Assert.Equal([null, 63], credits.Acting.Select(c => c.Episodes));
        Assert.Null(credits.Directing.Single().Episodes);
    }

    [Theory]
    [InlineData(TitleKind.Movie, "Hutch", 2, null, null, PartSize.Main)]
    [InlineData(TitleKind.Movie, "Hutch", 3, null, null, PartSize.Secondary)]
    [InlineData(TitleKind.Movie, "Hutch", null, null, null, PartSize.Unknown)]
    [InlineData(TitleKind.Movie, null, 0, null, null, PartSize.Unknown)]
    [InlineData(TitleKind.Show, "Saul", null, 20, 60, PartSize.Main)]
    [InlineData(TitleKind.Show, "Saul", null, 19, 60, PartSize.Secondary)]
    [InlineData(TitleKind.Show, "Saul", null, 6, 6, PartSize.Main)]
    [InlineData(TitleKind.Show, "Saul", null, 10, null, PartSize.Main)]
    [InlineData(TitleKind.Show, "Saul", null, 6, null, PartSize.Unknown)]
    [InlineData(TitleKind.Show, "Saul", null, 2, null, PartSize.Secondary)]
    [InlineData(TitleKind.Show, "Saul", null, null, 60, PartSize.Unknown)]
    [InlineData(TitleKind.Show, "Self - Guest", null, 30, 60, PartSize.Unknown)]
    [InlineData(TitleKind.Show, "Himself (voice)", null, 1, 60, PartSize.Unknown)]
    [InlineData(TitleKind.Movie, "Selfish Gene", 0, null, null, PartSize.Main)]
    public void ThePartSize_FollowsBillingInAMovie_AndEpisodesInAShow(
        TitleKind kind, string? role, int? billing, int? episodes, int? all, PartSize size) =>
        Assert.Equal(size, new SearchCandidate(1, kind, "T", null, null, 0, null, null, null, Role: role)
        {
            Billing = billing, Episodes = episodes, ShowEpisodes = all,
        }.PartSize);

    [Fact]
    public async Task APersonsCredits_TakeTheShowsLength_FromWhatIsStored()
    {
        _source.OnTitle(Show(new TitleFacts([], [], [], EpisodeCount: 60)));
        await _cache.GetTitleAsync(1396, TitleKind.Show, Ct);
        _source.Credits[59410] = new PersonCredits(
            [new(1396, TitleKind.Show, "Breaking Bad", null, 2008, 0, null, null, null, Role: "Saul") { Episodes = 15 },
             new(60059, TitleKind.Show, "Never opened", null, 2015, 0, null, null, null, Role: "Saul") { Episodes = 15 }], []);

        var credits = await _cache.GetPersonCreditsAsync(59410, Ct);

        Assert.Equal([60, null], credits.Acting.Select(c => c.ShowEpisodes));
        Assert.Equal([PartSize.Secondary, PartSize.Main], credits.Acting.Select(c => c.PartSize));
    }

    private static TitleDetails Show(TitleFacts facts) =>
        new(1396, TitleKind.Show, "Breaking Bad", 2008, 2013, null, null, null, null, [1], Ongoing: false, Facts: facts);

    [Fact]
    public async Task APersonsDetails_CarryWhatTmdbHas_AndNullForWhatItLeavesEmpty()
    {
        const string json = """
            {"id":7,"name":"Ann","known_for_department":"Acting","profile_path":"/ann.jpg","birthday":"1970-01-02",
             "deathday":null,"place_of_birth":"Rome","biography":""}
            """;

        var ann = await Client(json).GetPersonAsync(7, Ct);

        Assert.Equal(new PersonDetails(7, "Ann", "Acting") { ProfilePath = "/ann.jpg", Birthday = new DateOnly(1970, 1, 2), Birthplace = "Rome" }, ann);
    }

    [Fact]
    public async Task APersonsCredits_AreKeptForADay()
    {
        _source.Credits[59410] = new PersonCredits([], []);

        await _cache.GetPersonCreditsAsync(59410, Ct);
        await _cache.GetPersonCreditsAsync(59410, Ct);
        _clock.Advance(MetadataCache.Daily);
        await _cache.GetPersonCreditsAsync(59410, Ct);

        Assert.Equal([59410, 59410], _source.CreditFetches);
    }
}
