using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class FieldsBackfillTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-fields-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeTitleSource _tmdb = new(TitleSource.Tmdb);
    private readonly FakeTitleSource _omdb = new(TitleSource.Omdb);
    private readonly FakeRatingLookup _imdb = new();
    private readonly TitleStore _titles;
    private readonly MetadataCacheStore _store;
    private readonly FieldsBackfill _backfill;
    private TitleFields _wanted = TitleFields.Genres;

    public FieldsBackfillTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        var hub = new ActivityHub(_clock);
        _titles = new TitleStore(db, _clock);
        _store = new MetadataCacheStore(db, _clock);
        var ids = new TitleIdStore(db);
        var assembler = new TitleAssembler([_tmdb, _omdb], ids, new SourceAnswerStore(db, _clock), _ => _wanted);
        var none = new FakeMetadataProvider();
        var cache = new MetadataCache(new MetadataSources(none, none, () => true, () => true, assembler, ids), _store,
            (id, kind) => _titles.ByTmdb(id, kind) is not null, () => RatingSource.Tmdb, _imdb, _clock, () => true, lacks: assembler.Lacks);
        _backfill = new FieldsBackfill(cache, _titles, hub, _clock);
    }

    public void Dispose()
    {
        _backfill.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ImdbId(int id) => $"tt000000{id}";

    private static TitleDetails Movie(int id) => new(id, TitleKind.Movie, $"Movie {id}", 2000, null, "Text.", 7, "/p.jpg", 100, [],
        Ongoing: false, ImdbId: ImdbId(id), Facts: new TitleFacts(["Drama"], [new PersonRef(1, "Ann")], []) { Producers = [] }, From: TitleSource.Tmdb);

    private static TitleDetails WithFields(int id) => Movie(id) with
    {
        Facts = Movie(id).Facts! with { Keywords = ["heist"] }, Extras = new TitleExtras { Tagline = "New." },
    };

    // A library title as an older version left it: no fields, and its IMDb rating looked up already.
    private void Stored(int id, TitleDetails? details = null)
    {
        _titles.Upsert(details ?? Movie(id));
        _store.PutTitle(CacheScope.Library, (details ?? Movie(id)) with { ImdbRating = 8.1, ImdbVotes = 10 }, _clock.GetUtcNow(), _clock.GetUtcNow());
        _tmdb.OnTitle(WithFields(id));
    }

    private TitleDetails Cached(int id) => _store.GetTitle(CacheScope.Library, id, TitleKind.Movie)!.Details;

    [Fact]
    public async Task ATitleStoredWithoutTheFields_GetsThem_InTheCacheAndTheLibrary_AndIsReadOnce()
    {
        Stored(1);

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Equal("New.", Cached(1).Extras!.Tagline);
        Assert.Equal(["heist"], _titles.Facts(1, TitleKind.Movie)!.Keywords);
        Assert.Single(_tmdb.TitleAsks);
        Assert.Empty(_omdb.TitleAsks);
    }

    // With an OMDb key each rating is a request, and hundreds of stored titles have theirs.
    [Fact]
    public async Task TheImdbRatingATitleHas_IsNotLookedUpAgain()
    {
        Stored(1);

        await _backfill.RunAsync(Ct);

        Assert.Equal((8.1, 10), (Cached(1).ImdbRating, Cached(1).ImdbVotes));
        Assert.Empty(_imdb.TitleCalls);
    }

    [Fact]
    public async Task AFieldOnlyOmdbHas_FillsTheStoredTitles_OnceItIsWanted()
    {
        Stored(1, WithFields(1));
        _omdb.OnTitle(Movie(1) with { TmdbId = ImdbKeys.FromImdb(ImdbId(1))!.Value, From = TitleSource.Omdb, Extras = new TitleExtras { RottenTomatoes = 84 } });
        Assert.Equal(0, await _backfill.RunAsync(Ct));

        _wanted = TitleFields.CriticScores;

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        Assert.Equal((84, "New."), (Cached(1).Extras!.RottenTomatoes, Cached(1).Extras!.Tagline));
    }

    // Opening the title's page reads it again first, and stores it in the cache only.
    [Fact]
    public async Task FieldsTheCacheGotMeanwhile_ReachTheLibrary_WithoutARequest()
    {
        Stored(1);
        _store.PutTitle(CacheScope.Library, WithFields(1), _clock.GetUtcNow(), _clock.GetUtcNow());

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Equal(["heist"], _titles.Facts(1, TitleKind.Movie)!.Keywords);
        Assert.Empty(_tmdb.TitleAsks);
    }

    [Fact]
    public async Task ATitleTmdbHasDropped_IsAskedForOnce_AndTheRestGoOn()
    {
        Stored(1);
        Stored(2);
        _tmdb.Forget(1);

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Equal(2, _tmdb.TitleAsks.Count);
        Assert.NotNull(Cached(2).Extras);
        Assert.Null(Cached(1).Extras);
    }

    [Fact]
    public async Task WhenTmdbCannotBeAsked_TheRunStops_AndTheNextCarriesOn()
    {
        Stored(1);
        Stored(2);
        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.Offline);

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Single(_tmdb.TitleAsks);

        _tmdb.Fails = null;
        Assert.Equal(2, await _backfill.RunAsync(Ct));
    }

    [Fact]
    public async Task ThreeErrorsInARow_EndTheRun_AndTheNextOneGoesOnBehindThem()
    {
        for (var id = 1; id <= 5; id++) Stored(id);
        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.ServerError);

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Equal(3, _tmdb.TitleAsks.Count);

        _tmdb.Fails = null;
        Assert.Equal(2, await _backfill.RunAsync(Ct));
    }

    // TMDB still answers, so without a stop every title left would be read again for nothing.
    [Fact]
    public async Task WhenOmdbsAllowanceIsUsedUp_TheRunStopsAtTheFirstTitle()
    {
        Stored(1, WithFields(1));
        Stored(2, WithFields(2));
        _wanted = TitleFields.Awards;
        _omdb.Fails = new MetadataUnavailableException(UnavailableReason.RateLimited, retryAt: _clock.GetUtcNow().AddHours(1));

        await _backfill.RunAsync(Ct);

        Assert.Single(_tmdb.TitleAsks);
    }
}
