using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>The episode a watch-together room moves on to. Sam reaches folder A only. The owner reaches both.</summary>
public sealed class NextEpisodeFileAfterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-next-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _rootA = new();
    private readonly TempLibrary _rootB = new();
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly ProgressStore _progress;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folderA;
    private readonly LibraryFolder _folderB;
    private readonly LocalLibrary _owner;
    private readonly Viewer _sam;
    private int _tmdbId = 100;

    public NextEpisodeFileAfterTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _progress = new ProgressStore(_db, _clock);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        var folders = new FolderStore(_db, _clock);
        _folderA = folders.Add(_rootA.Root);
        _folderB = folders.Add(_rootB.Root);
        _owner = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);
        var accounts = new AccountStore(_db, _clock);
        _sam = accounts.ViewerOf(accounts.Create("Sam", [_folderA.Id]));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _rootA.Dispose();
        _rootB.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int OwnerId => Viewer.Owner.UserId;

    private int? After(int fileId, Viewer? viewer = null) => _owner.ForViewer(viewer ?? Viewer.Owner).NextEpisodeFileAfter(fileId);

    private int Show(string name, params int[] episodesPerSeason)
    {
        var id = _titles.Upsert(new TitleDetails(
            _tmdbId++, TitleKind.Show, name, 2015, null, "About.", 8.0, "/p.jpg", 45, [.. Enumerable.Range(1, episodesPerSeason.Length)]));
        for (var season = 1; season <= episodesPerSeason.Length; season++)
        {
            _titles.UpsertEpisodes(id, new SeasonDetails(
                season,
                Enumerable.Range(1, episodesPerSeason[season - 1]).Select(n => new EpisodeDetails(season, n, $"{name} {season}x{n}", 45, null)).ToList()));
        }

        return id;
    }

    private async Task<int> FileIn(LibraryFolder folder, TempLibrary root, string relPath, int titleId, params (int Season, int Number)[] episodes)
    {
        root.File(relPath, 4096);
        await _scanner.ScanAsync(folder, Ct);
        var file = new FileStore(_db).ByFolder(folder.Id).Single(r => r.RelPath == relPath);
        Assert.True(_matches.SetMatch(file.Id, titleId, _titles.EpisodeIds(titleId, episodes), 1.0, "auto"));
        return file.Id;
    }

    private async Task<(int Show, int E1, int E2, int E3)> TwoSeasons()
    {
        var show = Show("Skippy", 2, 1);
        var e1 = await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1));
        var e2 = await FileIn(_folderA, _rootA, "Skippy.S01E02.mkv", show, (1, 2));
        var e3 = await FileIn(_folderA, _rootA, "Skippy.S02E01.mkv", show, (2, 1));
        return (show, e1, e2, e3);
    }

    [Fact]
    public async Task FollowsPlayOrder_AcrossSeasons()
    {
        var (_, e1, e2, e3) = await TwoSeasons();

        Assert.Equal(e2, After(e1));
        Assert.Equal(e3, After(e2));
        Assert.Equal(e2, After(e1, _sam));
    }

    [Fact]
    public async Task LastEpisode_HasNone()
    {
        var (_, _, _, e3) = await TwoSeasons();

        Assert.Null(After(e3));
    }

    [Fact]
    public async Task AFilm_HasNone()
    {
        var film = _titles.Upsert(new TitleDetails(_tmdbId++, TitleKind.Movie, "Heat", 1995, null, "About.", 7.0, "/p.jpg", 100, []));
        var file = await FileIn(_folderA, _rootA, "Heat (1995).mkv", film);

        Assert.Null(After(file));
    }

    [Fact]
    public async Task AWatchedNextEpisode_IsStillNext()
    {
        var (_, e1, e2, _) = await TwoSeasons();
        _progress.SetWatched(OwnerId, e2, true);

        Assert.Equal(e2, After(e1));
    }

    [Fact]
    public async Task TheViewersOwnResumePoint_DoesNotCount()
    {
        var (show, e1, e2, e3) = await TwoSeasons();
        _progress.Save(OwnerId, e3, 600, 2700);
        Assert.Equal(e3, _owner.NextEpisodeFileId(show));

        Assert.Equal(e2, After(e1));
    }

    [Fact]
    public async Task ANextEpisodeTheViewerCantReach_IsPassedOver()
    {
        var show = Show("Skippy", 3);
        var e1 = await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1));
        var e2 = await FileIn(_folderB, _rootB, "Skippy.S01E02.mkv", show, (1, 2));
        var e3 = await FileIn(_folderA, _rootA, "Skippy.S01E03.mkv", show, (1, 3));

        Assert.Equal(e2, After(e1));
        Assert.Equal(e3, After(e1, _sam));
        Assert.Null(After(e2, _sam));
    }

    [Fact]
    public async Task AHiddenNextEpisode_IsPassedOver()
    {
        var (_, e1, e2, e3) = await TwoSeasons();

        _owner.SetHidden(TargetKind.File, e2, true);

        Assert.Equal(e3, After(e1));
        Assert.Equal(e3, After(e1, _sam));
    }

    [Fact]
    public async Task AMissingNextEpisode_IsTheAnswer()
    {
        var (_, e1, e2, _) = await TwoSeasons();

        File.Delete(_rootA.PathOf("Skippy.S01E02.mkv"));
        await _scanner.ScanAsync(_folderA, Ct);

        Assert.Equal(e2, After(e1));
    }

    [Fact]
    public async Task NextEpisodeFileAfter_PrefersAPresentCopy()
    {
        var (show, e1, _, _) = await TwoSeasons();
        var copy = await FileIn(_folderA, _rootA, "Skippy.S01E02.x265.mkv", show, (1, 2));

        // The copy that comes first in play order is gone from disk. The other copy of the same episode is there.
        File.Delete(_rootA.PathOf("Skippy.S01E02.mkv"));
        await _scanner.ScanAsync(_folderA, Ct);

        Assert.Equal(copy, After(e1));
    }
}
