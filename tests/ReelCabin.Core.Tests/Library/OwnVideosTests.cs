using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Library;

/// <summary>Whole folders and single files that are no movies or shows: kept out of the library, listed, and brought back.</summary>
public sealed class OwnVideosTests : IDisposable
{
    private const string Film = @"Films\Heat (1995)\Heat (1995).mkv";
    private const string Beach = @"Family\Portugal\Beach.mp4";
    private const string Tram = @"Family\Portugal\Tram 28.mp4";
    private const string Birthday = @"Family\Birthday.mp4";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-own-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _lib = new();
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly MatchStore _matches;
    private readonly ActivityHub _hub;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;
    private int _made;
    private int _told;

    public OwnVideosTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _matches = new MatchStore(_db);
        _hub = new ActivityHub(_clock);
        _scanner = new LibraryScanner(_db, _hub, _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);
        _library.Changed += () => _told++;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private async Task Scan(params string[] newFiles)
    {
        foreach (var file in newFiles) _lib.File(file, 4096 + _made++);
        _library.RecordScan(_folder.Id, await _scanner.ScanAsync(_folder, TestContext.Current.CancellationToken));
    }

    private MediaFileRow Row(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath);

    private string Status(string relPath) => Row(relPath).Status;

    private FolderRow Folder() => _library.Folders().Single();

    private string[] Others() => [.. _library.OtherVideos().Select(v => v.RelPath)];

    private AsideChange Mark(string folder, FolderContents contents) => _library.SetFolderContents(_folder.Id, folder, contents);

    // As identification or the person would.
    private void Match(string relPath, string name, int tmdbId, bool byHand = false)
    {
        var title = new TitleStore(_db, _clock).Upsert(new TitleDetails(tmdbId, TitleKind.Movie, name, 1995, null, "About.", 7.0, null, 100, []));
        if (byHand) _matches.SetUserMatch(Row(relPath).Id, title, [], null);
        else _matches.SetMatch(Row(relPath).Id, title, [], 1.0, "auto");
    }

    [Fact]
    public async Task AWholeFolder_LeavesAtOnce_AndSoDoWhatComesLater()
    {
        await Scan(Film, Beach, Tram, Birthday);

        var change = Mark("Family", FolderContents.Ignored);

        Assert.Equal(3, change.Count);
        Assert.Equal("pending", Status(Film));
        Assert.All(new[] { Beach, Tram, Birthday }, f => Assert.Equal("not_media", Status(f)));
        Assert.Equal([new MarkedFolder("Family", FolderContents.Ignored, 3)], Folder().Marked);
        Assert.Empty(Folder().NotMedia!); // one row for the folder, not one for each file
        Assert.Empty(Others());
        Assert.Equal(1, _told - 1); // the scan told once, the mark once

        await Scan(@"Family\Porto\Bridge.mp4", @"Family Films\Alien.mkv");

        Assert.Equal("not_media", Status(@"Family\Porto\Bridge.mp4"));
        Assert.Equal("pending", Status(@"Family Films\Alien.mkv"));
        Assert.Equal(4, Folder().Marked!.Single().FileCount);
    }

    [Fact]
    public async Task Undo_PutsEverythingBackAsItWas()
    {
        await Scan(Film, Beach, Tram, Birthday);
        _library.SetAside([Row(Birthday).Id], other: false);
        Mark(@"Family\Portugal", FolderContents.Other);

        var change = Mark("", FolderContents.Ignored);
        Assert.Equal(4, change.Count);
        Assert.Equal([""], Folder().Marked!.Select(m => m.RelPath));

        _library.Undo(change);

        Assert.Equal("pending", Status(Film));
        Assert.Equal([new MarkedFolder(@"Family\Portugal", FolderContents.Other, 2)], Folder().Marked);
        Assert.Equal([Beach, Tram], Others());
        Assert.Equal([new NotMediaFile(Row(Birthday).Id, Birthday)], Folder().NotMedia);
    }

    [Fact]
    public async Task TheLibraryFolderItself_CanHoldOtherMedia_WithAFolderOfFilmsInIt()
    {
        await Scan(Film, Beach, Birthday);

        Mark("", FolderContents.Other);
        Assert.Equal(FolderContents.Other, Folder().Contents);
        Assert.Equal([Birthday, Beach, Film], Others());

        var back = Mark("Films", FolderContents.Titles);
        Assert.Equal(1, back.Count);
        Assert.Equal("pending", Status(Film));

        await Scan(@"Films\Alien (1979)\Alien (1979).mkv", @"Clip.mp4");
        Assert.Equal("pending", Status(@"Films\Alien (1979)\Alien (1979).mkv"));
        Assert.Equal("not_media", Status("Clip.mp4"));

        Mark("", FolderContents.Titles);
        Assert.Empty(Folder().Marked!);
        Assert.All([Film, Beach, Birthday, "Clip.mp4"], (string f) => Assert.Equal("pending", Status(f)));
    }

