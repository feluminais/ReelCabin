using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Library;

/// <summary>Trailers and extras a scan sets aside: out of the library, on their title's page, and back when asked.</summary>
public sealed class ExtrasTests : IDisposable
{
    private const string Film = @"Heat (1995)\Heat (1995).mkv";
    private const string Trailer = @"Heat (1995)\Heat (1995)-trailer.mkv";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-extras-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _lib = new();
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly ActivityHub _hub;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;
    private int _made;

    public ExtrasTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _hub = new ActivityHub(_clock);
        _scanner = new LibraryScanner(_db, _hub, _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private async Task Scan(params string[] newFiles)
    {
        // Each its own size, so a scan doesn't take one for another that moved.
        foreach (var file in newFiles) _lib.File(file, 4096 + _made++);
        _library.RecordScan(_folder.Id, await _scanner.ScanAsync(_folder, TestContext.Current.CancellationToken));
    }

    private MediaFileRow Row(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath);

    private int Movie(string name, params string[] files)
    {
        var id = _titles.Upsert(new TitleDetails(name.Length + 100, TitleKind.Movie, name, 1995, null, "About.", 7.0, null, 100, []));
        foreach (var file in files) Assert.True(_matches.SetMatch(Row(file).Id, id, [], 1.0, "auto"));
        _library.NotifyChanged();
        return id;
    }

    private string[] ExtrasOf(int titleId) => [.. _library.Title(titleId)!.Extras!.Select(e => e.RelPath)];

    private IReadOnlyList<NotMediaFile> Ignored => _library.Folders().Single().NotMedia!;

    [Fact]
    public async Task AScan_SetsExtrasAside_AndTheTitleListsThem()
    {
        await Scan(Film, Trailer, @"Heat (1995)\Extras\Deleted Scenes.mkv", "Ronin (1998).mkv");
        var heat = Movie("Heat", Film);
        var ronin = Movie("Ronin!", "Ronin (1998).mkv");

        Assert.Equal(2, _library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true).Count);
        Assert.Equal([@"Heat (1995)\Extras\Deleted Scenes.mkv", Trailer], ExtrasOf(heat));
        Assert.Empty(ExtrasOf(ronin));
        Assert.Equal(["Deleted Scenes", "Heat (1995)-trailer"], _library.Title(heat)!.Extras!.Select(e => e.Name));
        Assert.Equal([true, true], Ignored.Select(f => f.IsExtra));
        Assert.Contains(_hub.Recent, e => e.Message == "2 extras found");
    }

    [Fact]
    public async Task AnotherScan_SaysNothingNew()
    {
        await Scan(Film, Trailer);
        await Scan();

        Assert.Single(_hub.Recent, e => e.Message == "1 extra found");
    }

    // A library from before this, where the trailer was a film of its own.
    [Fact]
    public async Task AnExtraThatWasAFilm_LeavesTheLibrary()
    {
        await Scan(Film, @"Heat (1995)\Diner.mkv");
        var heat = Movie("Heat", Film);
        var wrong = Movie("The Diner", @"Heat (1995)\Diner.mkv");
        var id = Row(@"Heat (1995)\Diner.mkv").Id;
        using (var connection = _db.Open())
            connection.Execute("UPDATE files SET rel_path = @rel WHERE id = @id", new { id, rel = Trailer });
        File.Move(_lib.PathOf(@"Heat (1995)\Diner.mkv"), _lib.PathOf(Trailer));

        await Scan();

        Assert.Equal((id, "not_media", true), (Row(Trailer).Id, Row(Trailer).Status, Row(Trailer).IsExtra));
        Assert.DoesNotContain(_library.Titles(TitleKind.Movie, TitleSort.Name, false), c => c.TitleId == wrong);
        Assert.Equal([Trailer], ExtrasOf(heat));
    }

