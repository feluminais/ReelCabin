using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class TmdbLinkBackfillTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-link-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTitleSource _tmdb = new(TitleSource.Tmdb);
    private readonly FakeTitleSource _omdb = new(TitleSource.Omdb);
    private readonly ActivityHub _hub = new();
    private readonly TitleStore _titles;
    private readonly WatchlistStore _saved;
    private readonly TmdbLinkBackfill _backfill;

    // What the cache holds for each title, and the refreshes asked for. A refresh that works stores TMDB's answer.
    private readonly Dictionary<(int Key, TitleKind Kind), TitleDetails> _stored = [];
    private readonly List<(int Key, TitleKind Kind)> _refreshed = [];
    private RefreshState _refreshEnds = RefreshState.Updated;
    private bool _tmdbKey = true;

    public TmdbLinkBackfillTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(db);
        _saved = new WatchlistStore(db);
        var assembler = new TitleAssembler([_tmdb, _omdb], new TitleIdStore(db), new SourceAnswerStore(db));
        _backfill = new TmdbLinkBackfill(assembler, _titles, (key, kind) => _stored.GetValueOrDefault((key, kind)),
            Refresh, () => _tmdbKey, _hub);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private Task<RefreshState> Refresh(int key, TitleKind kind, CancellationToken ct)
    {
        _refreshed.Add((key, kind));
        if (_refreshEnds == RefreshState.Updated) _stored[(key, kind)] = Title(key, kind, TitleSource.Tmdb);
        return Task.FromResult(_refreshEnds);
    }

    private static TitleDetails Title(int key, TitleKind kind, TitleSource from) =>
        new(key, kind, "A title", 2011, null, null, null, null, null, [], From: from);

    // A title as OMDb stored it, in the library or on the watchlist.
    private void Held(int key, TitleKind kind, bool saved = false)
    {
        if (saved) _saved.Add(Title(key, kind, TitleSource.Omdb));
        else _titles.Upsert(Title(key, kind, TitleSource.Omdb));
        _stored[(key, kind)] = Title(key, kind, TitleSource.Omdb);
    }

    [Fact]
    public async Task EveryImdbKeyedTitleTmdbHas_IsRefreshedFromIt_TheOthersCostOneLookEach()
    {
        Held(-944947, TitleKind.Show);
        Held(-113277, TitleKind.Movie); // TMDB does not have it
        Held(949, TitleKind.Movie);     // TMDB's already
        Held(-903747, TitleKind.Show, saved: true);
        _tmdb.OnFind("tt0944947", 1399).OnFind("tt0903747", 1396);

        Assert.Equal(2, await _backfill.RunAsync(Ct));

        Assert.Equal([(-944947, TitleKind.Show), (-903747, TitleKind.Show)], _refreshed);
        Assert.Equal(3, _tmdb.Resolves.Count);
        Assert.Empty(_omdb.TitleAsks);
    }

    [Fact]
    public async Task ASecondRun_RefreshesNothing_AndLooksNoTitleUpAgain()
    {
        Held(-944947, TitleKind.Show);
        Held(-113277, TitleKind.Movie); // TMDB does not have it
        _tmdb.OnFind("tt0944947", 1399);
        await _backfill.RunAsync(Ct);
        _refreshed.Clear();
        _tmdb.Resolves.Clear();

        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Empty(_refreshed);
        Assert.DoesNotContain(_tmdb.Resolves, asked => asked.TmdbId is null); // a title whose TMDB id is known costs no request
    }

    [Fact]
    public async Task WithoutATmdbKey_NothingIsAsked()
    {
        _tmdbKey = false;
        Held(-944947, TitleKind.Show);

        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Empty(_tmdb.Resolves);
    }

    [Fact]
    public async Task WhenTmdbStopsAnswering_TheRunStops_AndTheNextOneCarriesOn()
    {
        Held(-944947, TitleKind.Show);
        Held(-903747, TitleKind.Show);
        _tmdb.OnFind("tt0944947", 1399).OnFind("tt0903747", 1396);
        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.Offline, "TMDB is unreachable.");

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Single(_tmdb.Resolves);

        _tmdb.Fails = null;
        Assert.Equal(2, await _backfill.RunAsync(Ct));
    }

    // The request limit can run out between finding a title and reading it.
    [Fact]
    public async Task ATitleFoundButNotRefreshed_IsRefreshedByTheNextRun()
    {
        Held(-944947, TitleKind.Show);
        Held(-903747, TitleKind.Show);
        _tmdb.OnFind("tt0944947", 1399).OnFind("tt0903747", 1396);
        _refreshEnds = RefreshState.Limited;

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Single(_refreshed);

        _refreshEnds = RefreshState.Updated;
        Assert.Equal(2, await _backfill.RunAsync(Ct));
    }

    // Only that title waits: it was refreshed by hand a moment ago, or TMDB failed on it.
    [Theory]
    [InlineData(RefreshState.Cooldown)]
    [InlineData(RefreshState.Failed)]
    public async Task ATitleThatCannotBeRefreshedNow_DoesNotStopTheRun(RefreshState ends)
    {
        Held(-944947, TitleKind.Show);
        Held(-903747, TitleKind.Show);
        _tmdb.OnFind("tt0944947", 1399).OnFind("tt0903747", 1396);
        _refreshEnds = ends;

        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Equal(2, _refreshed.Count);
    }

    [Fact]
    public async Task ThreeErrorsInARow_EndTheRun_AndTheNextOneGoesOnBehindThem()
    {
        for (var n = 1; n <= 5; n++)
        {
            Held(-n, TitleKind.Movie);
            _tmdb.OnFind(ImdbKeys.ToImdb(-n), n);
        }

        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 500.");

        Assert.Equal(0, await _backfill.RunAsync(Ct));
        Assert.Equal(3, _tmdb.Resolves.Count);

        _tmdb.Fails = null;
        Assert.Equal(2, await _backfill.RunAsync(Ct));
    }

    [Fact]
    public async Task ThreeRefreshesThatFailInARow_EndTheRun()
    {
        for (var n = 1; n <= 5; n++)
        {
            Held(-n, TitleKind.Movie);
            _tmdb.OnFind(ImdbKeys.ToImdb(-n), n);
        }

        _refreshEnds = RefreshState.Failed;

        await _backfill.RunAsync(Ct);

        Assert.Equal(3, _refreshed.Count);
    }

    [Fact]
    public async Task ATitleTmdbCannotLookUp_IsSkipped_AndSaidInActivity()
    {
        Held(-944947, TitleKind.Show);
        _tmdb.Fails = new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 500.");

        Assert.Equal(0, await _backfill.RunAsync(Ct));

        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Warning && e.Message == "Couldn't look up a title on TMDB.");
    }
}