    [Fact]
    public async Task AFilmMatchedByHand_StaysInTheLibrary()
    {
        await Scan(Film, Beach);
        Match(Film, "Heat", 949, byHand: true);

        Assert.Equal(1, Mark("", FolderContents.Ignored).Count);
        await Scan();

        Assert.Equal("matched", Status(Film));
        Assert.Equal("not_media", Status(Beach));
    }

    [Fact]
    public async Task Undo_GivesFilesTheirMatchesBack()
    {
        await Scan(Film, Beach);
        Match(Film, "Heat", 949, byHand: true);
        Match(Beach, "The Beach", 1907);
        var before = new[] { Film, Beach }.Select(f => _matches.MatchOf(Row(f).Id)).ToArray();

        var change = _library.SetAside([Row(Film).Id, Row(Beach).Id], other: false);
        Assert.All([Film, Beach], (string f) => Assert.Equal("not_media", Status(f)));

        _library.Undo(change);

        Assert.Equivalent(before, new[] { Film, Beach }.Select(f => _matches.MatchOf(Row(f).Id)).ToArray(), strict: true);
        Assert.Equal(["The Beach", "Heat"], _library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false).Select(m => m.Name));
    }

    [Fact]
    public async Task AFileAddedBack_StaysBack()
    {
        await Scan(Beach, Tram);
        Mark("Family", FolderContents.Other);

        _library.AddBack([Row(Beach).Id]);
        await Scan();

        Assert.Equal("pending", Status(Beach));
        Assert.Equal("not_media", Status(Tram));

        // Marking the folder again is a new wish, and it is about every file.
        Mark("Family", FolderContents.Ignored);
        Assert.Equal("not_media", Status(Beach));
    }

    [Fact]
    public async Task AFilmMovedOutOfAMarkedFolder_IsIdentified()
    {
        await Scan(Birthday, @"Family\Alien (1979).mkv");
        Mark("Family", FolderContents.Ignored);

        Directory.CreateDirectory(Path.Combine(_lib.Root, "Films"));
        File.Move(Path.Combine(_lib.Root, "Family", "Alien (1979).mkv"), Path.Combine(_lib.Root, "Films", "Alien (1979).mkv"));
        await Scan();

        Assert.Equal("pending", Status(@"Films\Alien (1979).mkv"));
        Assert.Equal("not_media", Status(Birthday));
    }

    [Fact]
    public async Task ATrailerInAFolderThatComesBack_IsATrailerAgain()
    {
        await Scan(Film, @"Films\Heat (1995)\Heat (1995)-trailer.mkv");
        var trailer = Row(@"Films\Heat (1995)\Heat (1995)-trailer.mkv").Id;
        Assert.True(_files.Get(trailer)!.IsExtra);

        Mark("Films", FolderContents.Other);
        Assert.Equal(2, Others().Length);

        Mark("Films", FolderContents.Titles);
        Assert.Equal("pending", Status(Film));
        Assert.True(_files.Get(trailer)!.IsExtra);
    }

    [Fact]
    public async Task TheFoldersAroundAFile_SayWhatWouldLeave()
    {
        await Scan(Film, @"Films\Heat copy.mkv", Beach, Tram, Birthday, @"Family\Portugal\Alien.mkv");
        Match(Film, "Heat", 949);
        Match(@"Films\Heat copy.mkv", "Heat", 949);
        Match(@"Family\Portugal\Alien.mkv", "Alien", 348);

        var around = _library.FoldersAround([Row(Beach).Id]);

        Assert.Equal([@"Family\Portugal", "Family", ""], around.Select(a => a.RelPath));
        Assert.Equal([3, 4, 6], around.Select(a => a.FileCount));
        Assert.Equal(["Alien", "Alien", "Alien,Heat"], around.Select(a => string.Join(',', a.Titles)));
        Assert.Equal(_lib.Root, around[^1].Path);

        // Heat has a copy outside this folder, so it would stay.
        Assert.Empty(_library.FoldersAround([Row(Film).Id])[0].Titles);

        // Of several files, only the folders that hold them all.
        Assert.Equal(["Family", ""], _library.FoldersAround([Row(Beach).Id, Row(Birthday).Id]).Select(a => a.RelPath));
        Assert.Empty(_library.FoldersAround([]));
    }

    [Fact]
    public async Task OtherVideos_AreMarkedWatchedTogether_AndKeepTheirLength()
    {
        await Scan(Beach, Tram, Birthday);
        Mark("Family", FolderContents.Other);
        int[] portugal = [Row(Beach).Id, Row(Tram).Id];

        _library.SetOthersWatched(portugal, watched: true);
        _library.SetLength(Row(Birthday).Id, 90.5);

        Assert.Equal([(Birthday, false, 90.5), (Beach, true, null), (Tram, true, null)],
            _library.OtherVideos().Select(v => (v.RelPath, v.Watched, v.LengthS)));

        _library.SetOthersWatched(portugal, watched: false);
        Assert.DoesNotContain(_library.OtherVideos(), v => v.Watched);
    }

    [Fact]
    public async Task ManyFiles_GoAndComeBackTogether()
    {
        var clips = Enumerable.Range(1, 1200).Select(i => $@"Downloads\Clip {i}.mp4").ToArray();
        await Scan([.. clips, Film]);
        var ids = _files.ByFolder(_folder.Id).Where(f => f.RelPath != Film).Select(f => f.Id).ToList();

        var change = _library.SetAside(ids, other: true);

        Assert.Equal(1200, change.Count);
        Assert.Equal(1200, Others().Length);
        Assert.Equal("pending", Status(Film));

        _library.Undo(change);
        Assert.Empty(Others());

        // Undone is not the same as added back: nothing stands against marking them again.
        Assert.Equal(1200, _library.SetAside(ids, other: false).Count);
        Assert.Equal(1200, _library.AddBack(ids).Count);
        Assert.Equal(0, _library.AddBack(ids).Count);
    }

    [Fact]
    public async Task ACameraVideo_IsListedApart_AndCanBeAddedBack()
    {
        await Scan(Film, @"Phone\IMG_4021.MOV", @"Phone\First steps.mov");

        Assert.Equal("not_media", Status(@"Phone\IMG_4021.MOV"));
        Assert.Equal("pending", Status(@"Phone\First steps.mov"));
        Assert.Equal([@"Phone\IMG_4021.MOV"], Others());
        var listed = Assert.Single(Folder().NotMedia!);
        Assert.True(listed is { IsFromCamera: true, IsOther: true });
        Assert.Contains(_hub.Recent, e => e.Message == "1 camera video kept out of Movies and Shows");

        _library.AddBack([listed.FileId]);
        await Scan();
        Assert.Equal("pending", Status(@"Phone\IMG_4021.MOV"));
    }

    [Fact]
    public async Task ACameraVideo_MatchedByHand_StaysInTheLibrary()
    {
        // From before camera names were known.
        await Scan(@"Phone\Recording.mov");
        Match(@"Phone\Recording.mov", "Heat", 949, byHand: true);
        File.Move(Path.Combine(_lib.Root, "Phone", "Recording.mov"), Path.Combine(_lib.Root, "Phone", "IMG_4021.mov"));

        await Scan();

        Assert.NotEqual("not_media", Status(@"Phone\IMG_4021.mov"));
    }

    [Fact]
    public async Task OtherVideos_StartInTheGroupOfTheirFolder()
    {
        await Scan(Birthday, Beach, @"Family\Portugal\Day 2\Cliff.mp4", @"Loose.mp4", @"Phone\IMG_4021.MOV");
        _library.SetAside([Row("Loose.mp4").Id], other: true);

        Mark("Family", FolderContents.Other);

        var groups = _library.OtherVideos().ToDictionary(v => v.RelPath, v => v.GroupFolder is { } g ? Path.GetRelativePath(_lib.Root, g) : null);
        Assert.Equal("Family", groups[Birthday]);
        Assert.Equal(@"Family\Portugal", groups[Beach]);
        Assert.Equal(@"Family\Portugal", groups[@"Family\Portugal\Day 2\Cliff.mp4"]);
        Assert.Null(groups["Loose.mp4"]);
        Assert.Equal("Phone", groups[@"Phone\IMG_4021.MOV"]);
    }

    [Fact]
    public async Task OtherVideos_KeepTheirProgress()
    {
        await Scan(Beach);
        Mark("Family", FolderContents.Other);
        var file = Row(Beach).Id;

        new ProgressStore(_db, _clock).Save(1, file, 30, 120);
        Assert.Equal((30, 120, false), _library.OtherVideos().Select(v => (v.PositionS, v.LengthS, v.Watched)).Single());

        _library.SetWatched(file, true);
        Assert.True(_library.OtherVideos().Single().Watched);
    }
}