    [Fact]
    public async Task ExtrasThatArriveFirst_WaitForTheFilm()
    {
        await Scan(Trailer);
        Assert.Equal("pending", Row(Trailer).Status);

        await Scan(Film);

        Assert.Equal("not_media", Row(Trailer).Status);

        // The film gone, its trailer is still no film.
        File.Delete(_lib.PathOf(Film));
        await Scan();
        Assert.Equal("not_media", Row(Trailer).Status);
    }

    [Fact]
    public async Task AddBack_IsKeptByLaterScans()
    {
        await Scan(Film, Trailer);

        _library.AddBack([Row(Trailer).Id]);
        await Scan();

        Assert.Equal("pending", Row(Trailer).Status);
        Assert.Empty(Ignored);

        // Marked by hand after that, it is a marked file and no extra.
        _library.SetAside([Row(Trailer).Id], other: false);
        Assert.False(Assert.Single(Ignored).IsExtra);
    }

    [Fact]
    public async Task AFileMatchedByHand_Stays()
    {
        await Scan(Trailer);
        var title = _titles.Upsert(new TitleDetails(7, TitleKind.Movie, "Heat trailer", 1995, null, "About.", 7.0, null, 2, []));
        Assert.True(_matches.SetMatch(Row(Trailer).Id, title, [], 1.0, "user"));

        await Scan(Film);

        Assert.Equal("matched", Row(Trailer).Status);
    }

    [Fact]
    public async Task AFileMarkedByHand_StaysOneThatWasMarked()
    {
        await Scan(Trailer);
        _library.SetAside([Row(Trailer).Id], other: false);

        await Scan(Film);

        Assert.False(Assert.Single(Ignored).IsExtra);
    }

    [Theory]
    [InlineData(@"Heat (1995)\Heat (1995) Directors Cut.mkv", "pending")]
    [InlineData(@"Heat (1995)\Trailers\Heat.mkv", "not_media")]
    public async Task AnExtraMovedOrRenamed_IsAnExtraWhileItsPathSaysSo(string to, string status)
    {
        await Scan(Film, Trailer);
        var id = Row(Trailer).Id;
        Directory.CreateDirectory(Path.GetDirectoryName(_lib.PathOf(to))!);
        File.Move(_lib.PathOf(Trailer), _lib.PathOf(to));

        await Scan();

        Assert.Equal((id, status), (Row(to).Id, Row(to).Status));
    }

    [Fact]
    public async Task AnExtraGoneFromTheDisk_IsListedNowhere()
    {
        await Scan(Film, Trailer);
        var heat = Movie("Heat", Film);
        File.Delete(_lib.PathOf(Trailer));

        await Scan();

        Assert.Empty(Ignored);
        Assert.Empty(ExtrasOf(heat));
    }

    [Fact]
    public async Task AmongLooseFilms_ATrailerGoesWithTheFilmItIsNamedAfter()
    {
        await Scan("Up.mkv", "Upgrade.mkv", "Upgrade-trailer.mkv", "Nothing-trailer.mkv", @"Films\Up.mkv", @"Films\Ronin.mkv", @"Films\Trailers\Ronin.mkv");
        var up = Movie("Up", "Up.mkv", @"Films\Up.mkv");
        var upgrade = Movie("Upgrade", "Upgrade.mkv");
        var ronin = Movie("Ronin", @"Films\Ronin.mkv");

        Assert.Empty(ExtrasOf(up));
        Assert.Equal(["Upgrade-trailer.mkv"], ExtrasOf(upgrade));
        Assert.Equal([@"Films\Trailers\Ronin.mkv"], ExtrasOf(ronin));
        Assert.Equal(3, Ignored.Count);
    }

    [Fact]
    public async Task AViewer_IsNotToldOfExtras()
    {
        await Scan(Film, Trailer);
        var heat = Movie("Heat", Film);
        var accounts = new AccountStore(_db, _clock);
        var sam = accounts.ViewerOf(accounts.Create("Sam", [_folder.Id]));

        Assert.Null(_library.ForViewer(sam).Title(heat)!.Extras);
    }
}
