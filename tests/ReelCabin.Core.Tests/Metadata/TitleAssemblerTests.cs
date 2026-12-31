using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class TitleAssemblerTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-assembler-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTitleSource _tmdb = new(TitleSource.Tmdb);
    private readonly FakeTitleSource _omdb = new(TitleSource.Omdb);
    private readonly FakeTitleSource _wikidata = new(TitleSource.Wikidata) { IsOn = false };
    private readonly FakeClock _clock = new();
    private readonly TitleIdStore _ids;
    private readonly SourceAnswerStore _answers;

    public TitleAssemblerTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _ids = new TitleIdStore(db);
        _answers = new SourceAnswerStore(db, _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private TitleFields _wanted;

    private TitleAssembler Assembler => new([_tmdb, _omdb, _wikidata], _ids, _answers, _ => _wanted);

    // Nothing to fill: a description, a poster, a genre and an actor.
    private static TitleDetails Complete(int id, TitleSource from = TitleSource.Tmdb) =>
        new(id, TitleKind.Movie, "Heat", 1995, null, "A crew of thieves.", null, "/a.jpg", 170, [],
            Facts: new TitleFacts(["Crime"], [new PersonRef(1, "Al Pacino")], []) { Producers = [] }, From: from) { Extras = new TitleExtras() };

    private static TitleDetails Got(int id, TitleSource from) => Complete(id, from) with
    {
        Kind = TitleKind.Show, Name = "Game of Thrones", Year = 2011, EndYear = 2019, SeasonNumbers = [1, 2],
    };

    [Fact]
    public async Task AnImdbKeyedTitle_IsLinkedAndReadFromTmdb_OnceTmdbIsOn_UnderItsOwnKey()
    {
        _tmdb.OnFind("tt0944947", 1399).OnTitle(Got(1399, TitleSource.Tmdb));
        _omdb.OnTitle(Got(-944947, TitleSource.Omdb));

        var title = await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);

        Assert.Equal(-944947, title.TmdbId);
        Assert.True(title.AnsweredBy(TitleSource.Tmdb));
        Assert.Equal("tt0944947", title.ImdbId);
        Assert.Equal(1399, _ids.Get(-944947, TitleKind.Show).TmdbId);
        Assert.Empty(_omdb.TitleAsks);
    }

    [Fact]
    public async Task ATitleWithOnlyAPosterMissing_DoesNotAskWikidata()
    {
        _wikidata.IsOn = true;
        _omdb.OnTitle(Got(-944947, TitleSource.Omdb) with { PosterPath = null });
        _tmdb.IsOn = false;

        await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);

        Assert.Empty(_wikidata.TitleAsks);
    }

    [Fact]
    public async Task AMissingDescription_ComesFromWikipedia_WithItsAddress()
    {
        _wikidata.IsOn = true;
        _tmdb.IsOn = false;
        _omdb.OnTitle(Got(-944947, TitleSource.Omdb) with { Overview = null });
        _wikidata.OnTitle(Got(-944947, TitleSource.Wikidata) with { Overview = "An American series.", OverviewUrl = "https://en.wikipedia.org/wiki/Game_of_Thrones" });

        var title = await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);

        Assert.Equal(("An American series.", "https://en.wikipedia.org/wiki/Game_of_Thrones"), (title.Overview, title.OverviewUrl));
        Assert.True(title.AnsweredBy(TitleSource.Omdb));
    }

    [Fact]
    public async Task ATitleOnlyWikidataAnswered_LacksWhatAnyOtherSourceHas()
    {
        (_tmdb.IsOn, _omdb.IsOn, _wikidata.IsOn) = (false, false, true);
        _wikidata.OnTitle(Got(-944947, TitleSource.Wikidata) with { PosterPath = null });
        var stored = await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);
        Assert.False(Assembler.Lacks(stored));

        _omdb.IsOn = true;

        Assert.True(Assembler.Lacks(stored));
    }

    [Fact]
    public async Task ATitleTmdbDoesNotHave_StaysWithOmdb()
    {
        _omdb.OnTitle(Got(-944947, TitleSource.Omdb));

        var title = await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);

        Assert.True(title.AnsweredBy(TitleSource.Omdb));
        Assert.Null(_ids.Get(-944947, TitleKind.Show).TmdbId);
    }

    [Fact]
    public async Task ALinkedTitle_IsReadFromOmdbAgain_WhenTmdbIsSwitchedOff()
    {
        _ids.Link(-944947, TitleKind.Show, 1399);
        _tmdb.IsOn = false;
        _omdb.OnTitle(Got(-944947, TitleSource.Omdb));

        var title = await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);

        Assert.True(title.AnsweredBy(TitleSource.Omdb));
        Assert.Empty(_tmdb.TitleAsks);
        Assert.Empty(_tmdb.Resolves);
    }

    [Fact]
    public async Task ATitleOmdbHas_IsStillRead_WhileTmdbCannotLookItUp()
    {
        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.RateLimited, "TMDB request limit reached.");
        _omdb.OnTitle(Got(-944947, TitleSource.Omdb));

        var title = await Assembler.GetTitleAsync(-944947, TitleKind.Show, Ct);

        Assert.True(title.AnsweredBy(TitleSource.Omdb));
    }

    [Fact]
    public async Task ATmdbTitle_KeepsItsKey_AndIsNotLookedUp()
    {
        _tmdb.OnTitle(Got(1399, TitleSource.Tmdb) with { ImdbId = "tt0944947" });

        var title = await Assembler.GetTitleAsync(1399, TitleKind.Show, Ct);

        Assert.Equal((1399, "tt0944947"), (title.TmdbId, title.ImdbId));
        Assert.Empty(_omdb.TitleAsks);
    }

    [Fact]
    public async Task ASeasonOfALinkedShow_ComesFromTmdb_ByItsTmdbId()
    {
        _ids.Link(-944947, TitleKind.Show, 1399);
        _tmdb.OnSeason(1399, new SeasonDetails(1, []) { From = TitleSource.Tmdb });

        var season = await Assembler.GetSeasonAsync(-944947, 1, Ct);

        Assert.True(season.AnsweredBy(TitleSource.Tmdb, -944947));
        Assert.Empty(_omdb.SeasonAsks);
        Assert.Empty(_tmdb.Resolves);
    }

    // The failure names the key that would bring the title back, as it did when a key's sign picked the source.
    [Fact]
    public async Task WhenTheOnlySourceThatKnowsATitleIsOff_TheFailureNamesItsKey()
    {
        _tmdb.IsOn = false;

        var title = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Assembler.GetTitleAsync(949, TitleKind.Movie, Ct));
        var season = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Assembler.GetSeasonAsync(1399, 1, Ct));

        Assert.Equal(new MetadataProblem(UnavailableReason.NoKey, ApiService.Tmdb), title.Problem);
        Assert.Equal(new MetadataProblem(UnavailableReason.NoKey, ApiService.Tmdb), season.Problem);
        Assert.Empty(_omdb.TitleAsks);
    }

    [Fact]
    public async Task ACompleteTmdbAnswer_CostsNoOmdbRequest()
    {
        _tmdb.OnTitle(Complete(949) with { ImdbId = "tt0113277" });
        _omdb.OnTitle(Complete(-113277, TitleSource.Omdb));

        var title = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(TitleSource.Tmdb, title.From);
        Assert.Empty(_omdb.TitleAsks);
    }

    [Fact]
    public async Task AGap_IsFilledFromOmdb_AskedOnceInThirtyDays()
    {
        _tmdb.OnTitle(Complete(949) with { Overview = null, ImdbId = "tt0113277" });
        _omdb.OnTitle(Complete(-113277, TitleSource.Omdb) with { Overview = "OMDb's plot.", ImdbRating = 8.3, ImdbVotes = 700_000 });

        var first = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);
        _clock.Advance(TimeSpan.FromDays(29));
        var second = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal((949, "OMDb's plot.", 8.3), (first.TmdbId, first.Overview, first.ImdbRating));
        Assert.Equal(TitleSource.Tmdb | TitleSource.Omdb, first.From);
        Assert.Equal("OMDb's plot.", second.Overview);
        Assert.Single(_omdb.TitleAsks);

        _clock.Advance(TimeSpan.FromDays(2));
        await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(2, _omdb.TitleAsks.Count);
    }

    [Fact]
    public async Task WhenOmdbCannotFillTheGap_TmdbsAnswerComesBackWhole()
    {
        _tmdb.OnTitle(Complete(949) with { Overview = null, ImdbId = "tt0113277" });
        _omdb.Fails = new MetadataUnavailableException(UnavailableReason.RateLimited, "OMDb request limit reached.");

        var title = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Null(title.Overview);
        Assert.Equal("Heat", title.Name);
        Assert.Equal(TitleSource.Tmdb, title.From);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "tt0113277")]
    public async Task AGap_IsLeft_WhenOmdbIsOffOrTheTitleHasNoImdbId(bool omdbOn, string? imdbId)
    {
        _omdb.IsOn = omdbOn;
        _tmdb.OnTitle(Complete(949) with { Overview = null, ImdbId = imdbId });

        var title = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Null(title.Overview);
        Assert.Empty(_omdb.TitleAsks);
    }

    // OMDb's answer is the whole title there: nothing is left to fill it from, and TMDB is not asked for a title it lacks.
    [Fact]
    public async Task AGapInOmdbsOwnTitle_AsksNoOtherSource()
    {
        _omdb.OnTitle(Complete(-113277, TitleSource.Omdb) with { Overview = null });

        var title = await Assembler.GetTitleAsync(-113277, TitleKind.Movie, Ct);

        Assert.Null(title.Overview);
        Assert.Empty(_tmdb.TitleAsks);
    }

    [Fact]
    public async Task LinkAsync_GivesTheIdsTheTitleIsKnownByNow_AndLooksALinkedTitleUpOnce()
    {
        _tmdb.OnFind("tt0944947", 1399);

        Assert.Equal(1399, (await Assembler.LinkAsync(-944947, TitleKind.Show, Ct)).TmdbId);
        Assert.Equal(1399, (await Assembler.LinkAsync(-944947, TitleKind.Show, Ct)).TmdbId);
        Assert.Null((await Assembler.LinkAsync(-113277, TitleKind.Movie, Ct)).TmdbId);
        Assert.Equal(new TitleIds(949, TitleKind.Movie, null, 949), await Assembler.LinkAsync(949, TitleKind.Movie, Ct));
        Assert.Equal(1399, _ids.Get(-944947, TitleKind.Show).TmdbId);
    }

    [Fact]
    public async Task LinkAsync_PassesOnAFailureToLook()
    {
        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.Offline, "TMDB is unreachable.");

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => Assembler.LinkAsync(-944947, TitleKind.Show, Ct));
    }

    // ---- fields only a later source has -----------------------------------------------------------

    private static TitleDetails Scored() =>
        Complete(-113277, TitleSource.Omdb) with { Extras = new TitleExtras { RottenTomatoes = 84, Awards = "15 nominations" } };

    [Theory]
    [InlineData(TitleFields.CriticScores)]
    [InlineData(TitleFields.Awards | TitleFields.Genres)]
    public async Task AWantedFieldOnlyOmdbHas_IsAskedOfOmdb_Once(TitleFields wanted)
    {
        _wanted = wanted;
        _tmdb.OnTitle(Complete(949) with { ImdbId = "tt0113277" });
        _omdb.OnTitle(Scored());

        var title = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);
        await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(84, title.Extras!.RottenTomatoes);
        Assert.Equal(TitleSource.Tmdb | TitleSource.Omdb, title.From);
        Assert.Single(_omdb.TitleAsks);
    }

    // TMDB leaves out an age rating now and then. That is no reason to spend OMDb's daily thousand on every such title.
    [Fact]
    public async Task AWantedFieldTmdbGivesToo_CostsNoOmdbRequest()
    {
        _wanted = TitleFields.AgeRating | TitleFields.Countries | TitleFields.Writers | TitleFields.BoxOffice;
        _tmdb.OnTitle(Complete(949) with { ImdbId = "tt0113277" });
        _omdb.OnTitle(Scored());

        await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Empty(_omdb.TitleAsks);
    }

    [Fact]
    public async Task ATitleOmdbDoesNotHave_IsAskedForOnce()
    {
        _wanted = TitleFields.CriticScores;
        _tmdb.OnTitle(Complete(949) with { ImdbId = "tt0113277" });

        var title = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);
        await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(("Heat", "A crew of thieves."), (title.Name, title.Overview));
        Assert.Null(title.Unfilled);
        Assert.False(Assembler.Lacks(title));
        Assert.Single(_omdb.TitleAsks);
    }

    [Fact]
    public async Task WhenOmdbCannotBeAsked_TheTitleSaysWhy_AndStillLacksItsFields()
    {
        _wanted = TitleFields.CriticScores;
        _tmdb.OnTitle(Complete(949) with { ImdbId = "tt0113277" });
        _omdb.Fails = new MetadataUnavailableException(UnavailableReason.RateLimited, retryAt: _clock.GetUtcNow().AddHours(1), service: ApiService.Omdb);

        var title = await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(_omdb.Fails.Problem, title.Unfilled);
        Assert.True(Assembler.Lacks(title));
    }

    [Fact]
    public async Task AnAnswerKeptFromBeforeTheFieldsWereCollected_IsAskedForAgain()
    {
        _wanted = TitleFields.CriticScores;
        _answers.Put(949, TitleKind.Movie, TitleSource.Omdb, Scored() with { Extras = null });
        _tmdb.OnTitle(Complete(949) with { ImdbId = "tt0113277" });
        _omdb.OnTitle(Scored());

        Assert.Equal(84, (await Assembler.GetTitleAsync(949, TitleKind.Movie, Ct)).Extras!.RottenTomatoes);
    }

    [Fact]
    public void Lacks_IsAboutWhatReadingAgainWouldAdd()
    {
        var stored = Complete(949) with { ImdbId = "tt0113277" };
        Assert.False(Assembler.Lacks(stored));
        Assert.True(Assembler.Lacks(stored with { Extras = null })); // stored before the fields were collected
        var older = stored with { Facts = stored.Facts! with { Producers = null } };
        Assert.True(Assembler.Lacks(older)); // and before the producers were

        _wanted = TitleFields.CriticScores;
        Assert.True(Assembler.Lacks(stored));
        Assert.False(Assembler.Lacks(stored with { From = TitleSource.Tmdb | TitleSource.Omdb }));
        Assert.False(Assembler.Lacks(stored with { ImdbId = null })); // OMDb does not know it
        Assert.False(Assembler.Lacks(Complete(-113277, TitleSource.Omdb)));

        _omdb.IsOn = false;
        Assert.False(Assembler.Lacks(stored));

        _tmdb.IsOn = false;
        Assert.False(Assembler.Lacks(stored with { Extras = null })); // nobody to ask
        Assert.False(Assembler.Lacks(older));
    }
}
