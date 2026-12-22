using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

public sealed class WatchlistTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly TitleFacts Facts = new(["Drama"], [new PersonRef(1, "Ann")], [], "en", 100);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-watchlist-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly ProgressStore _progress;
    private readonly LocalLibrary _library;
    private readonly Watchlist _watchlist;
    private readonly List<string> _images = [];
    private int _changes;
    private SavedRemovalSettings _removal = new();

    public WatchlistTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _progress = new ProgressStore(_db, _clock);
        var store = new WatchlistStore(_db, _clock);
        var cache = new MetadataCache(_tmdb, new MetadataCacheStore(_db, _clock),
            (id, kind) => _titles.ByTmdb(id, kind) is not null, () => RatingSource.Tmdb, time: _clock);
        _library = new LocalLibrary(_db, cache, timeProvider: _clock);
        _library.Changed += () => _changes++;
        _watchlist = new Watchlist(store, cache, _library, (path, _) =>
        {
            _images.Add(path);
            return Task.CompletedTask;
        }, () => _removal);

        _tmdb.OnTitle(Movie(1)).OnTitle(Show(2))
            .OnSeason(2, new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 40, null)]));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static TitleDetails Movie(int id) =>
        new(id, TitleKind.Movie, "A Movie", 2020, null, "About", 7, "/m.jpg", 100, [], Ongoing: false, Facts: Facts);

    private static TitleDetails Show(int id) =>
        new(id, TitleKind.Show, "A Show", 2018, 2020, "About", 8, "/s.jpg", 40, [1], Ongoing: false, Facts: Facts);

    // Puts a one-file title in the library and returns the file's id.
    private int Download(TitleDetails details, string? name = null)
    {
        var titleId = _titles.Upsert(details);
        using var connection = _db.Open();
        connection.Execute("INSERT OR IGNORE INTO folders(path, added_at) VALUES ('X:\\Media', '2026-01-01')");
        var fileId = connection.ExecuteScalar<int>(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, parsed_json, status) " +
            "VALUES ((SELECT id FROM folders), @name, 1, 1, '2026-01-01', '{}', 'matched') RETURNING id",
            new { name = name ?? $"{details.TmdbId}.mkv" });
        connection.Execute("INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@fileId, @titleId, 1, 'auto')",
            new { fileId, titleId });
        return fileId;
    }

    [Fact]
    public async Task Add_ListsTheTitle_WithItsDetailsStoredForOffline()
    {
        await _watchlist.AddAsync(2, TitleKind.Show, Ct);
        _tmdb.Unavailable = UnavailableReason.Offline;
        _clock.Advance(TimeSpan.FromDays(30));

        var entry = Assert.Single(_watchlist.Entries());
        Assert.Equal(("A Show", (int?)null, Facts), (entry.Name, entry.LibraryTitleId, entry.Facts));
        Assert.NotNull(entry.TmdbRating);
        Assert.Equal(entry.Rating, entry.TmdbRating);
        Assert.Equal("About", _watchlist.Saved(2, TitleKind.Show)!.Overview);
        Assert.Equal("Pilot", Assert.Single(_watchlist.SavedSeason(2, 1)!.Episodes).Name);
        Assert.Equal(["/s.jpg"], _images);
        Assert.True(_changes > 0);
    }

    [Fact]
    public async Task Add_WhenTmdbCannotAnswer_SavesNothing()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => _watchlist.AddAsync(1, TitleKind.Movie, Ct));

        Assert.False(_watchlist.Contains(1, TitleKind.Movie));
        Assert.Empty(_watchlist.Entries());
    }

    [Fact]
    public async Task ByDefault_AWatchedTitle_Stays()
    {
        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        _progress.SetWatched(LibraryDatabase.OwnerId, Download(Movie(1)), true);

        Assert.NotNull(Assert.Single(_watchlist.Entries()).LibraryTitleId);
        Assert.True(_watchlist.Contains(1, TitleKind.Movie));
    }

    [Fact]
    public async Task WhenWatched_ADownloadedMovie_StaysMarked_UntilItIsWatched()
    {
        _removal = new() { Movies = SavedRemoval.Watched };
        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        var file = Download(Movie(1));
        _progress.Save(LibraryDatabase.OwnerId, file, 60, 6000);

        Assert.NotNull(Assert.Single(_watchlist.Entries()).LibraryTitleId);

        _progress.SetWatched(LibraryDatabase.OwnerId, file, true);

        Assert.Empty(_watchlist.Entries());
        Assert.False(_watchlist.Contains(1, TitleKind.Movie));
    }

    [Fact]
    public async Task WhenWatched_AShowLeaves_OnceEveryEpisodeOnDiskIsWatched()
    {
        _removal = new() { Shows = SavedRemoval.Watched };
        await _watchlist.AddAsync(2, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        var first = Download(Show(2), "s01e01.mkv");
        var second = Download(Show(2), "s01e02.mkv");

        _progress.SetWatched(LibraryDatabase.OwnerId, first, true);
        Assert.Single(_watchlist.Entries());

        _progress.SetWatched(LibraryDatabase.OwnerId, second, true);
        Assert.Empty(_watchlist.Entries());
    }

    [Fact]
    public async Task WhenStarted_AShowLeavesOnceStarted()
    {
        _removal = new() { Shows = SavedRemoval.Started };
        await _watchlist.AddAsync(2, TitleKind.Show, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        var file = Download(Show(2));
        Assert.Single(_watchlist.Entries());

        _progress.Save(LibraryDatabase.OwnerId, file, 60, 2400);

        Assert.Empty(_watchlist.Entries());
    }

    [Fact]
    public async Task WhenDownloaded_ATitleLeaves_AndALooserChoiceBringsItBack()
    {
        _removal = new() { Movies = SavedRemoval.Downloaded };
        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);
        await _watchlist.AddAsync(2, TitleKind.Show, Ct);
        Download(Movie(1));
        Download(Show(2));

        Assert.Equal(TitleKind.Show, Assert.Single(_watchlist.Entries()).Kind);

        _removal = new();

        Assert.Equal(2, _watchlist.Entries().Count);
    }

    [Fact]
    public async Task ATitleWatchedBeforeItWasSaved_Stays()
    {
        _removal = new() { Movies = SavedRemoval.Watched };
        var file = Download(Movie(1));
        _progress.SetWatched(LibraryDatabase.OwnerId, file, true);
        _clock.Advance(TimeSpan.FromDays(1));

        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);

        Assert.Single(_watchlist.Entries());
    }

    [Fact]
    public async Task SavingATitleThatLeft_CountsFromNow()
    {
        _removal = new() { Movies = SavedRemoval.Watched };
        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        _progress.SetWatched(LibraryDatabase.OwnerId, Download(Movie(1)), true);
        _clock.Advance(TimeSpan.FromDays(1));

        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);

        Assert.Single(_watchlist.Entries());
        Assert.True(_watchlist.Contains(1, TitleKind.Movie));
    }

    [Fact]
    public async Task Remove_TakesItOff()
    {
        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);

        _watchlist.Remove(1, TitleKind.Movie);

        Assert.Empty(_watchlist.Entries());
        Assert.Null(_watchlist.Saved(1, TitleKind.Movie));
    }

    [Fact]
    public async Task Restore_PutsItBackWithItsDateAndCollections_Offline()
    {
        await _watchlist.AddAsync(1, TitleKind.Movie, Ct);
        var before = Assert.Single(_watchlist.Entries());
        var (kept, deleted) = (_library.CreateCollection("Kept", []), _library.CreateCollection("Deleted", []));
        _library.AddSavedToCollection(kept, 1, TitleKind.Movie);
        _library.AddSavedToCollection(deleted, 1, TitleKind.Movie);

        var removed = _watchlist.Remove(1, TitleKind.Movie);
        Assert.Null(_watchlist.Remove(1, TitleKind.Movie));
        _library.DeleteCollection(deleted);
        _clock.Advance(TimeSpan.FromDays(1));
        _tmdb.Unavailable = UnavailableReason.Offline;
        _watchlist.Restore(removed!);

        Assert.Equal(before, Assert.Single(_watchlist.Entries()));
        Assert.Equal([kept], Ids("SELECT collection_id FROM collection_titles"));

        int[] Ids(string sql)
        {
            using var connection = _db.Open();
            return connection.Query<int>(sql).ToArray();
        }
    }

    [Fact]
    public async Task Search_OpensASavedTitleOffline()
    {
        await _watchlist.AddAsync(2, TitleKind.Show, Ct);
        var offline = new Connectivity(_ => Task.FromResult(false), _clock, new ActivityHub(_clock));
        offline.ReportOffline();
        var search = new SearchService(_library, _tmdb, offline, _titles, watchlist: _watchlist);

        Assert.Equal("A Show", (await search.GetOnlineDetailsAsync(2, TitleKind.Show, Ct)).Value!.Name);
        Assert.NotNull((await search.GetOnlineSeasonAsync(2, 1, Ct)).Value);
        Assert.Null((await search.GetOnlineDetailsAsync(1, TitleKind.Movie, Ct)).Value);
    }
}
