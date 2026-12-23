using ReelCabin.Core.Activity;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Scanning;

/// <summary>
/// Real files and Windows' own change notifications, with the watcher's waits on a clock only the test moves. A test
/// waits until the watcher has armed a timer, which shows that it heard of a change, then moves the clock.
/// </summary>
public sealed class LibraryWatcherTests : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Never = TimeSpan.FromHours(1); // an interval no test outlives
    private static readonly TimeSpan HeldCheck = TimeSpan.FromMilliseconds(100);

    // Nothing shows that the watcher ignored a change or never heard of it, so this long is left for Windows to
    // deliver the notification before a test asserts that nothing was planned.
    private static readonly TimeSpan Unheard = TimeSpan.FromMilliseconds(300);

    private readonly SteppedClock _clock = new();
    private readonly TempLibrary _lib = new();
    private readonly string _dbDir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly ActivityHub _hub = new();
    private readonly FolderStore _folders;
    private readonly FileStore _files;
    private LibraryWatcher _watcher;
    private readonly List<int> _rescans = [];
    private TaskCompletionSource<int> _next = NewSignal();
    private int _throwOnce;

    public LibraryWatcherTests()
    {
        Directory.CreateDirectory(_dbDir);
        _db = new LibraryDatabase(Path.Combine(_dbDir, "library.db"));
        _folders = new FolderStore(_db);
        _files = new FileStore(_db);
        _watcher = NewWatcher(Interval);
    }

    private LibraryWatcher NewWatcher(TimeSpan interval)
    {
        var watcher = new LibraryWatcher(
            new LibraryScanner(_db, _hub), _folders, _hub, Debounce, interval, HeldCheck, _clock);
        watcher.Rescanned += OnRescanned;
        return watcher;
    }

    private void UseInterval(TimeSpan interval)
    {
        _watcher.Dispose();
        _watcher = NewWatcher(interval);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dbDir)) Directory.Delete(_dbDir, recursive: true);
        _lib.Dispose();
    }

    private static TaskCompletionSource<int> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void OnRescanned(int folderId)
    {
        TaskCompletionSource<int> signal;
        lock (_rescans)
        {
            _rescans.Add(folderId);
            signal = _next;
            _next = NewSignal();
        }

        signal.TrySetResult(folderId);
        if (Interlocked.Exchange(ref _throwOnce, 0) == 1) throw new InvalidOperationException("subscriber failed");
    }

    private Task<int> NextRescan()
    {
        lock (_rescans) return _next.Task;
    }

    private int RescanCount()
    {
        lock (_rescans) return _rescans.Count;
    }

    // What the watcher had planned when a wait ran out, which tells a stranded clock from a scan that never ended.
    private string Seen() => $"Armed: [{string.Join(", ", _clock.Armed)}], rescans: {RescanCount()}.";

    private static async Task<T> Within<T>(Task<T> task, TimeSpan limit, Func<string>? state = null)
    {
        var finished = await Task.WhenAny(task, Task.Delay(limit, TestContext.Current.CancellationToken));
        Assert.True(finished == task, $"Timed out after {limit.TotalSeconds:0.#} s. {state?.Invoke()}".TrimEnd());
        return await task;
    }

    /// <summary>
    /// Waits until the watcher has a timer armed, for a change it heard of or for the end of its interval, moves the
    /// clock by exactly the soonest wait, and returns what <paramref name="awaited"/> gives. Windows can deliver a
    /// file's last notification after the wait was read and before the clock moved, which restarts the quiet period
    /// and leaves a timer the move fell short of. The clock then moves on by what is armed, as real time would.
    /// </summary>
    private async Task<T> WaitsOutAsync<T>(Task<T> awaited, string because = "the watcher heard of the change")
    {
        await Wait.UntilAsync(() => _clock.Armed.Count > 0 || awaited.IsCompleted, Deadline, because);
        while (!awaited.IsCompleted && _clock.Armed is [var soonest, ..])
        {
            _clock.Advance(soonest);
            await Wait.UntilAsync(
                () => awaited.IsCompleted || _clock.Armed.Count > 0, Deadline, "the rescan, or a restarted wait");
        }

        return await Within(awaited, Deadline, Seen);
    }

    /// <summary>
    /// Waits until the last rescan has armed its check of the files it had to skip, then runs two checks: the first
    /// sees a freed file, the second sees it unchanged and rescans for it.
    /// </summary>
    private async Task ChecksHeldFilesTwiceAsync()
    {
        await Wait.UntilAsync(() => _clock.Armed.Contains(HeldCheck), Deadline, "the watcher checks the held files");
        _clock.Advance(HeldCheck);
        _clock.Advance(HeldCheck);
    }

    [Fact]
    public async Task PartialDownloadsHiddenAndNonVideoFiles_DoNotTriggerRescans_WhenCreatedChangedOrDeleted()
    {
        _folders.Add(_lib.Root);
        _lib.File(@"Movies\Heat.1995.mkv.!qB", 4096);
        _lib.File(@"Movies\Alien.1979.mkv.parts", 4096);
        _lib.File(@".sync\Heat.1995.mkv", 4096);
        _lib.File(@"Movies\readme.txt", 10);
        _watcher.Start();

        // Deleted.
        _lib.Delete(@"Movies\Heat.1995.mkv.!qB");
        _lib.Delete(@"Movies\Alien.1979.mkv.parts");
        _lib.Delete(@".sync\Heat.1995.mkv");
        _lib.Delete(@"Movies\readme.txt");

        // Created, then changed.
        _lib.File(@"Movies\Dune.2021.mkv.!qB", 4096);
        _lib.File(@"Movies\Alien.1979.mkv.part", 4096);
        _lib.File(@".sync\Dune.2021.mkv", 4096);
        _lib.File(@"Movies\notes.txt", 10);
        _lib.Resize(@"Movies\Dune.2021.mkv.!qB", 8192);
        await Task.Delay(Unheard, TestContext.Current.CancellationToken);

        Assert.Empty(_clock.Armed); // no rescan is planned
        Assert.Equal(0, RescanCount());
    }

    [Fact]
    public async Task DottedFolderMovedOutOfTheLibrary_TriggersRescan_AndItsRowsGoMissing()
    {
        const string name = "Heat.1995.1080p.BluRay.x264-GRP";
        var folder = _folders.Add(_lib.Root);
        _lib.File($@"{name}\Heat.1995.1080p.mkv");
        await new LibraryScanner(_db, _hub).ScanAsync(folder, TestContext.Current.CancellationToken);
        _watcher.Start();
        var rescan = NextRescan();

        // One Deleted event for the folder itself, named like a file with a ".x264-GRP" extension.
        var elsewhere = Path.Combine(Path.GetDirectoryName(_lib.Root)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.Move(_lib.PathOf(name), Path.Combine(elsewhere, name));
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
        Assert.True(_files.ByFolder(folder.Id).Single().Missing);
    }

    [Fact]
    public async Task DottedFolderRenamedToAHiddenOne_TriggersRescan_AndItsRowsGoMissing()
    {
        const string name = "Mr. Robot";
        var folder = _folders.Add(_lib.Root);
        _lib.File($@"{name}\Mr.Robot.S01E01.mkv");
        await new LibraryScanner(_db, _hub).ScanAsync(folder, TestContext.Current.CancellationToken);
        _watcher.Start();
        var rescan = NextRescan();

        // The new path is hidden, so only the old one can tell the watcher something changed.
        Directory.Move(_lib.PathOf(name), _lib.PathOf(".old"));
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
        Assert.True(_files.ByFolder(folder.Id).Single().Missing);
    }

    [Fact]
    public async Task FinishedDownload_TriggersRescan_WhenRenamedToItsVideoName()
    {
        var folder = _folders.Add(_lib.Root);
        _lib.Folder("Movies");
        _lib.File(@"Movies\Heat.1995.mkv.!qB", 4096);
        _watcher.Start();
        var rescan = NextRescan();

        File.Move(_lib.PathOf(@"Movies\Heat.1995.mkv.!qB"), _lib.PathOf(@"Movies\Heat.1995.mkv"));
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
    }

    [Fact]
    public async Task NewFolder_TriggersRescan()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        var rescan = NextRescan();

        _lib.Folder("Shows");
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
    }

    [Fact]
    public async Task BurstOfChanges_TriggersOneRescan()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        var rescan = NextRescan();

        // Each change starts the quiet period over, and the pause after it is shorter than that. A rescan started
        // in the middle would stop the timer from being armed again, and this wait would time out.
        for (var i = 0; i < 20; i++)
        {
            _lib.File($@"Movies\Film.{i:00}.2000.mkv");
            await Wait.UntilAsync(
                () => _clock.Armed is [var left] && left == Debounce, Deadline, $"the watcher heard of file {i}");
            _clock.Advance(Debounce / 6);
        }

        await WaitsOutAsync(rescan);

        Assert.Equal(1, RescanCount());
        Assert.Equal(20, _files.ByFolder(folder.Id).Count);
    }

    [Fact]
    public async Task ChangeAfterRescan_TriggersAnotherRescan()
    {
        _folders.Add(_lib.Root);
        _watcher.Start();
        var first = NextRescan();
        _lib.File(@"Movies\Heat.1995.mkv");
        await WaitsOutAsync(first);

        var second = NextRescan();
        _lib.File(@"Movies\Alien.1979.mkv");
        await WaitsOutAsync(second);
        Assert.Equal(2, RescanCount());
    }

    [Fact]
    public async Task FileStillBeingUploaded_DoesNotRescanTheFolderAtEveryPause()
    {
        _folders.Add(_lib.Root);
        UseInterval(Never);
        _watcher.Start();
        var first = NextRescan();
        _lib.File(@"Movies\Heat.1995.mkv", 1024);
        await WaitsOutAsync(first);

        // An upload writes, pauses for longer than the debounce, and writes again.
        for (var i = 2; i <= 4; i++)
        {
            _lib.Resize(@"Movies\Heat.1995.mkv", 1024 * i);
            await Wait.UntilAsync(() => _clock.Armed.Count > 0, Deadline, "the watcher heard of the write");
            Assert.All(_clock.Armed, left => Assert.True(left > Debounce * 2, $"A rescan is due in {left}."));
            _clock.Advance(Debounce * 2);
        }

        Assert.Equal(1, RescanCount());
    }

    [Fact]
    public async Task ChangeSoonAfterARescan_WaitsForTheInterval_ThenIsPickedUp()
    {
        var folder = _folders.Add(_lib.Root);
        UseInterval(Debounce * 6);
        _watcher.Start();
        var first = NextRescan();
        _lib.File(@"Movies\Heat.1995.mkv");
        await WaitsOutAsync(first);
        var since = _clock.GetTimestamp();

        var second = NextRescan();
        _lib.File(@"Movies\Alien.1979.mkv");
        await WaitsOutAsync(second);

        var waited = _clock.GetElapsedTime(since);
        Assert.True(waited > Debounce * 4, $"Rescanned again after {waited.TotalSeconds:0.0} s.");
        Assert.Equal(2, _files.ByFolder(folder.Id).Count);
    }

    [Fact]
    public async Task FileHeldByAnotherProgram_IsPickedUpAsSoonAsItIsFree()
    {
        var folder = _folders.Add(_lib.Root);
        UseInterval(Never);
        _watcher.Start();
        var first = NextRescan();
        var copying = Hold(@"Movies\Heat.1995.mkv");
        await WaitsOutAsync(first);
        await Wait.UntilAsync(() => _clock.Armed.Contains(HeldCheck), Deadline, "the watcher checks the held file");
        _clock.Advance(HeldCheck * 5); // five checks, each on this thread
        Assert.Equal(1, RescanCount()); // nothing happens while it is held
        Assert.Empty(_files.ByFolder(folder.Id));

        var second = NextRescan();
        copying.Dispose();
        await ChecksHeldFilesTwiceAsync();

        await Within(second, Deadline, Seen);
        Assert.Single(_files.ByFolder(folder.Id));
    }

    [Fact]
    public async Task FilesHeldTogether_AreEachPickedUpAsTheyAreFreed()
    {
        var folder = _folders.Add(_lib.Root);
        UseInterval(Never);
        _watcher.Start();
        var first = NextRescan();
        var heat = Hold(@"Movies\Heat.1995.mkv");
        var alien = Hold(@"Movies\Alien.1979.mkv");
        await WaitsOutAsync(first);

        var second = NextRescan();
        heat.Dispose();
        await ChecksHeldFilesTwiceAsync();
        await Within(second, Deadline, Seen);
        var third = NextRescan();
        alien.Dispose();
        await ChecksHeldFilesTwiceAsync();

        await Within(third, Deadline, Seen);
        Assert.Equal(2, _files.ByFolder(folder.Id).Count);
    }

    // One file after another, as a copy of a whole season makes them: only the first is chased.
    [Fact]
    public async Task FileHeldSinceTheLastIntervalRescan_WaitsForTheNextOne()
    {
        _folders.Add(_lib.Root);
        UseInterval(Never);
        _watcher.Start();
        var first = NextRescan();
        var heat = Hold(@"Movies\Heat.1995.mkv");
        await WaitsOutAsync(first);
        var alien = Hold(@"Movies\Alien.1979.mkv");
        var second = NextRescan();
        heat.Dispose();
        await ChecksHeldFilesTwiceAsync();
        await Within(second, Deadline, Seen);
        await Wait.UntilAsync(() => _clock.Armed.Count > 0, Deadline, "the watcher planned its next rescan");
        Assert.Equal([Never], _clock.Armed); // the interval, and no check for the held file

        alien.Dispose();
        _clock.Advance(HeldCheck * 10);

        Assert.Equal(2, RescanCount());
    }

    [Fact]
    public async Task FileNotChasedByARescan_IsLookedAtAgainAfterTheInterval()
    {
        _folders.Add(_lib.Root);
        UseInterval(Debounce * 8);
        _watcher.Start();
        var first = NextRescan();
        var heat = Hold(@"Movies\Heat.1995.mkv");
        await WaitsOutAsync(first);
        using var alien = Hold(@"Movies\Alien.1979.mkv"); // stays held, and nothing writes to it again
        var second = NextRescan();
        heat.Dispose();
        await ChecksHeldFilesTwiceAsync();
        await Within(second, Deadline, Seen);

        var third = NextRescan();
        await WaitsOutAsync(third, "the watcher waits out the interval");
    }

    /// <summary>A new file held open without sharing, as a copy in progress holds it.</summary>
    private FileStream Hold(string relativePath)
    {
        _lib.Folder(Path.GetDirectoryName(relativePath)!);
        var stream = new FileStream(_lib.PathOf(relativePath), FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(new byte[4096]);
        stream.Flush();
        return stream;
    }

    [Fact]
    public async Task FolderAddedLater_IsWatchedAfterRefresh()
    {
        _watcher.Start();
        var folder = _folders.Add(_lib.Root);
        _watcher.Refresh();
        var rescan = NextRescan();

        _lib.File(@"Movies\Heat.1995.mkv");
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
    }

    [Fact]
    public async Task DisabledFolder_IsNotWatched_UntilEnabledAndRefreshed()
    {
        var folder = _folders.Add(_lib.Root);
        _folders.SetEnabled(folder.Id, false);
        _watcher.Start();

        _lib.File(@"Movies\Heat.1995.mkv");
        await Task.Delay(Unheard, TestContext.Current.CancellationToken);
        Assert.Empty(_clock.Armed);
        Assert.Equal(0, RescanCount());

        _folders.SetEnabled(folder.Id, true);
        _watcher.Refresh();
        var rescan = NextRescan();
        _lib.File(@"Movies\Alien.1979.mkv");
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
    }

    [Fact]
    public async Task IsQuiet_OnlyWhileNoRescanIsDue_AndNoFileIsHeld()
    {
        _folders.Add(_lib.Root);
        _watcher.Start();
        Assert.True(_watcher.IsQuiet);
        var quietWhenTold = new List<bool>();
        _watcher.Rescanned += _ => quietWhenTold.Add(_watcher.IsQuiet);

        var rescan = NextRescan();
        var path = _lib.File(@"Movies\Heat.1995.mkv");
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Wait.UntilAsync(() => _clock.Armed.Count > 0, Deadline, "the watcher heard of the change");
            Assert.False(_watcher.IsQuiet);
            await WaitsOutAsync(rescan);
            await Wait.UntilAsync(() => _clock.Armed.Contains(HeldCheck), Deadline, "the watcher checks the held file");
            Assert.False(_watcher.IsQuiet);
        }

        rescan = NextRescan();
        await ChecksHeldFilesTwiceAsync();
        await WaitsOutAsync(rescan);
        // Windows may still deliver a notification of the write, which plans one more.
        while (!_watcher.IsQuiet) await WaitsOutAsync(NextRescan());

        Assert.False(quietWhenTold[0]);
        Assert.True(quietWhenTold[^1]);
    }

    [Fact]
    public async Task RemovedFolder_StopsBeingWatchedAfterRefresh()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        new ArchiveStore(_db).RemoveFolder(folder.Id, archive: true);
        _watcher.Refresh();

        _lib.File(@"Movies\Heat.1995.mkv");
        await Task.Delay(Unheard, TestContext.Current.CancellationToken);

        Assert.Empty(_clock.Armed);
        Assert.Equal(0, RescanCount());
    }

    [Fact]
    public async Task FolderThatVanishedAndCameBack_IsWatchedAgainAfterRefresh()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        var lost = NextRescan();
        Directory.Delete(_lib.Root, recursive: true); // the watcher reports an error and rescans
        await WaitsOutAsync(lost, "the watcher heard that the folder is gone");

        Directory.CreateDirectory(_lib.Root);
        _watcher.Refresh();
        var rescan = NextRescan();
        _lib.File(@"Movies\Heat.1995.mkv");
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
    }

    [Fact]
    public async Task BrokenWatchReplacedByRefresh_RescansWhatTheOldOneMissed()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        Directory.Delete(_lib.Root, recursive: true); // the watcher reports an error and plans a rescan
        await Wait.UntilAsync(
            () => _hub.Recent.Any(e => e.Level == ActivityLevel.Warning && e.Message.StartsWith("Lost track")),
            Deadline);

        // The folder is back and holds a file before the planned rescan runs. The replacement doesn't see
        // that file be created, so only a rescan scheduled by Refresh can find it.
        _lib.File(@"Movies\Heat.1995.mkv");
        var rescan = NextRescan();
        _watcher.Refresh();
        await WaitsOutAsync(rescan, "the replacement planned a rescan");

        await Wait.UntilAsync(
            () => _files.ByFolder(folder.Id).Any(f => f.RelPath == @"Movies\Heat.1995.mkv"),
            Deadline);
    }

    [Fact]
    public void MissingFolder_IsSkipped()
    {
        var gone = Path.Combine(Path.GetTempPath(), "reelcabin-gone-" + Guid.NewGuid().ToString("N"));
        _folders.Add(gone);

        _watcher.Start();
        _watcher.Refresh();

        Assert.Equal(0, RescanCount());
    }

    [Fact]
    public async Task Stop_EndsRescans_AndStartResumesThem()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        _watcher.Stop();

        _lib.File(@"Movies\Heat.1995.mkv");
        await Task.Delay(Unheard, TestContext.Current.CancellationToken);
        Assert.Empty(_clock.Armed);
        Assert.Equal(0, RescanCount());

        _watcher.Start();
        var rescan = NextRescan();
        _lib.File(@"Movies\Alien.1979.mkv");
        Assert.Equal(folder.Id, await WaitsOutAsync(rescan));
    }

    [Fact]
    public async Task FailedRescan_RaisesRescanFailed_WithTheFolder()
    {
        var folder = _folders.Add(_lib.Root);
        _watcher.Start();
        var failed = new TaskCompletionSource<LibraryFolder>(TaskCreationOptions.RunContinuationsAsynchronously);
        _watcher.RescanFailed += f => failed.TrySetResult(f);
        // Every insert into files fails, as a full disk would make it.
        using (var connection = _db.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER fail_scan BEFORE INSERT ON files BEGIN SELECT RAISE(ABORT, 'disk I/O error'); END;";
            command.ExecuteNonQuery();
        }

        _lib.File(@"Movies\Heat.1995.mkv");
        Assert.Equal(folder.Id, (await WaitsOutAsync(failed.Task)).Id);
        Assert.Equal(0, RescanCount()); // it did not work, so no Rescanned
        Assert.Null(_hub.Current.ScanOf(folder.Id));
    }

    [Fact]
    public async Task FailingSubscriber_IsLogged_IsNotAFailedRescan_AndWatchingContinues()
    {
        _folders.Add(_lib.Root);
        _watcher.Start();
        var failures = 0;
        _watcher.RescanFailed += _ => Interlocked.Increment(ref failures);
        _throwOnce = 1;
        var rescan = NextRescan();
        _lib.File(@"Movies\Heat.1995.mkv");
        await WaitsOutAsync(rescan);
        await Wait.UntilAsync(() => _hub.Recent.Any(e => e.Level == ActivityLevel.Error), Deadline);

        Assert.Equal(0, Volatile.Read(ref failures)); // the scan worked. Only a subscriber broke

        var next = NextRescan();
        _lib.File(@"Movies\Alien.1979.mkv");
        await WaitsOutAsync(next);
    }

    // No clock passed: the watcher's own system-clock timers stay covered.
    public sealed class RealClock : IDisposable
    {
        private readonly TempLibrary _lib = new();
        private readonly string _dbDir =
            Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
        private readonly LibraryDatabase _db;
        private readonly FolderStore _folders;
        private readonly FileStore _files;
        private readonly LibraryWatcher _watcher;
        private readonly TaskCompletionSource<int> _next = NewSignal();

        public RealClock()
        {
            Directory.CreateDirectory(_dbDir);
            _db = new LibraryDatabase(Path.Combine(_dbDir, "library.db"));
            _folders = new FolderStore(_db);
            _files = new FileStore(_db);
            var hub = new ActivityHub();
            _watcher = new LibraryWatcher(new LibraryScanner(_db, hub), _folders, hub, Debounce, Interval, HeldCheck);
            _watcher.Rescanned += id => _next.TrySetResult(id);
        }

        public void Dispose()
        {
            _watcher.Dispose();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_dbDir)) Directory.Delete(_dbDir, recursive: true);
            _lib.Dispose();
        }

        private Task<int> NextRescan() => _next.Task;

        [Fact]
        public async Task NewFile_TriggersRescan_WithinFiveSeconds()
        {
            var folder = _folders.Add(_lib.Root);
            _watcher.Start();
            var rescan = NextRescan();

            _lib.File(@"Movies\Heat.1995.mkv");

            Assert.Equal(folder.Id, await Within(rescan, Deadline));
            Assert.Equal(@"Movies\Heat.1995.mkv", _files.ByFolder(folder.Id).Single().RelPath);
        }
    }
}
