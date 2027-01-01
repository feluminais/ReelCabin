using Microsoft.Data.Sqlite;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Library;

/// <summary>A show held in two versions goes on in the one that was being watched.</summary>
public sealed class EpisodeCopiesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-copies-" + Guid.NewGuid().ToString("N"));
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
    private readonly LocalLibrary _library;
    private readonly int _show;

    public EpisodeCopiesTests()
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
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);

        _show = _titles.Upsert(new TitleDetails(100, TitleKind.Show, "Skippy", 2015, null, "About.", 8.0, "/p.jpg", 45, [1, 2]));
        foreach (var season in new[] { 1, 2 })
        {
            _titles.UpsertEpisodes(_show, new SeasonDetails(
                season, Enumerable.Range(1, 3).Select(n => new EpisodeDetails(season, n, $"Episode {season}x{n}", 45, null)).ToList()));
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _rootA.Dispose();
        _rootB.Dispose();
    }

    private async Task<int> File(string relPath, int season, int number, bool second = false)
    {
        var (folder, root) = second ? (_folderB, _rootB) : (_folderA, _rootA);
        root.File(relPath, 4096);
        await _scanner.ScanAsync(folder, TestContext.Current.CancellationToken);
        var file = new FileStore(_db).ByFolder(folder.Id).Single(r => r.RelPath == relPath);
        Assert.True(_matches.SetMatch(file.Id, _show, _titles.EpisodeIds(_show, [(season, number)]), 1.0, "auto"));
        return file.Id;
    }

    private void Finish(int fileId)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        _progress.SetWatched(Viewer.Owner.UserId, fileId, true);
    }

    private void Play(int fileId, double position)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        _progress.Save(Viewer.Owner.UserId, fileId, position, 2700);
    }

    /// <summary>Home, Play on the title, the episode's own row and a watch-together room all give the same file.</summary>
    private void AssertNext(int expected, int after, int season, int number)
    {
        Assert.Equal(expected, Assert.Single(_library.ContinueWatching(10)).FileId);
        Assert.Equal(expected, _library.NextEpisodeFileId(_show));
        Assert.Equal(expected, RowFile(season, number));
        Assert.Equal(expected, _library.NextEpisodeFileAfter(after));
    }

    private int? RowFile(int season, int number) =>
        _library.Title(_show)!.Seasons.Single(s => s.Number == season).Episodes.Single(e => e.Number == number).FileId;

    [Theory]
    // Two folders of the show.
    [InlineData(@"Skippy\HD\Skippy.S01E01.mkv", @"Skippy\HD\Skippy.S01E02.mkv", @"Skippy\4K\Skippy.S01E02.mkv")]
    // Two versions side by side.
    [InlineData(@"Skippy\Skippy.S01E01.2160p.WEB.mkv", @"Skippy\Skippy.S01E02.2160p.WEB.mkv", @"Skippy\Skippy.S01E02.1080p.WEB.mkv")]
    [InlineData(@"Skippy\Skippy.S01E01.1080p.WEB.mkv", @"Skippy\Skippy.S01E02.1080p.AMZN.mkv", @"Skippy\Skippy.S01E02.2160p.WEB.mkv")]
    // UHD names the disc here. The resolution is 1080p.
    [InlineData(@"Skippy\Skippy.S01E01.1080p.UHD.mkv", @"Skippy\Skippy.S01E02.1080p.mkv", @"Skippy\Skippy.S01E02.4K.UHD.mkv")]
    // One resolution, two releases.
    [InlineData(@"Skippy\Skippy.S01E01.1080p.NTb.mkv", @"Skippy\Skippy.S01E02.1080p.NTb.mkv", @"Skippy\Skippy.S01E02.1080p.FLUX.mkv")]
    [InlineData(@"Skippy\Skippy S01E01.mkv", @"Skippy\Skippy S01E02.mkv", @"Skippy\Skippy S01E02 Extended.mkv")]
    public async Task TheNextEpisode_IsTheSameVersion(string played, string same, string other)
    {
        var first = await File(played, 1, 1);
        var sameId = await File(same, 1, 2);
        var otherId = await File(other, 1, 2);

        Finish(first);

        AssertNext(sameId, first, 1, 2);
        Assert.NotEqual(otherId, sameId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNextEpisode_StaysInItsLibraryFolder(bool second)
    {
        var inA = (await File(@"Skippy\Skippy.S01E01.mkv", 1, 1), await File(@"Skippy\Skippy.S01E02.mkv", 1, 2));
        var inB = (await File(@"Skippy\Skippy.S01E01.mkv", 1, 1, second: true), await File(@"Skippy\Skippy.S01E02.mkv", 1, 2, second: true));
        var (first, next) = second ? inB : inA;

        Finish(first);

        AssertNext(next, first, 1, 2);
    }

    [Fact]
    public async Task TheNextSeason_IsTheSameVersion()
    {
        var last = await File(@"Skippy\HD\Season 1\Skippy.S01E03.mkv", 1, 3);
        await File(@"Skippy\4K\Season 2\Skippy.S02E01.mkv", 2, 1);
        var next = await File(@"Skippy\HD\Season 2\Skippy.S02E01.mkv", 2, 1);

        Finish(last);

        AssertNext(next, last, 2, 1);
    }

    [Fact]
    public async Task WithoutThatVersionOnDisk_TheOtherOnePlays()
    {
        var first = await File(@"Skippy\HD\Skippy.S01E01.mkv", 1, 1);
        await File(@"Skippy\HD\Skippy.S01E02.mkv", 1, 2);
        var other = await File(@"Skippy\4K\Skippy.S01E02.mkv", 1, 2);
        System.IO.File.Delete(_rootA.PathOf(@"Skippy\HD\Skippy.S01E02.mkv"));
        await _scanner.ScanAsync(_folderA, TestContext.Current.CancellationToken);

        Finish(first);

        AssertNext(other, first, 1, 2);
    }

    [Fact]
    public async Task AVersionStartedEarlier_IsGoneOnWith_ButAQuickLookIsNot()
    {
        var first = await File(@"Skippy\HD\Skippy.S01E01.mkv", 1, 1);
        var same = await File(@"Skippy\HD\Skippy.S01E02.mkv", 1, 2);
        var other = await File(@"Skippy\4K\Skippy.S01E02.mkv", 1, 2);
        Play(other, 20);
        Finish(first);

        AssertNext(same, first, 1, 2);

        Play(other, 900);
        Finish(first);

        Assert.Equal(other, Assert.Single(_library.ContinueWatching(10)).FileId);
        Assert.Equal(other, RowFile(1, 2));
    }

    [Fact]
    public async Task WithNothingPlayed_ThePageAndPlayAgree()
    {
        await File(@"Skippy\HD\Skippy.S01E01.mkv", 1, 1);
        await File(@"Skippy\4K\Skippy.S01E01.mkv", 1, 1);

        Assert.Equal(_library.NextEpisodeFileId(_show), RowFile(1, 1));
    }
}
