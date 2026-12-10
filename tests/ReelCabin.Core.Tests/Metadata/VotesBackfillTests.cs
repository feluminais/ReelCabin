using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class VotesBackfillTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-votes-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _imdb = new();
    private readonly ActivityHub _hub = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly MetadataCacheStore _store;
    private readonly MetadataCache _cache;
    private readonly VotesBackfill _backfill;
    private readonly HashSet<(int, TitleKind)> _library = [];

    public VotesBackfillTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _store = new MetadataCacheStore(_db, _clock);
        _cache = new MetadataCache(_tmdb, _store, (id, kind) => _library.Contains((id, kind)),
            () => RatingSource.Tmdb, _imdb, _clock);
        _backfill = new VotesBackfill(_cache, _titles, _hub);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private TitleDetails AddToLibrary(int id, double? rating = 7.4, int votes = 0, double? imdbRating = 7.3, int imdbVotes = 554_000)
    {
        var d = Movie(id, rating, votes, imdbRating, imdbVotes);
        _titles.Upsert(d);
        _library.Add((id, d.Kind));
        return d;
    }

    private static TitleDetails Movie(int id, double? rating = 7.4, int votes = 0, double? imdbRating = 7.3, int imdbVotes = 554_000) =>
        new(id, TitleKind.Movie, $"Movie {id}", 2022, null, "Overview", rating, "/p.jpg", 120, [],
            ImdbId: $"tt{id}", ImdbRating: imdbRating, ImdbVotes: imdbVotes, From: TitleSource.Tmdb)
        {
            TmdbVotes = votes,
        };

    [Fact]
    public void WithoutTmdbVotes_ListsOnlyLibraryTmdbTitlesMissingVoteCounts()
    {
        AddToLibrary(1, rating: 7.4, votes: 0);
        var zeroVotes = AddToLibrary(2, rating: 6.5, votes: 0);
        var hasVotes = AddToLibrary(3, rating: 7.2, votes: 2_700);
        var noRating = AddToLibrary(4, rating: null, votes: 0);
        AddToLibrary(-113277, rating: 8.1, votes: 0);

        _store.PutTitle(CacheScope.Library, zeroVotes, _clock.GetUtcNow(), null);
        _store.PutTitle(CacheScope.Library, hasVotes, _clock.GetUtcNow(), null);
        _store.PutTitle(CacheScope.Library, noRating, _clock.GetUtcNow(), null);

        var needed = _titles.WithoutTmdbVotes();

        Assert.Equal([(1, TitleKind.Movie), (2, TitleKind.Movie)], needed);
    }

    [Fact]
    public async Task Run_BackfillsMissingVotes_AndDoesNotLoopWhenASecondRunStarts()
    {
        var t1 = AddToLibrary(10, rating: 7.4, votes: 0);
        var t2 = AddToLibrary(20, rating: 6.5, votes: 0);
        _store.PutTitle(CacheScope.Library, t1, _clock.GetUtcNow(), _clock.GetUtcNow());
        _store.PutTitle(CacheScope.Library, t2, _clock.GetUtcNow(), _clock.GetUtcNow());

        _tmdb.OnTitle(Movie(10, rating: 7.4, votes: 4200, imdbRating: null, imdbVotes: 0))
            .OnTitle(Movie(20, rating: 6.5, votes: 0, imdbRating: null, imdbVotes: 0));

        Assert.Equal(1, await _backfill.RunAsync(Ct));
        Assert.Equal(2, _tmdb.TitleFetches.Count);
        Assert.Empty(_imdb.TitleCalls);
        var stored10 = _store.GetTitle(CacheScope.Library, 10, TitleKind.Movie)!.Details;
        Assert.Equal(4200, stored10.TmdbVotes);
        Assert.Equal((7.3, 554_000), (stored10.ImdbRating, stored10.ImdbVotes));

        // Movie 20 genuinely had 0 votes and was already attempted in this session. No redundant fetch.
        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Equal(2, _tmdb.TitleFetches.Count);
    }

    [Fact]
    public async Task Run_StopsWhenOffline_AndLogsWarningOnServerError()
    {
        var t1 = AddToLibrary(10, rating: 7.4, votes: 0);
        var t2 = AddToLibrary(20, rating: 6.5, votes: 0);
        _store.PutTitle(CacheScope.Library, t1, _clock.GetUtcNow(), null);
        _store.PutTitle(CacheScope.Library, t2, _clock.GetUtcNow(), null);
        _tmdb.OnTitle(Movie(20, rating: 6.5, votes: 500, imdbRating: null, imdbVotes: 0));
        _tmdb.FailingTitles[10] = new MetadataUnavailableException(UnavailableReason.Offline, "Offline");

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Empty(_tmdb.TitleFetches); // stopped at 10 before asking for 20

        _tmdb.FailingTitles[10] = new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 404.");
        Assert.Equal(1, await _backfill.RunAsync(Ct)); // skips 10 with warning, still fetches 20
        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Warning && e.Message == "Couldn't fetch a title's vote count.");
        Assert.Equal(500, _store.GetTitle(CacheScope.Library, 20, TitleKind.Movie)!.Details.TmdbVotes);
    }
}
