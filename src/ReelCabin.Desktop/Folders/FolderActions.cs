using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;

namespace ReelCabin.Desktop;

/// <param name="Problem">Why nothing was done, in words for the user. Null when it worked.</param>
public sealed record FolderOutcome(string? Problem)
{
    public static FolderOutcome Done { get; } = new((string?)null);

    public bool Ok => Problem is null;

    public static FolderOutcome Refused(string problem) => new(problem);
}

/// <param name="Preview">What a delete would take along. Null when it can't be done.</param>
/// <param name="Problem">Why not, in words for the user. Null when it can.</param>
public sealed record IgnoredLook(IgnoredPreview? Preview, string? Problem);

/// <summary>
/// What the Folders page can do. Each call writes to the database and returns. Scanning and identification carry on
/// in the background (<see cref="WhenIdleAsync"/> waits for them).
/// </summary>
public interface IFolderActions
{
    /// <param name="contents">What the folder holds.</param>
    Task<FolderOutcome> AddAsync(string path, FolderContents contents = FolderContents.Titles);

    Task<FolderOutcome> RemoveAsync(int folderId);

    Task<FolderOutcome> SetEnabledAsync(int folderId, bool enabled);

    Task<FolderOutcome> RepointAsync(int folderId, string newPath);

    /// <summary>Takes back "not a movie or show" for files and starts identification, which places them like new ones.</summary>
    Task<FolderOutcome> RestoreFilesAsync(IReadOnlyCollection<int> fileIds);

    /// <summary>Looks at an ignored folder or file before the question whether to delete it.</summary>
    Task<IgnoredLook> LookAtIgnoredAsync(IgnoredEntry entry);

    /// <summary>Sends an ignored folder or file to the Recycle Bin. Refused when it would be deleted for good, or changed since the question.</summary>
    Task<FolderOutcome> DeleteIgnoredAsync(IgnoredPreview preview);

    /// <summary>Moves an ignored folder or file into <paramref name="targetFolder"/>, and scans the library folder it is in then.</summary>
    Task<FolderOutcome> MoveIgnoredAsync(IgnoredEntry entry, string targetFolder);

    /// <summary>Completes when the scans and identification runs these calls started have finished.</summary>
    Task WhenIdleAsync();
}

