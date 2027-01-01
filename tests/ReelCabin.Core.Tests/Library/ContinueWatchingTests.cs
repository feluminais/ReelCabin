using Dapper;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>What Continue watching lists and leaves out. Each play is a minute after the one before it.</summary>
public sealed class ContinueWatchingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-continue-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _root = new();
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly ProgressStore _progress;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;
    private readonly Viewer _sam;
    private int _tmdbId = 100;

    public ContinueWatchingTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _progress = new ProgressStore(_db, _clock);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = new FolderStore(_db, _clock).Add(_root.Root);
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);
        var accounts = new AccountStore(_db, _clock);
        _sam = accounts.ViewerOf(accounts.Create("Sam", [_folder.Id]));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _root.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IReadOnlyList<ContinueItem> Listed(Viewer? viewer = null) => _library.ForViewer(viewer ?? Viewer.Owner).ContinueWatching(10);

    private int Movie(string name) => _titles.Upsert(new TitleDetails(
        _tmdbId++, TitleKind.Movie, name, 2020, null, $"About {name}.", 7.0, "/p.jpg", 100, []));

    private int Show(string name, int episodes)
    {
        var id = _titles.Upsert(new TitleDetails(_tmdbId++, TitleKind.Show, name, 2015, null, "About.", 8.0, "/p.jpg", 45, [1]));
        _titles.UpsertEpisodes(id, new SeasonDetails(
            1, Enumerable.Range(1, episodes).Select(n => new EpisodeDetails(1, n, $"{name} episode {n}", 45, null)).ToList()));
        return id;
    }

    private async Task<int> Linked(string relPath, int titleId, params (int Season, int Number)[] episodes)
    {
        _root.File(relPath, 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var file = new FileStore(_db).ByFolder(_folder.Id).Single(r => r.RelPath == relPath);
        Assert.True(_matches.SetMatch(file.Id, titleId, _titles.EpisodeIds(titleId, episodes), 1.0, "auto"));
        return file.Id;
    }

    private async Task<(int Show, int[] Files)> Skippy(int episodes)
    {
        var show = Show("Skippy", episodes);
        var files = new int[episodes];
        for (var n = 1; n <= episodes; n++) files[n - 1] = await Linked($"Skippy\\Skippy.S01E0{n}.mkv", show, (1, n));
        return (show, files);
    }

    private void Play(int fileId, double position, double duration, Viewer? viewer = null)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        _progress.Save((viewer ?? Viewer.Owner).UserId, fileId, position, duration);
    }

    private void Finish(int fileId)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        _progress.SetWatched(Viewer.Owner.UserId, fileId, true);
    }

    // ---- A quick look ----

    [Theory]
    [InlineData(179, 7200, false)]
    [InlineData(180, 7200, true)]
    [InlineData(59, 1200, false)]
    [InlineData(60, 1200, true)]
    [InlineData(179, 0, false)] // a length nobody knows
    [InlineData(180, 0, true)]
    public async Task AFilm_IsListedAfterThreeMinutesOrATwentiethOfIt(double position, double duration, bool listed)
    {
        var film = Movie("Heat");
        var file = await Linked("Heat (1995).mkv", film);

        Play(file, position, duration);

        Assert.Equal(listed, Listed().Count == 1);
        // It still resumes from its own page.
        Assert.Equal(position, Assert.Single(_library.Title(film)!.Files).PositionS);
        Assert.True(_library.Titles(TitleKind.Movie, TitleSort.Name, false).Single().State!.Resumes);
    }

    [Fact]
    public async Task ALookAtTheNextEpisode_KeepsTheShowListedAtIt()
    {
        var (_, files) = await Skippy(3);
        Finish(files[0]);
        var finishedAt = Assert.Single(Listed()).LastPlayed;

        Play(files[1], 20, 2700);

        var item = Assert.Single(Listed());
        Assert.Equal((files[1], true, 0d, finishedAt), (item.FileId, item.IsNext, item.PositionS, item.LastPlayed));
        Assert.True(item.State!.Resumes); // playing it starts at 0:20
    }

    [Fact]
    public async Task ALookAtALaterEpisode_DoesNotMoveTheShow()
    {
        var (show, files) = await Skippy(5);
        Play(files[1], 900, 2700);

        Play(files[4], 20, 2700);

        Assert.Equal(files[1], Assert.Single(Listed()).FileId);
        Assert.Equal(files[1], _library.NextEpisodeFileId(show));
    }

    [Fact]
    public async Task AShowOnlyLookedAt_IsNotListed_AndResumesFromItsPage()
    {
        var (show, files) = await Skippy(3);

        Play(files[1], 20, 2700);

        Assert.Empty(Listed());
        Assert.Equal(files[1], _library.NextEpisodeFileId(show));
    }

    // ---- Taken off by hand ----

    [Fact]
    public async Task DismissContinue_TakesTheTitleOffThisListOnly()
    {
        var heat = Movie("Heat");
        var file = await Linked("Heat (1995).mkv", heat);
        var (show, files) = await Skippy(2);
        Play(file, 600, 7200);
        Play(files[0], 900, 2700);
        var changed = 0;
        _library.Changed += () => changed++;

        _library.DismissContinue(heat);

        Assert.Equal([show], Listed().Select(i => i.TitleId));
        Assert.Equal(1, changed);
        Assert.Equal(600, Assert.Single(_library.Title(heat)!.Files).PositionS);
        Assert.Contains(_library.RecentlyAdded(10), c => c.TitleId == heat);
        Assert.True(_library.Titles(TitleKind.Movie, TitleSort.Name, false).Single().State!.Resumes);
    }

    [Fact]
    public async Task DismissContinue_ReturnsOnceTheTitleIsPlayedAgain()
    {
        var (show, files) = await Skippy(3);
        Finish(files[0]);
        _library.DismissContinue(show);
        Assert.Empty(Listed());

        Play(files[1], 20, 2700); // a quick look is no play
        Assert.Empty(Listed());

        Play(files[1], 900, 2700);
        Assert.Equal(files[1], Assert.Single(Listed()).FileId);

        _library.DismissContinue(show);
        Assert.Empty(Listed());
        Play(files[1], 2690, 2700);
        Finish(files[1]);
        Assert.Equal(files[2], Assert.Single(Listed()).FileId);
    }

    [Fact]
    public async Task DismissContinue_IsPerAccount_AndRestoreTakesItBack()
    {
        var heat = Movie("Heat");
        var file = await Linked("Heat (1995).mkv", heat);
        Play(file, 600, 7200);
        Play(file, 900, 7200, _sam);

        _library.ForViewer(_sam).DismissContinue(heat);

        Assert.Empty(Listed(_sam));
        Assert.Single(Listed());

        _library.ForViewer(_sam).RestoreContinue(heat);

        Assert.Equal(900, Assert.Single(Listed(_sam)).PositionS);
    }

    [Fact]
    public async Task DismissContinue_TitleNotOnTheList_ChangesNothing()
    {
        var heat = Movie("Heat");
        await Linked("Heat (1995).mkv", heat);
        var changed = 0;
        _library.Changed += () => changed++;

        _library.DismissContinue(heat);
        _library.DismissContinue(9999);

        Assert.Equal(0, changed);
        using var connection = _db.Open();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM continue_dismissed"));
    }
}
