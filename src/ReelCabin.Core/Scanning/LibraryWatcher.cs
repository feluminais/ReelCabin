using ReelCabin.Core.Activity;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Scanning;

/// <summary>
/// Keeps the database current while the app is open: one <see cref="FileSystemWatcher"/> per enabled library
/// folder. A change in a folder that has been quiet rescans it once its files stop changing. Changes after that,
/// as a long copy keeps making them, are collected into one rescan per interval. A file that a rescan found still
/// held by the program writing it is rescanned for as soon as it is free. A folder never has two scans at once.
/// It only reads the library folders.
/// </summary>
public sealed class LibraryWatcher : IDisposable
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(2);

    /// <summary>The shortest time from the end of a folder's rescan to the next one that its changes cause.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(5);

    /// <summary>How often the files a rescan had to skip are tried again.</summary>
    public static readonly TimeSpan DefaultHeldCheck = TimeSpan.FromSeconds(5);

    private const int BufferSize = 64 * 1024;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Off = Timeout.InfiniteTimeSpan;

    // Extensions of files that are never videos or folders. A path that is already gone can't be checked, so
    // one with any other extension might have been a folder ("Heat.1995.1080p.x264-GRP", "Mr. Robot").
    private static readonly HashSet<string> NonVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".nfo", ".md", ".jpg", ".jpeg", ".png", ".srt", ".ass", ".sub", ".idx", ".sfv", ".md5",
        ".exe", ".bin", ".ini", ".bat", ".url", ".torrent",
    };

    private readonly LibraryScanner _scanner;
    private readonly FolderStore _folders;
    private readonly ActivityHub _hub;
    private readonly TimeSpan _debounce;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _heldCheck;
    private readonly TimeProvider _time;
    private readonly WorkPause? _pause;
    private readonly object _gate = new();
    private readonly Dictionary<int, Watch> _watches = [];
    private bool _started;
    private bool _disposed;

    /// <param name="time">The clock of the debounce, interval and held-file waits. Null is the system clock.</param>
    /// <param name="pause">Where a rescan waits while something plays.</param>
    public LibraryWatcher(LibraryScanner scanner, FolderStore folders, ActivityHub hub, TimeSpan? debounce = null,
        TimeSpan? interval = null, TimeSpan? heldCheck = null, TimeProvider? time = null, WorkPause? pause = null)
    {
        _scanner = scanner;
        _folders = folders;
        _hub = hub;
        _debounce = debounce ?? DefaultDebounce;
        _interval = interval ?? DefaultInterval;
        _heldCheck = heldCheck ?? DefaultHeldCheck;
        _time = time ?? TimeProvider.System;
        _pause = pause;
    }

    /// <summary>Raised on a background thread after a folder's rescan finished, with the folder id.</summary>
    public event Action<int>? Rescanned;

    /// <summary>
    /// No folder is being rescanned, is due a rescan, or has a file another program still writes. While it is false,
    /// <see cref="Rescanned"/> is raised again later.
    /// </summary>
    public bool IsQuiet
    {
        get
        {
            lock (_gate) return _watches.Values.All(w => !w.Scanning && !w.Due && w.Held.Count == 0);
        }
    }

    /// <summary>Raised on a background thread after a folder's rescan threw (it is logged too). Not raised when stopping.</summary>
    public event Action<LibraryFolder>? RescanFailed;

    /// <summary>Starts watching every enabled folder that exists. Does nothing when already started.</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
        }

        Refresh();
    }

    /// <summary>
    /// Re-reads the folder list and adds or drops watchers to match: call it after a folder was added, removed,
    /// enabled, disabled or repointed, or came back after being unavailable. A watcher that reported an error is
    /// replaced when its folder exists. Does nothing before <see cref="Start"/>.
    /// </summary>
    public void Refresh()
    {
        // Read the store outside the lock. It only touches the database.
        var wanted = _folders.All()
            .Where(f => f.Enabled && Directory.Exists(f.Path))
            .ToDictionary(f => f.Id);

        List<Watch> dropped = [];
        HashSet<int> recovering = [];
        lock (_gate)
        {
            if (!_started || _disposed) return;

            foreach (var (id, watch) in _watches.ToArray())
            {
                // A watcher that reported an error may be dead (its folder vanished). A fresh one replaces it.
                if (wanted.TryGetValue(id, out var folder) && watch.Folder.Path == folder.Path && !watch.Broken) continue;
                // The broken watch had a rescan planned or running that its shutdown cancels.
                if (watch.Broken && wanted.ContainsKey(id)) recovering.Add(id);
                _watches.Remove(id);
                watch.Closed = true;
                dropped.Add(watch);
            }

            foreach (var folder in wanted.Values)
            {
                if (_watches.ContainsKey(folder.Id)) continue;
                var watch = TryWatch(folder);
                if (watch is null) continue;
                _watches[folder.Id] = watch;
                // Events were lost while the old watch was broken: the replacement rescans what it missed.
                if (recovering.Contains(folder.Id)) Schedule(watch);
            }
        }

        foreach (var watch in dropped) Shutdown(watch);
    }

    /// <summary>Stops watching and waits for running scans to end. <see cref="Start"/> can be called again.</summary>
    public void Stop()
    {
        List<Watch> all;
        lock (_gate)
        {
            _started = false;
            all = [.. _watches.Values];
            _watches.Clear();
            foreach (var watch in all) watch.Closed = true;
        }

        foreach (var watch in all) Shutdown(watch);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
    }

    private Watch? TryWatch(LibraryFolder folder)
    {
        FileSystemWatcher? fsw = null;
        Watch? watch = null;
        try
        {
            fsw = new FileSystemWatcher(folder.Path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = BufferSize,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            var created = watch = new Watch(folder, fsw);
            created.Timer = _time.CreateTimer(_ => OnTimer(created), null, Off, Off);
            created.HeldTimer = _time.CreateTimer(_ => OnHeldCheck(created), null, Off, Off);

            // Only changes the scanner cares about: a torrent client writing a partial download, or a file in a
            // hidden folder, would otherwise keep the folder rescanning for as long as the download runs.
            fsw.Created += (_, e) =>
            {
                if (Matters(folder.Path, e.FullPath)) Schedule(created);
            };
            // A directory's own Changed event is only a timestamp update. Windows also fires it when the scan
            // opens a file for the first time, which would queue a pointless second scan after every scan.
            fsw.Changed += (_, e) =>
            {
                if (!Directory.Exists(e.FullPath) && Matters(folder.Path, e.FullPath)) Schedule(created);
            };
            fsw.Deleted += (_, e) =>
            {
                if (Matters(folder.Path, e.FullPath)) Schedule(created);
            };
            fsw.Renamed += (_, e) =>
            {
                if (Matters(folder.Path, e.FullPath) || Matters(folder.Path, e.OldFullPath)) Schedule(created);
            };
            fsw.Error += (_, e) =>
            {
                // The buffer overflowed or the folder vanished: individual events are lost, so rescan it all.
                created.Broken = true;
                _hub.Log(ActivityLevel.Warning,
                    $"Lost track of changes in {Path.GetFileName(folder.Path)}. Rescanning it.",
                    e.GetException().Message);
                Schedule(created);
            };
            fsw.EnableRaisingEvents = true;
            return created;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _hub.Log(ActivityLevel.Warning, $"Can't watch {Path.GetFileName(folder.Path)} for changes.", ex.Message);
            fsw?.Dispose();
            watch?.Timer?.Dispose();
            watch?.HeldTimer?.Dispose();
            watch?.Cancel.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Whether a change to <paramref name="fullPath"/> can change what a scan finds: a video outside hidden folders
    /// and not a partial download, or a folder (it may hold videos). A path that is already gone can't be checked,
    /// so it counts unless it has a known non-video file extension.
    /// </summary>
    private static bool Matters(string folderPath, string fullPath)
    {
        // The size is unknown here, so the small-sample rule is left to the scan.
        if (MediaFileRules.IsIgnored(Path.GetRelativePath(folderPath, fullPath), long.MaxValue)) return false;
        if (MediaFileRules.IsVideo(fullPath)) return true;
        if (Directory.Exists(fullPath)) return true;
        if (File.Exists(fullPath)) return false;
        return !NonVideoExtensions.Contains(Path.GetExtension(fullPath));
    }

    /// <summary>Plans a rescan for a change in the folder.</summary>
    private void Schedule(Watch watch)
    {
        lock (_gate)
        {
            if (watch.Closed) return;
            // A running scan may already be past what changed, so it plans the next one when it ends.
            if (watch.Scanning) watch.Changed = true;
            else Arm(watch);
        }
    }

    // Sets the timer to the end of the quiet period, or to the end of the interval when that is later. Needs _gate.
    private void Arm(Watch watch)
    {
        watch.Due = true;
        var rest = watch.ScannedAt is { } at ? _interval - _time.GetElapsedTime(at) : TimeSpan.Zero;
        watch.Timer!.Change(rest > _debounce ? rest : _debounce, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer(Watch watch)
    {
        lock (_gate) StartScan(watch, forFreedFile: false);
    }

    // Needs _gate.
    private void StartScan(Watch watch, bool forFreedFile)
    {
        if (watch.Closed || watch.Scanning) return;
        watch.Scanning = true;
        watch.Changed = false;
        watch.Due = false;
        watch.Timer!.Change(Off, Off); // this scan covers what the timer was set for
        watch.HeldTimer!.Change(Off, Off);
        watch.Running = Task.Run(() => RunScan(watch, forFreedFile));
    }

    private async Task RunScan(Watch watch, bool forFreedFile)
    {
        ScanResult? result = null;
        try
        {
            result = await _scanner.ScanAsync(watch.Folder, watch.Cancel.Token, _pause).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (watch.Cancel.IsCancellationRequested)
        {
            // Stopping: the scan transaction rolled back, the next start rescans.
        }
        catch (Exception ex)
        {
            // A failed scan must not end the watcher.
            _hub.Log(ActivityLevel.Error, $"Rescan of {Path.GetFileName(watch.Folder.Path)} failed.", ex.Message);
            if (!watch.Closed) Notify(() => RescanFailed?.Invoke(watch.Folder));
        }

        lock (_gate)
        {
            watch.Scanning = false;
            watch.ScannedAt = _time.GetTimestamp();
            if (watch.Closed) return;

            // A failed scan is not tried again for a held file: it would fail again at every check.
            var skipped = result?.SkippedLocked ?? [];
            Hold(watch, skipped, forFreedFile);
            if (watch.Held.Count > 0) watch.HeldTimer!.Change(_heldCheck, Timeout.InfiniteTimeSpan);
            // A skipped file nothing waits for is looked at again after the interval.
            if (watch.Changed || skipped.Count > watch.Held.Count) Arm(watch);
        }

        // Last, so whoever hears it and asks IsQuiet isn't told about this scan.
        if (result is not null) Notify(() => Rescanned?.Invoke(watch.Folder.Id));
    }

    // The files to try again. A rescan made for a freed file only keeps waiting for the ones already waited for:
    // when files are copied one after another, chasing each new one would rescan the folder all the way through.
    // Needs _gate.
    private static void Hold(Watch watch, IReadOnlyList<string> skipped, bool forFreedFile)
    {
        var held = new Dictionary<string, FileStamp?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in skipped)
        {
            if (!forFreedFile || watch.Held.ContainsKey(path)) held[path] = null;
        }

        watch.Held = held;
    }

    /// <summary>
    /// Tries the files the last rescan skipped. One that can be opened and has not changed since the check before
    /// is finished, and the folder is rescanned for it without waiting for the interval.
    /// </summary>
    private void OnHeldCheck(Watch watch)
    {
        Dictionary<string, FileStamp?> held;
        lock (_gate)
        {
            if (watch.Closed || watch.Scanning) return;
            held = watch.Held;
        }

        // Read the files outside the lock. A slow drive must not stall the other folders.
        var seen = held.Keys.ToDictionary(path => path, path => Stamp(Path.Combine(watch.Folder.Path, path)));

        lock (_gate)
        {
            // A scan that started meanwhile has its own list.
            if (watch.Closed || watch.Scanning || !ReferenceEquals(held, watch.Held)) return;

            if (seen.Any(s => s.Value is not null && s.Value == held[s.Key]))
            {
                StartScan(watch, forFreedFile: true);
                return;
            }

            foreach (var (path, stamp) in seen) held[path] = stamp;
            watch.HeldTimer!.Change(_heldCheck, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The file's size and time, or null while it is held or when it is gone.</summary>
    private static FileStamp? Stamp(string path)
    {
        if (LibraryScanner.IsLocked(path)) return null;

        try
        {
            var file = new FileInfo(path);
            return new FileStamp(file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A failing subscriber must not end the watcher either.
    private void Notify(Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception ex)
        {
            _hub.Log(ActivityLevel.Error, "Couldn't act on a folder rescan.", ex.Message);
        }
    }

    /// <summary>Stops one folder's events and timer, cancels its scan and waits for it to end. Needs Closed set.</summary>
    private void Shutdown(Watch watch)
    {
        watch.Watcher.EnableRaisingEvents = false;
        watch.Watcher.Dispose();

        Task? running;
        lock (_gate)
        {
            watch.Timer!.Dispose();
            watch.HeldTimer!.Dispose();
            running = watch.Running;
        }

        watch.Cancel.Cancel();
        try
        {
            running?.Wait(StopTimeout);
        }
        catch (AggregateException)
        {
            // RunScan handles its own failures. Nothing to surface here.
        }

        watch.Cancel.Dispose();
    }

    private sealed class Watch(LibraryFolder folder, FileSystemWatcher watcher)
    {
        public LibraryFolder Folder { get; } = folder;
        public FileSystemWatcher Watcher { get; } = watcher;
        public CancellationTokenSource Cancel { get; } = new();
        public ITimer? Timer { get; set; }
        public ITimer? HeldTimer { get; set; }
        public Task? Running { get; set; }
        public volatile bool Closed;
        public volatile bool Broken;
        public bool Scanning { get; set; }

        /// <summary>Something changed while the running scan was under way.</summary>
        public bool Changed { get; set; }

        /// <summary>A rescan is planned.</summary>
        public bool Due { get; set; }

        /// <summary>When the last rescan ended, as a timestamp of the watcher's clock. Null before the first.</summary>
        public long? ScannedAt { get; set; }

        /// <summary>The skipped files to try again, each with what the last check saw of it.</summary>
        public Dictionary<string, FileStamp?> Held { get; set; } = [];
    }

    private readonly record struct FileStamp(long Size, DateTime Written);
}
