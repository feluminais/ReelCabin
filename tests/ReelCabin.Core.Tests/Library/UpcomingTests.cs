using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>What Home's Upcoming row lists and leaves out.</summary>
public sealed class UpcomingTests : IDisposable
{
    private static readonly DateOnly Today = new(2027, 1, 2);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-upcoming-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _root = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;
    private int _tmdbId = 100;

    public UpcomingTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub());
        _folder = new FolderStore(_db).Add(_root.Root);
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, driveTypeOf: _ => DriveType.Fixed);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _root.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (int Season, int Number, int InDays) On(int season, int number, int inDays) => (season, number, inDays);

    // A show with a file of its first episode, which aired long ago, and these episodes still to come.
    private async Task<int> Show(string name, params (int Season, int Number, int InDays)[] coming)
    {
        var id = _titles.Upsert(new TitleDetails(_tmdbId++, TitleKind.Show, name, 2015, null, "About.", 8.0, "/p.jpg", 45, [1]));
        foreach (var season in coming.Append(On(1, 1, -300)).GroupBy(e => e.Season))
        {
            _titles.UpsertEpisodes(id, new SeasonDetails(season.Key,
                [.. season.OrderBy(e => e.Number).Select(e => new EpisodeDetails(e.Season, e.Number, "Episode", 45, Today.AddDays(e.InDays)))]));
        }

        await AddFile(name, id, 1, 1);
        return id;
    }

    private async Task AddFile(string show, int id, int season, int number)
    {
        var path = $"{show}\\{show}.S{season:00}E{number:00}.mkv";
        _root.File(path, 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var file = new FileStore(_db).ByFolder(_folder.Id).Single(r => r.RelPath == path);
        Assert.True(new MatchStore(_db).SetMatch(file.Id, id, _titles.EpisodeIds(id, [(season, number)]), 1.0, "auto"));
    }

    private string[] Listed(Viewer? viewer = null, DateOnly? from = null) =>
        [.. _library.ForViewer(viewer ?? Viewer.Owner).Upcoming(from ?? Today, 20)
            .Select(u => $"{u.Show.Name} {u.EpisodeLabel} +{u.AirDate.DayNumber - Today.DayNumber}")];

    [Fact]
    public async Task EpisodesOfTheNextTwoWeeks_AreListed_SoonestFirst()
    {
        await Show("Later", On(2, 1, 14));
        await Show("Past it", On(2, 1, 15));
        await Show("Yesterday", On(2, 1, -1));
        await Show("Tomorrow", On(2, 5, 1));
        await Show("Zebra", On(3, 2, 0));
        await Show("Apple", On(1, 2, 0));

        Assert.Equal(["Apple S01E02 +0", "Zebra S03E02 +0", "Tomorrow S02E05 +1", "Later S02E01 +14"], Listed());
    }

    [Fact]
    public async Task AShow_IsListedOnce_WithItsNextEpisode()
    {
        await Show("Weekly", On(2, 3, 2), On(2, 4, 9));

        Assert.Equal(["Weekly S02E03 +2"], Listed());
        Assert.Equal(["Weekly S02E04 +9"], Listed(from: Today.AddDays(3)));
    }

    [Fact]
    public async Task EpisodesOfOneDay_ShareTheCard()
    {
        await Show("Binge", On(2, 1, 3), On(2, 2, 3), On(2, 3, 3), On(2, 4, 10));

        Assert.Equal(["Binge S02E01-E03 +3"], Listed());
    }

    [Fact]
    public async Task AnEpisodeWithAFile_IsPassedOver()
    {
        var early = await Show("Early", On(2, 1, 1), On(2, 2, 8));
        await AddFile("Early", early, 2, 1);

        Assert.Equal(["Early S02E02 +8"], Listed());
    }

    [Fact]
    public async Task Specials_AreLeftOut()
    {
        await Show("Special", On(0, 1, 1));

        Assert.Empty(Listed());
    }

    [Fact]
    public async Task HiddenShowsSeasonsAndEpisodes_AreLeftOut()
    {
        var show = await Show("Hidden show", On(2, 1, 1));
        var season = await Show("Hidden season", On(2, 1, 1), On(3, 1, 5));
        var episode = await Show("Hidden episode", On(2, 1, 1), On(2, 2, 8));
        _library.SetHidden(TargetKind.Title, show, true);
        _library.SetHidden(TargetKind.Season, LibraryIds.Season(season, 2), true);
        _library.SetHidden(TargetKind.Episode, _titles.EpisodeIds(episode, [(2, 1)]).Single(), true);

        Assert.Equal(["Hidden season S03E01 +5", "Hidden episode S02E02 +8"], Listed());
    }

    [Fact]
    public async Task AShowWithNoFile_IsLeftOut()
    {
        var id = _titles.Upsert(new TitleDetails(_tmdbId++, TitleKind.Show, "Saved", 2015, null, "About.", 8.0, "/p.jpg", 45, [1]));
        _titles.UpsertEpisodes(id, new SeasonDetails(1, [new EpisodeDetails(1, 1, "Episode", 45, Today)]));
        await Show("Kept", On(2, 1, 1));

        Assert.Equal(["Kept S02E01 +1"], Listed());
    }

    [Fact]
    public async Task AViewer_SeesOnlyTheShowsTheyCanReach()
    {
        await Show("Weekly", On(2, 3, 2));
        var accounts = new AccountStore(_db);

        Assert.Single(Listed(accounts.ViewerOf(accounts.Create("Sam", [_folder.Id]))));
        Assert.Empty(Listed(accounts.ViewerOf(accounts.Create("Anna", []))));
    }

    [Fact]
    public async Task TheLimit_KeepsTheSoonest()
    {
        await Show("Second", On(2, 1, 5));
        await Show("First", On(2, 1, 4));

        Assert.Equal("First", Assert.Single(_library.Upcoming(Today, 1)).Show.Name);
        Assert.Empty(_library.Upcoming(Today, 0));
    }
}
