using System.Security.AccessControl;
using System.Security.Principal;
using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Scanning;

/// <summary>Files renamed, moved between library folders or sitting below a folder that can't be read.</summary>
public sealed class LibraryScannerMovedFilesTests : IDisposable
{
    private static readonly DateTime Stamp = new(2025, 5, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly TempLibrary _lib = new();
    private readonly TempLibrary _other = new();
    private readonly string _dbDir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero));
    private readonly LibraryDatabase _db;
    private readonly ActivityHub _hub;
    private readonly FolderStore _folders;
    private readonly FileStore _files;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LibraryFolder _second;

    public LibraryScannerMovedFilesTests()
    {
        Directory.CreateDirectory(_dbDir);
        _db = new LibraryDatabase(Path.Combine(_dbDir, "library.db"));
        _hub = new ActivityHub(_clock);
        _folders = new FolderStore(_db, _clock);
        _files = new FileStore(_db);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, _hub, _clock);
        _folder = _folders.Add(_lib.Root);
        _second = _folders.Add(_other.Root);
    }

    public void Dispose()
    {
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dbDir)) Directory.Delete(_dbDir, recursive: true);
        _lib.Dispose();
        _other.Dispose();
    }

    private Task<ScanResult> Scan() => _scanner.ScanAsync(_folder, CancellationToken.None);

    private Task<ScanResult> ScanSecond() => _scanner.ScanAsync(_second, CancellationToken.None);

    private MediaFileRow Row(LibraryFolder folder, string relPath) =>
        _files.ByFolder(folder.Id).Single(r => r.RelPath == relPath);

    /// <summary>A file with a set modified time, so two files only share one when the test says so.</summary>
    private static void Make(TempLibrary lib, string relPath, int minutes, long size = TempLibrary.DefaultSize) =>
        File.SetLastWriteTimeUtc(lib.File(relPath, size), Stamp.AddMinutes(minutes));

    private void AddProgress(int fileId, int userId = 1)
    {
        using var conn = _db.Open();
        conn.Execute(
            "INSERT INTO progress(user_id, file_id, position_s, duration_s, watched) VALUES (@userId, @fileId, 120, 600, 0)",
            new { userId, fileId });
    }

    private int ProgressRows(int fileId)
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @fileId", new { fileId });
    }

    private int AddShow(string name)
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<int>(
            "INSERT INTO titles(tmdb_id, kind, name) VALUES (@tmdb, 'show', @name) RETURNING id",
            new { tmdb = 4000 + name.Length, name });
    }

    // ---- Renamed in place ----

    [Fact]
    public async Task RenamedFile_KeepsItsRow_WhenSizeAndModifiedTimeAreUnique()
    {
        Make(_lib, @"Movies\heat.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\heat.mkv").Id;
        AddProgress(id);

        _lib.Move(@"Movies\heat.mkv", @"Movies\Heat (1995).mkv");
        var result = await Scan();

        Assert.Equal(1, result.Relinked);
        Assert.Equal(0, result.Added);
        Assert.Equal(0, result.MarkedMissing);
        var row = Assert.Single(_files.ByFolder(_folder.Id));
        Assert.Equal(id, row.Id);
        Assert.Equal(@"Movies\Heat (1995).mkv", row.RelPath);
        Assert.False(row.Missing);
        Assert.Equal(1, ProgressRows(id));
    }

    [Fact]
    public async Task RenamedFile_IsNotRelinked_WhenTwoVanishedRowsShareSizeAndTime()
    {
        Make(_lib, @"Movies\a.mkv", 1);
        Make(_lib, @"Movies\b.mkv", 1);
        await Scan();

        _lib.Delete(@"Movies\a.mkv");
        _lib.Move(@"Movies\b.mkv", @"Movies\c.mkv");
        var result = await Scan();

        Assert.Equal(0, result.Relinked);
        Assert.Equal(1, result.Added);
        Assert.Equal(2, result.MarkedMissing);
    }

    [Fact]
    public async Task RenamedFile_IsNotRelinked_WhenTwoNewFilesShareSizeAndTime()
    {
        Make(_lib, @"Movies\a.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\a.mkv").Id;

        _lib.Delete(@"Movies\a.mkv");
        Make(_lib, @"Movies\b.mkv", 1);
        Make(_lib, @"Movies\c.mkv", 1);
        var result = await Scan();

        Assert.Equal(0, result.Relinked);
        Assert.Equal(2, result.Added);
        Assert.True(_files.Get(id)!.Missing);
    }

    [Fact]
    public async Task RenamedFile_IsNotRelinked_WhenOnlyTheSizeAgrees()
    {
        Make(_lib, @"Movies\a.mkv", 1);
        await Scan();

        _lib.Delete(@"Movies\a.mkv");
        Make(_lib, @"Movies\b.mkv", 2);
        var result = await Scan();

        Assert.Equal(0, result.Relinked);
        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.MarkedMissing);
    }

    [Fact]
    public async Task CopiedFile_GetsItsOwnRow_WhileTheOriginalIsStillThere()
    {
        Make(_lib, @"Movies\a.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\a.mkv").Id;

        Make(_lib, @"Movies\a copy.mkv", 1);
        var result = await Scan();

        Assert.Equal(0, result.Relinked);
        Assert.Equal(1, result.Added);
        Assert.Equal(@"Movies\a.mkv", _files.Get(id)!.RelPath);
    }

    // ---- Moved to another library folder ----

    [Fact]
    public async Task FileMovedToAnotherLibraryFolder_KeepsItsRow()
    {
        Make(_lib, @"Movies\Heat.1995.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\Heat.1995.mkv").Id;
        AddProgress(id);
        _db.SetNotMedia(id);

        File.Move(_lib.PathOf(@"Movies\Heat.1995.mkv"), Path.Combine(_other.Folder("Films"), "Heat.mkv"));
        var result = await ScanSecond();

        Assert.Equal(1, result.Relinked);
        Assert.Equal(0, result.Added);
        var row = _files.Get(id)!;
        Assert.Equal(_second.Id, row.FolderId);
        Assert.Equal(@"Films\Heat.mkv", row.RelPath);
        Assert.False(row.Missing);
        Assert.Equal("not_media", row.Status);
        Assert.Equal(1, ProgressRows(id));

        // The folder it left has nothing to mark missing and nothing new.
        var first = await Scan();
        Assert.Equal(0, first.MarkedMissing);
        Assert.Empty(_files.ByFolder(_folder.Id));
    }

    [Fact]
    public async Task FileMovedToAnotherLibraryFolder_IsRelinked_AfterItsOldFolderMarkedItMissing()
    {
        Make(_lib, @"Movies\Heat.1995.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\Heat.1995.mkv").Id;

        File.Move(_lib.PathOf(@"Movies\Heat.1995.mkv"), Path.Combine(_other.Folder("Films"), "Heat.mkv"));
        Assert.Equal(1, (await Scan()).MarkedMissing);
        var result = await ScanSecond();

        Assert.Equal(1, result.Relinked);
        Assert.Equal(_second.Id, _files.Get(id)!.FolderId);
        Assert.False(_files.Get(id)!.Missing);
    }

    [Fact]
    public async Task FileCopiedToAnotherLibraryFolder_GetsItsOwnRow()
    {
        Make(_lib, @"Movies\Heat.1995.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\Heat.1995.mkv").Id;

        Make(_other, @"Films\Heat.mkv", 1);
        var result = await ScanSecond();

        Assert.Equal(0, result.Relinked);
        Assert.Equal(1, result.Added);
        Assert.Equal(_folder.Id, _files.Get(id)!.FolderId);
    }

    [Fact]
    public async Task FileOfAnUnavailableFolder_IsNeverRelinkedElsewhere()
    {
        Make(_lib, @"Movies\Heat.1995.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\Heat.1995.mkv").Id;
        AddProgress(id);

        // The drive is unplugged: its rows are missing, and a file like one of them turns up in another folder.
        var unplugged = _lib.Root + "-unplugged";
        Directory.Move(_lib.Root, unplugged);
        try
        {
            Assert.True((await Scan()).FolderUnavailable);
            Make(_other, @"Films\Heat.mkv", 1);
            var result = await ScanSecond();

            Assert.Equal(0, result.Relinked);
            Assert.Equal(1, result.Added);
            var row = _files.Get(id)!;
            Assert.Equal(_folder.Id, row.FolderId);
            Assert.True(row.Missing);
            Assert.Equal(1, ProgressRows(id));
        }
        finally
        {
            Directory.Move(unplugged, _lib.Root);
        }
    }

    [Fact]
    public async Task FileMovedToAnotherLibraryFolder_IsNotRelinked_WhenTwoFoldersLostOneLikeIt()
    {
        using var third = new TempLibrary();
        var thirdFolder = _folders.Add(third.Root);
        Make(_lib, @"Movies\a.mkv", 1);
        Make(third, @"Movies\b.mkv", 1);
        await Scan();
        await _scanner.ScanAsync(thirdFolder, CancellationToken.None);

        _lib.Delete(@"Movies\a.mkv");
        third.Delete(@"Movies\b.mkv");
        Make(_other, @"Films\c.mkv", 1);
        var result = await ScanSecond();

        Assert.Equal(0, result.Relinked);
        Assert.Equal(1, result.Added);
    }

    [Fact]
    public async Task FileMovedBetweenFolders_FollowsTheGrantsOfItsNewFolder_AndProgressStaysPerViewer()
    {
        int anna, ben;
        using (var conn = _db.Open())
        {
            anna = conn.ExecuteScalar<int>(
                "INSERT INTO users(name, role, all_folders, created_at) VALUES ('Anna', 'viewer', 0, '2026-01-01T00:00:00Z') RETURNING id");
            ben = conn.ExecuteScalar<int>(
                "INSERT INTO users(name, role, all_folders, created_at) VALUES ('Ben', 'viewer', 0, '2026-01-01T00:00:00Z') RETURNING id");
            conn.Execute("INSERT INTO user_folders(user_id, folder_id) VALUES (@anna, @first), (@ben, @second)",
                new { anna, ben, first = _folder.Id, second = _second.Id });
        }

        Make(_lib, @"Movies\Heat.1995.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Movies\Heat.1995.mkv").Id;
        AddProgress(id, anna);

        File.Move(_lib.PathOf(@"Movies\Heat.1995.mkv"), Path.Combine(_other.Folder("Films"), "Heat.mkv"));
        Assert.Equal(1, (await ScanSecond()).Relinked);

        var forAnna = LibrarySnapshot.Load(_db, new Viewer(anna, new HashSet<int> { _folder.Id }));
        var forBen = LibrarySnapshot.Load(_db, new Viewer(ben, new HashSet<int> { _second.Id }));
        Assert.DoesNotContain(forAnna.Files, f => f.Id == id);
        var seen = Assert.Single(forBen.Files, f => f.Id == id);
        Assert.Null(seen.Progress);
        using var check = _db.Open();
        Assert.Equal(2, check.ExecuteScalar<int>("SELECT COUNT(*) FROM user_folders"));
    }

    // ---- One line in the activity log ----

    [Fact]
    public async Task MovedFiles_AreLoggedOncePerScan()
    {
        Make(_lib, @"Inbox\a.mkv", 1);
        Make(_lib, @"Inbox\b.mkv", 2);
        Make(_lib, @"Inbox\c.mkv", 3);
        await Scan();

        _lib.Move(@"Inbox\a.mkv", @"Movies\a.mkv");
        _lib.Move(@"Inbox\b.mkv", @"Movies\b.mkv");
        _lib.Move(@"Inbox\c.mkv", @"Movies\c renamed.mkv");
        var result = await Scan();

        Assert.Equal(3, result.Relinked);
        var entry = Assert.Single(_hub.Recent, e => e.Level == ActivityLevel.Info);
        Assert.Equal("3 files moved or renamed", entry.Message);
    }

    // ---- The remembered pick follows its show folder ----

    [Fact]
    public async Task RenamedShowFolder_TakesItsRuleAlong()
    {
        Make(_lib, @"Lost\Season 1\Lost.S01E01.mkv", 1);
        Make(_lib, @"Lost\Season 1\Lost.S01E02.mkv", 2);
        await Scan();
        var show = AddShow("Lost");
        _matches.AddRule(_folder.Id, "Lost", "Lost", show);

        Directory.Move(_lib.PathOf("Lost"), _lib.PathOf("Lost (2004)"));
        var result = await Scan();

        Assert.Equal(2, result.Relinked);
        Assert.Equal(show, _matches.FindRule(_folder.Id, "Lost (2004)", "Lost"));
        Assert.Null(_matches.FindRule(_folder.Id, "Lost", "Lost"));
    }

    [Fact]
    public async Task ShowFolderMovedToAnotherLibraryFolder_TakesItsRuleAlong()
    {
        Make(_lib, @"Lost\Lost.S01E01.mkv", 1);
        await Scan();
        var show = AddShow("Lost");
        _matches.AddRule(_folder.Id, "Lost", "Lost", show);

        Directory.CreateDirectory(_other.PathOf("TV"));
        File.Move(_lib.PathOf(@"Lost\Lost.S01E01.mkv"), _other.PathOf(@"TV\Lost.S01E01.mkv"));
        await ScanSecond();

        Assert.Equal(show, _matches.FindRule(_second.Id, "TV", "Lost"));
        Assert.Null(_matches.FindRule(_folder.Id, "Lost", "Lost"));
    }

    [Fact]
    public async Task PartlyMovedShow_KeepsTheRuleForTheFilesLeftBehind()
    {
        Make(_lib, @"Lost\Lost.S01E01.mkv", 1);
        Make(_lib, @"Lost\Lost.S01E02.mkv", 2);
        await Scan();
        var show = AddShow("Lost");
        _matches.AddRule(_folder.Id, "Lost", "Lost", show);

        _lib.Move(@"Lost\Lost.S01E02.mkv", @"Lost again\Lost.S01E02.mkv");
        await Scan();

        Assert.Equal(show, _matches.FindRule(_folder.Id, "Lost", "Lost"));
        Assert.Equal(show, _matches.FindRule(_folder.Id, "Lost again", "Lost"));
    }

    [Fact]
    public async Task RenamedShowFolder_LeavesARuleOfTheNewFolderAlone()
    {
        Make(_lib, @"Lost\Lost.S01E01.mkv", 1);
        await Scan();
        var show = AddShow("Lost");
        var other = AddShow("Lost in Space");
        _matches.AddRule(_folder.Id, "Lost", "Lost", show);
        _matches.AddRule(_folder.Id, "Lost (2004)", "Lost", other);

        Directory.Move(_lib.PathOf("Lost"), _lib.PathOf("Lost (2004)"));
        await Scan();

        Assert.Equal(other, _matches.FindRule(_folder.Id, "Lost (2004)", "Lost"));
    }

    // ---- Folders that can't be read ----

    [Fact]
    public async Task UnreadableSubfolder_KeepsItsRows_AndIsNamedInOneWarning()
    {
        Make(_lib, @"Shows\Lost\Lost.S01E01.mkv", 1);
        Make(_lib, @"Movies\Heat.1995.mkv", 2);
        await Scan();
        var id = Row(_folder, @"Shows\Lost\Lost.S01E01.mkv").Id;

        using (Deny(_lib.PathOf(@"Shows\Lost")))
        {
            var result = await Scan();

            Assert.Equal(0, result.MarkedMissing);
            Assert.False(result.FolderUnavailable);
            Assert.Equal([@"Shows\Lost"], result.UnreadableFolders);
            Assert.False(_files.Get(id)!.Missing);
            Assert.DoesNotContain("Shows", result.IgnoredFolders);
            var warning = Assert.Single(_hub.Recent, e => e.Level == ActivityLevel.Warning);
            Assert.Equal("Couldn't read 1 folder in Library", warning.Message);
            Assert.Contains(@"Shows\Lost", warning.Hint);

            // The same folders again say nothing new.
            await Scan();
            Assert.Single(_hub.Recent, e => e.Level == ActivityLevel.Warning);
        }

        await Scan();
        Assert.DoesNotContain(_hub.Recent, e => e.Level == ActivityLevel.Warning);
    }

    [Fact]
    public async Task FileBelowAnUnreadableSubfolder_IsNotRelinkedToALookalike()
    {
        Make(_lib, @"Shows\Lost\Lost.S01E01.mkv", 1);
        await Scan();
        var id = Row(_folder, @"Shows\Lost\Lost.S01E01.mkv").Id;

        using (Deny(_lib.PathOf(@"Shows\Lost")))
        {
            Make(_lib, @"Other\Lost.S01E01.mkv", 1);
            var result = await Scan();

            Assert.Equal(0, result.Relinked);
            Assert.Equal(1, result.Added);
            Assert.Equal(@"Shows\Lost\Lost.S01E01.mkv", _files.Get(id)!.RelPath);
        }
    }

    /// <summary>Takes away this account's right to list the folder until disposed.</summary>
    private static Denied Deny(string path) => new(path);

    private sealed class Denied : IDisposable
    {
        private readonly DirectoryInfo _directory;
        private readonly FileSystemAccessRule _rule;

        public Denied(string path)
        {
            _directory = new DirectoryInfo(path);
            _rule = new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = _directory.GetAccessControl();
            security.AddAccessRule(_rule);
            _directory.SetAccessControl(security);
        }

        public void Dispose()
        {
            var security = _directory.GetAccessControl();
            security.RemoveAccessRule(_rule);
            _directory.SetAccessControl(security);
        }
    }
}