/// <summary>
/// Adds, removes, disables and re-points library folders. The database write comes first and the library is told
/// at once, so the page shows the change. After that, off the UI thread, the folder is scanned (which records the
/// scan and tells the library again), the watcher is refreshed, and only then identification starts as a step of its
/// own that nothing waits on except <see cref="WhenIdleAsync"/>. Removing or switching a
/// folder off first stops its scan and its watcher, so nothing writes rows for a folder that is going away.
/// On disk it changes only what is ignored, when the person deletes or moves it.
/// </summary>
public sealed class FolderActions(
    FolderStore folders,
    LibraryWatcher watcher,
    AppHost host,
    LocalLibrary library,
    ActivityHub hub) : IFolderActions
{
    private sealed record ScanRun(CancellationTokenSource Cancel, Task Task);

    private readonly object _gate = new();
    private readonly HashSet<Task> _inFlight = [];
    private readonly Dictionary<int, ScanRun> _scans = [];

    public Task<FolderOutcome> AddAsync(string path, FolderContents contents = FolderContents.Titles) => RunAsync("add the folder", () =>
    {
        var normalized = FolderStore.Normalize(path);
        if (!Directory.Exists(normalized)) return Task.FromResult(FolderOutcome.Refused("Can't find that folder."));
        if (Conflict(normalized, folders.All(), ignoreId: null) is { } problem) return Task.FromResult(FolderOutcome.Refused(problem));

        var folder = folders.Add(normalized);
        if (contents != FolderContents.Titles) library.SetFolderContents(folder.Id, "", contents); // before its first scan
        StartScan(folder); // first, so the page sees the folder waiting to scan, not empty
        library.NotifyChanged();
        return Task.FromResult(FolderOutcome.Done);
    });

    public Task<FolderOutcome> RemoveAsync(int folderId) => RunAsync("remove the folder", async () =>
    {
        await StopScanAsync(folderId).ConfigureAwait(false);

        // Switch it off and let the watcher drop it before the rows go: a rescan of a folder being deleted would fail.
        folders.SetEnabled(folderId, false);
        // Before the watcher, which can wait for a running scan: a stream request must not pass for that long.
        library.NotifyChanged();
        watcher.Refresh();
        library.RemoveFolder(folderId);
        host.ForgetFolder(folderId);
        library.NotifyChanged();
        return FolderOutcome.Done;
    });

    public Task<FolderOutcome> SetEnabledAsync(int folderId, bool enabled) => RunAsync(enabled ? "enable the folder" : "disable the folder", async () =>
    {
        var folder = folders.All().FirstOrDefault(f => f.Id == folderId);
        if (folder is null) return Gone;

        if (enabled)
        {
            folders.SetEnabled(folderId, true);
            StartScan(folder with { Enabled = true });
            library.NotifyChanged();
            return FolderOutcome.Done;
        }

        await StopScanAsync(folderId).ConfigureAwait(false);
        folders.SetEnabled(folderId, false);
        library.NotifyChanged();
        watcher.Refresh();
        host.ForgetFolder(folderId);
        library.NotifyChanged();
        return FolderOutcome.Done;
    });

    public Task<FolderOutcome> RepointAsync(int folderId, string newPath) => RunAsync("change the folder's location", async () =>
    {
        var all = folders.All();
        var folder = all.FirstOrDefault(f => f.Id == folderId);
        if (folder is null) return Gone;

        var normalized = FolderStore.Normalize(newPath);
        if (!Directory.Exists(normalized)) return FolderOutcome.Refused("Can't find that folder.");
        if (Conflict(normalized, all, ignoreId: folderId) is { } problem) return FolderOutcome.Refused(problem);

        await StopScanAsync(folderId).ConfigureAwait(false);
        folders.Repoint(folderId, normalized);
        var moved = folder with { Path = normalized };
        if (moved.Enabled) StartScan(moved);
        else watcher.Refresh();
        library.NotifyChanged();
        return FolderOutcome.Done;
    });

    public Task<FolderOutcome> RestoreFilesAsync(IReadOnlyCollection<int> fileIds) => RunAsync("add it back", () =>
    {
        library.AddBack(fileIds);
        Track(host.IdentifyPendingAsync());
        return Task.FromResult(FolderOutcome.Done);
    });

    public async Task<IgnoredLook> LookAtIgnoredAsync(IgnoredEntry entry)
    {
        IgnoredPreview? preview = null;
        var outcome = await RunAsync("read the folder", () =>
        {
            preview = library.PreviewIgnored(entry);
            return Task.FromResult(FolderOutcome.Done);
        }).ConfigureAwait(false);
        return new IgnoredLook(preview, outcome.Problem);
    }

    public Task<FolderOutcome> DeleteIgnoredAsync(IgnoredPreview preview) => RunAsync("delete it", () =>
    {
        library.DeleteIgnored(preview);
        return Task.FromResult(FolderOutcome.Done);
    });

    public Task<FolderOutcome> MoveIgnoredAsync(IgnoredEntry entry, string targetFolder) => RunAsync("move it", () =>
    {
        if (library.MoveIgnored(entry, targetFolder) is { } folderId && folders.All().FirstOrDefault(f => f.Id == folderId) is { Enabled: true } folder)
            StartScan(folder);
        return Task.FromResult(FolderOutcome.Done);
    });

    /// <summary>
    /// The palette's "Rescan library": starts a scan of every enabled folder (each one then refreshes the watcher and
    /// identifies, as after an add) and returns once they are started. The status bar shows the progress.
    /// </summary>
    public Task<FolderOutcome> RescanAllAsync() => RunAsync("rescan the library", () =>
    {
        host.LiftKeyBlock(); // a rescan asked for also asks again with a key that was rejected
        foreach (var folder in folders.All().Where(f => f.Enabled)) StartScan(folder);
        return Task.FromResult(FolderOutcome.Done);
    });

    // A scan tracks its identification run before it finishes, so waiting again until nothing unfinished is left
    // also waits for runs that started while the first ones were awaited.
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_gate) running = [.. _inFlight.Where(t => !t.IsCompleted)];
            if (running.Length == 0) return;
            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The cancellation token of the folder's scan run, or <see cref="CancellationToken.None"/> when it has none. A
    /// stop cancels it before it waits for the run. The app does not call this.
    /// </summary>
    internal CancellationToken ScanToken(int folderId)
    {
        lock (_gate) return _scans.TryGetValue(folderId, out var run) ? run.Cancel.Token : CancellationToken.None;
    }

    private static readonly FolderOutcome Gone = FolderOutcome.Refused("That folder is no longer in the library.");

    // The database work runs on the thread pool, and a failure reaches the page as a message, not an exception.
    private Task<FolderOutcome> RunAsync(string what, Func<Task<FolderOutcome>> work) => Task.Run(async () =>
    {
        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (DiskProblemException e)
        {
            return FolderOutcome.Refused(e.Message);
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't {what}: {e.Message}", "Restart ReelCabin to try again.");
            return FolderOutcome.Refused($"Couldn't {what}. See the status panel.");
        }
    });

    /// <summary>
    /// Scans the folder, then refreshes the watcher so it watches the folder (or its new location) from now on.
    /// A scan already running for the same folder is cancelled, and this one starts after it has stopped. The folder
    /// shows as waiting to scan from now until its scanner starts.
    /// </summary>
    private void StartScan(LibraryFolder folder)
    {
        lock (_gate)
        {
            _scans.TryGetValue(folder.Id, out var previous);
            previous?.Cancel.Cancel();

            var queued = hub.QueueScan(folder.Id);
            var cancel = new CancellationTokenSource();
            var task = Task.Run(() => ScanThenWatchAsync(folder, previous?.Task, queued, cancel.Token));
            _scans[folder.Id] = new ScanRun(cancel, task);
            Track(task);
        }
    }

    private async Task ScanThenWatchAsync(LibraryFolder folder, Task? previous, IDisposable queued, CancellationToken ct)
    {
        try
        {
            bool scanned;
            using (queued) // a cancelled run that never scanned stops waiting too
            {
                if (previous is not null) await previous.ConfigureAwait(false); // never throws: it catches its own
                scanned = await host.ScanFolderAsync(folder, ct).ConfigureAwait(false);
            }

            // Watch the folder first: identification can run for minutes, and it is not part of this run, so a
            // remove or disable that cancels and awaits the scan never waits for it.
            watcher.Refresh();
            if (scanned) Track(host.IdentifyPendingAsync());
        }
        catch (OperationCanceledException)
        {
            // Removed, switched off or scanned again: whoever cancelled it carries on from here.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't finish setting up {folder.Path}: {e.Message}", "Restart ReelCabin to try again.");
        }
    }

    private async Task StopScanAsync(int folderId)
    {
        ScanRun? run;
        lock (_gate) _scans.Remove(folderId, out run);
        if (run is null) return;

        await run.Cancel.CancelAsync().ConfigureAwait(false);
        await run.Task.ConfigureAwait(false);
    }

    private void Track(Task task)
    {
        lock (_gate) _inFlight.Add(task);
        _ = task.ContinueWith(
            finished =>
            {
                lock (_gate) _inFlight.Remove(finished);
            },
            TaskScheduler.Default);
    }

    private static string? Conflict(string path, IEnumerable<LibraryFolder> existing, int? ignoreId)
    {
        foreach (var other in existing)
        {
            if (other.Id == ignoreId) continue;

            var otherPath = FolderStore.Normalize(other.Path);
            if (string.Equals(otherPath, path, StringComparison.OrdinalIgnoreCase))
                return "That folder is already in the library.";
            if (IsInside(path, otherPath))
                return $"That folder is inside {otherPath}, which is already in the library.";
            if (IsInside(otherPath, path))
                return $"That folder contains {otherPath}, which is already in the library. Remove that folder first.";
        }

        return null;
    }

    private static bool IsInside(string child, string parent) =>
        child.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
}
