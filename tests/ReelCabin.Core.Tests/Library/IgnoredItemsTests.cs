using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>
/// Deleting and moving what the Folders page lists as ignored. Everything happens in folders made here, and the
/// Recycle Bin is a stand-in that takes what it is given into a folder of its own.
/// </summary>
public sealed class IgnoredItemsTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-ignored-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly FolderStore _folders;
    private readonly FileStore _files;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;
    private readonly List<string> _recycled = [];
    private RecycleResult _answer = RecycleResult.Recycled;

    public IgnoredItemsTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _folders = new FolderStore(_db, _clock);
        _files = new FileStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = _folders.Add(_lib.Root);
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), timeProvider: _clock)
        {
            SendToBin = path =>
            {
                _recycled.Add(path);
                if (_answer != RecycleResult.Recycled) return _answer;

                var bin = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
                if (Directory.Exists(path)) Directory.Move(path, Path.Combine(bin, Path.GetFileName(path)));
                else File.Move(path, Path.Combine(bin, Path.GetFileName(path)));
                return RecycleResult.Recycled;
            },
        };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task ScanAsync(LibraryFolder? folder = null)
    {
        folder ??= _folder;
        _library.RecordScan(folder.Id, await _scanner.ScanAsync(folder, Ct));
    }

    private void Text(string relPath, string text = "text")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_lib.PathOf(relPath))!);
        File.WriteAllText(_lib.PathOf(relPath), text);
    }

    private FolderRow Row(int? id = null) => _library.Folders().Single(f => f.Id == (id ?? _folder.Id));

    private string Outside(string name = "Elsewhere") => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

    private static string Problem(Action act) => Assert.Throws<DiskProblemException>(act).Message;

    /// <summary>A folder without video and a marked file, scanned.</summary>
    private async Task<(IgnoredEntry Game, IgnoredEntry Bonus)> Seed()
    {
        _lib.File("Heat (1995).mkv", 4096);
        _lib.File(@"Extras\bonus.mkv", 2048);
        Text(@"GTA IV\setup.exe", "12345");
        Text(@"GTA IV\data\one.dat", "123");
        await ScanAsync();
        var bonus = _files.ByFolder(_folder.Id).Single(f => f.RelPath == @"Extras\bonus.mkv");
        _library.SetAside([bonus.Id], other: false);
        return (new IgnoredEntry(_folder.Id, "GTA IV"), new IgnoredEntry(_folder.Id, bonus.RelPath, bonus.Id));
    }

    // ---- Delete ----

    [Fact]
    public async Task Delete_SendsTheFolderToTheBin_AndTakesItOffTheList()
    {
        var (game, _) = await Seed();

        var preview = _library.PreviewIgnored(game);
        Assert.Equal((2, 8L), (preview.FileCount, preview.Size));
        Assert.Equal(_lib.PathOf("GTA IV"), preview.Path);
        _library.DeleteIgnored(preview);

        Assert.Equal([_lib.PathOf("GTA IV")], _recycled);
        Assert.Empty(Row().IgnoredFolders); // at once, with no scan in between
        Assert.True(File.Exists(_lib.PathOf("Heat (1995).mkv")));
    }

    [Fact]
    public async Task Delete_AMarkedFile_ForgetsItsRow_AndLeavesWhatIsBesideIt()
    {
        var (_, bonus) = await Seed();

        _library.DeleteIgnored(_library.PreviewIgnored(bonus));

        Assert.Equal([_lib.PathOf(@"Extras\bonus.mkv")], _recycled);
        Assert.Empty(Row().NotMedia!);
        Assert.Null(_files.Get(bonus.FileId!.Value));
        Assert.True(Directory.Exists(_lib.PathOf("Extras")));
    }

    [Fact]
    public async Task Delete_ThatCannotGoToTheBin_LeavesEverything()
    {
        var (game, bonus) = await Seed();
        _answer = RecycleResult.Declined;

        Assert.Contains("can't go to the Recycle Bin", Problem(() => _library.DeleteIgnored(_library.PreviewIgnored(game))));
        Assert.Contains("can't go to the Recycle Bin", Problem(() => _library.DeleteIgnored(_library.PreviewIgnored(bonus))));
        _answer = new RecycleResult(RecycleOutcome.Failed, "Another program is using it.");
        Assert.Equal("Another program is using it.", Problem(() => _library.DeleteIgnored(_library.PreviewIgnored(game))));

        Assert.True(File.Exists(_lib.PathOf(@"GTA IV\setup.exe")));
        Assert.Equal(["GTA IV"], Row().IgnoredFolders);
        Assert.Single(Row().NotMedia!);
    }

    [Fact]
    public async Task Delete_OfSomethingThatChangedSinceTheQuestion_IsRefused()
    {
        var (game, _) = await Seed();
        var preview = _library.PreviewIgnored(game);
        Text(@"GTA IV\saves\new.sav");

        Assert.Contains("changed in the meantime", Problem(() => _library.DeleteIgnored(preview)));
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task AFolderThatGotAVideoSinceTheScan_IsLeftAlone()
    {
        var (game, _) = await Seed();
        _lib.File(@"GTA IV\trailer.mkv", 10);

        Assert.Contains("has a video in it now", Problem(() => _library.PreviewIgnored(game)));
        Assert.Contains("has a video in it now", Problem(() => _library.MoveIgnored(game, Outside())));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(@"..\Library")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData(@"C:\")]
    [InlineData(@"GTA IV\..\..")]
    public async Task APathThatIsNotBelowTheFolder_IsRefused(string relPath)
    {
        await Seed();
        // Even on the list, as a scan gone wrong would put it there.
        _library.RecordScan(_folder.Id, new ScanResult(0, 0, 0, 0, 0, [relPath], [], false, []));

        Assert.Contains("left alone", Problem(() => _library.PreviewIgnored(new IgnoredEntry(_folder.Id, relPath))));
        Assert.Contains("left alone", Problem(() => _library.MoveIgnored(new IgnoredEntry(_folder.Id, relPath), Outside())));
    }

    [Fact]
    public async Task SomethingThatIsNotIgnored_IsRefused()
    {
        var (_, bonus) = await Seed();
        var film = _files.ByFolder(_folder.Id).Single(f => f.RelPath == "Heat (1995).mkv");

        Assert.Contains("no longer on the ignored list", Problem(() => _library.PreviewIgnored(new IgnoredEntry(_folder.Id, film.RelPath, film.Id))));
        Assert.Contains("no longer on the ignored list", Problem(() => _library.PreviewIgnored(new IgnoredEntry(_folder.Id, "Extras"))));
        _library.AddBack([bonus.FileId!.Value]);
        Assert.Contains("no longer on the ignored list", Problem(() => _library.PreviewIgnored(bonus)));
    }

    [Fact]
    public async Task AnAddedFolder_OrOneThatHoldsIt_IsLeftAlone()
    {
        var (game, _) = await Seed();
        _folders.Add(_lib.PathOf(@"GTA IV\data"));

        Assert.Contains("contains a library folder", Problem(() => _library.PreviewIgnored(game)));
    }

    [Fact]
    public async Task ALink_IsNotFollowed()
    {
        await Seed();
        var target = Outside("Target");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "x");
        _lib.Junction("Linked", target);
        _library.RecordScan(_folder.Id, new ScanResult(0, 0, 0, 0, 0, ["Linked"], [], false, []));

        Assert.Contains("is a link", Problem(() => _library.PreviewIgnored(new IgnoredEntry(_folder.Id, "Linked"))));
        Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
    }

    // ---- Move ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_TakesTheWholeFolder_WithinADriveAndToAnother(bool sameDrive)
    {
        var (game, _) = await Seed();
        _library.SameDrive = (_, _) => sameDrive;
        Directory.CreateDirectory(_lib.PathOf(@"GTA IV\empty"));
        File.SetAttributes(_lib.PathOf(@"GTA IV\setup.exe"), FileAttributes.ReadOnly);
        var written = File.GetLastWriteTimeUtc(_lib.PathOf(@"GTA IV\data\one.dat"));
        var target = Outside();

        Assert.Null(_library.MoveIgnored(game, target));

        Assert.False(Directory.Exists(_lib.PathOf("GTA IV")));
        Assert.Equal("12345", File.ReadAllText(Path.Combine(target, "GTA IV", "setup.exe")));
        Assert.Equal(written, File.GetLastWriteTimeUtc(Path.Combine(target, "GTA IV", "data", "one.dat")));
        Assert.True(Directory.Exists(Path.Combine(target, "GTA IV", "empty")));
        Assert.Equal(["GTA IV"], Directory.EnumerateFileSystemEntries(target).Select(Path.GetFileName)); // no temporary copy left
        Assert.Empty(Row().IgnoredFolders);
        File.SetAttributes(Path.Combine(target, "GTA IV", "setup.exe"), FileAttributes.Normal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_NeverOverwrites(bool sameDrive)
    {
        var (game, bonus) = await Seed();
        _library.SameDrive = (_, _) => sameDrive;
        var target = Outside();
        Directory.CreateDirectory(Path.Combine(target, "GTA IV"));
        File.WriteAllText(Path.Combine(target, "bonus.mkv"), "mine");

        Assert.Equal("That folder already has a \"GTA IV\".", Problem(() => _library.MoveIgnored(game, target)));
        Assert.Equal("That folder already has a \"bonus.mkv\".", Problem(() => _library.MoveIgnored(bonus, target)));

        Assert.Equal("mine", File.ReadAllText(Path.Combine(target, "bonus.mkv")));
        Assert.True(File.Exists(_lib.PathOf(@"GTA IV\setup.exe")));
        Assert.True(File.Exists(_lib.PathOf(@"Extras\bonus.mkv")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_WithAFileInUse_SaysSo_AndChangesNothing(bool sameDrive)
    {
        var (_, bonus) = await Seed();
        _library.SameDrive = (_, _) => sameDrive;
        var target = Outside();

        using (new FileStream(_lib.PathOf(@"Extras\bonus.mkv"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains("another program is using it", Problem(() => _library.MoveIgnored(bonus, target)));

        Assert.True(File.Exists(_lib.PathOf(@"Extras\bonus.mkv")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        Assert.Single(Row().NotMedia!);
    }

    [Fact]
    public async Task Move_ToAPlaceThatMakesNoSense_IsRefused()
    {
        var (game, bonus) = await Seed();

        Assert.Contains("already in that folder", Problem(() => _library.MoveIgnored(game, _lib.Root)));
        Assert.Contains("already in that folder", Problem(() => _library.MoveIgnored(bonus, _lib.PathOf("Extras") + "\\")));
        Assert.Contains("into itself", Problem(() => _library.MoveIgnored(game, _lib.PathOf("GTA IV"))));
        Assert.Contains("into itself", Problem(() => _library.MoveIgnored(game, _lib.PathOf(@"gta iv\data"))));
        Assert.Contains("Can't find that folder", Problem(() => _library.MoveIgnored(game, Path.Combine(_dir, "nowhere"))));
    }

    [Fact]
    public async Task Move_AcrossDrives_LeavesAFolderWithLinksAlone()
    {
        var (game, _) = await Seed();
        _library.SameDrive = (_, _) => false;
        _lib.Junction(@"GTA IV\link", Outside("Target"));
        var target = Outside();

        Assert.Contains("links to other places", Problem(() => _library.MoveIgnored(game, target)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Fact]
    public async Task Move_OutOfTheLibrary_ForgetsTheFile_AndIntoAnotherLibraryFolder_KeepsItsRow()
    {
        var (_, bonus) = await Seed();
        var other = _folders.Add(Outside("Shows"));

        Assert.Equal(other.Id, _library.MoveIgnored(bonus, other.Path));
        Assert.NotNull(_files.Get(bonus.FileId!.Value));
        await ScanAsync(other);
        var row = _files.Get(bonus.FileId!.Value)!;
        Assert.Equal((other.Id, "bonus.mkv"), (row.FolderId, row.RelPath));
        Assert.Single(Row(other.Id).NotMedia!); // the mark moved with it

        Assert.Null(_library.MoveIgnored(new IgnoredEntry(other.Id, "bonus.mkv", bonus.FileId), Outside()));
        Assert.Null(_files.Get(bonus.FileId!.Value));
        Assert.Empty(Row(other.Id).NotMedia!);
    }

    [Fact]
    public void ADeleteForGood_IsCalledOffBeforeItStarts()
    {
        var toBin = new RecycleOnly.Sink();
        Assert.True(toBin.PreDeleteItem(RecycleOnly.Sink.ToRecycleBin | 0x2, 0) >= 0);
        Assert.False(toBin.Refused);

        var forGood = new RecycleOnly.Sink();
        Assert.True(forGood.PreDeleteItem(0x2, 0) < 0);
        Assert.True(forGood.Refused);
    }
}
