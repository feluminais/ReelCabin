using System.Diagnostics.CodeAnalysis;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Updates;
using ReelCabin.Desktop.Sharing;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Desktop;

/// <summary>
/// Runs the app's background work. <see cref="Start"/> returns at once. Everything slow happens on the thread pool,
/// so the window shows before the database is open or any scan has finished. Startup order: database, connectivity,
/// identification (which picks up files left pending last time), sharing if it was on, a scan of each enabled folder
/// followed by an identification run, the watcher and the lookout for players started outside the app, then one metadata refresh.
/// <see cref="StopAsync"/> undoes it in reverse.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed class AppHost(
    ActivityHub hub,
    SettingsStore settings,
    LibraryDatabase db,
    Connectivity connectivity,
    FolderStore folders,
    LibraryScanner scanner,
    LibraryWatcher watcher,
    IdentificationService identification,
    MetadataRefresher refresher,
    LocalLibrary library,
    PlaybackService playback,
    PlayerWatcher players,
    FolderRecheck recheck,
    SharingController sharing,
    SeasonsBackfill seasons,
    TmdbLinkBackfill links,
    ImdbBackfill? imdb = null,
    UpdateChecker? updates = null,
    ImdbDataUpdater? imdbData = null,
    FilePosters? filePosters = null,
    KeepAwake? awake = null,
    FieldsBackfill? fields = null,
    MetadataRenewal? renewal = null,
    CreditsBackfill? credits = null,
    AddonManager? addons = null,
    WorkPause? pause = null)
{
    // "Rescan library" scans every enabled folder again, and a scan that works clears the failure.
    private const string RescanHint = "Press Rescan library in the status bar to scan it again.";

    // One entry while the check for folders that came back fails. It leaves when a check works.
    private const string RecheckKey = "folder-recheck";

    private const string ArchiveKey = "archive-gone-files";

    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _sharingSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _keyGate = new();
    private readonly NoEpisodeReport _noEpisode = new(library, hub);
    private readonly ArchiveReport _archive = new(hub);
    private readonly Dictionary<int, string> _failedScans = [];
    private string? _lastKey;
    private string? _lastOmdbKey;
    private readonly object _backfillGate = new();
    private Task _startup = Task.CompletedTask;
    private Task _backfill = Task.CompletedTask;
    private Task _renewing = Task.CompletedTask;
    private Task _addons = Task.CompletedTask;
    private int _lastPending;
    private int _lastSource;
    private int _lastService;
    private MetadataProblem? _lastPause;
    private (TitleSource Sources, TitleFields Movies, TitleFields Shows) _lastFields;
    private ITimer? _recheckTimer;
    private volatile bool _goneFilesWait;

    /// <summary>The background startup. Completes when the first scans, identification and refresh are done.</summary>
    public Task Startup => _startup;

    /// <summary>Completes once sharing has resumed, failed to, or never will because startup ended early. Never throws.</summary>
    public Task SharingSettled => _sharingSettled.Task;

    /// <summary>Call once, from the UI thread, after the window was created.</summary>
    public void Start()
    {
        // The hub starts out "key missing" and "offline". Show what is known now instead of waiting for TMDB.
        var saved = settings.Load();
        SyncKeyState(saved);
        SyncRatingsKey(saved);
        _lastSource = (int)saved.LeadRating;
        _lastService = (int)ServiceInUse(saved);
        _lastFields = FieldsInUse(saved);
        hub.SetOnline(connectivity.IsOnline);

        settings.Changed += OnSettingsChanged;
        hub.StatusChanged += OnStatusChanged;
        watcher.Rescanned += OnRescanned;
        watcher.RescanFailed += ShowScanFailed; // the watcher logs it
        playback.ProgressChanged += OnProgressChanged;
        playback.PlayingChanged += OnPlayingChanged;
        library.Changed += OnLibraryChanged;
        library.TitlesMoved += _archive.Add;
        identification.TitlesReturned += library.ReportReturned;
        if (imdb is not null) imdb.RatingsChanged += library.NotifyChanged;
        if (imdbData is not null) imdbData.RatingsChanged += library.NotifyChanged;
        seasons.Stored += library.NotifyChanged;
        if (fields is not null) fields.Stored += library.NotifyChanged;
        if (renewal is not null) renewal.Renewed += library.NotifyChanged;

        updates?.Start(); // needs no library
        awake?.Start(playback, sharing);
        pause?.Follow(playback);
        if (addons is not null) _addons = Task.Run(() => addons.StartAsync(_stopping.Token)); // beside startup: a module can take its time
        _startup = Task.Run(() => RunStartupAsync(_stopping.Token));
    }

    /// <summary>
    /// Stops the background work in reverse order of <see cref="Start"/>: the open player first (it saves the
    /// position), then startup, watcher, identification and connectivity. The watcher can take up to 30 s, so the
    /// caller bounds the wait. The HTTP client is left to the service provider.
    /// </summary>
    public async Task StopAsync()
    {
        awake?.Stop();
        settings.Changed -= OnSettingsChanged;
        hub.StatusChanged -= OnStatusChanged;
        watcher.Rescanned -= OnRescanned;
        watcher.RescanFailed -= ShowScanFailed;
        playback.ProgressChanged -= OnProgressChanged;
        playback.PlayingChanged -= OnPlayingChanged;
        library.Changed -= OnLibraryChanged;
        library.TitlesMoved -= _archive.Add;
        identification.TitlesReturned -= library.ReportReturned;
        if (imdb is not null) imdb.RatingsChanged -= library.NotifyChanged;
        if (imdbData is not null) imdbData.RatingsChanged -= library.NotifyChanged;
        seasons.Stored -= library.NotifyChanged;
        if (fields is not null) fields.Stored -= library.NotifyChanged;
        if (renewal is not null) renewal.Renewed -= library.NotifyChanged;
        await _stopping.CancelAsync().ConfigureAwait(false);

        await players.DisposeAsync().ConfigureAwait(false);
        await playback.DisposeAsync().ConfigureAwait(false);
        await _startup.ConfigureAwait(false); // never throws: RunStartupAsync catches everything
        Task backfill;
        lock (_backfillGate) backfill = _backfill;
        await backfill.ConfigureAwait(false); // never throws either
        await _renewing.ConfigureAwait(false); // started by startup, and the same
        if (credits is not null)
        {
            credits.Dispose();
            await credits.WhenIdleAsync().ConfigureAwait(false);
        }

        if (_recheckTimer is { } timer) await timer.DisposeAsync().ConfigureAwait(false); // after startup, which creates it
        await sharing.StopForExitAsync().ConfigureAwait(false); // after startup, which may be resuming it
        await _addons.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (addons is not null) await addons.DisposeAsync().ConfigureAwait(false); // after sharing, whose viewers use them
        watcher.Dispose();
        identification.Dispose();
        connectivity.Dispose();
        if (updates is not null) await updates.DisposeAsync().ConfigureAwait(false);
    }

    private async Task RunStartupAsync(CancellationToken ct)
    {
        try
        {
            if (!TryOpenDatabase()) return; // nothing else can work without it
            // In line before the pages first load, so a folder whose first scan never finished doesn't look empty.
            using var line = new FolderLine(hub, folders.All().Where(f => f.Enabled).ToList());
            library.NotifyChanged(); // the pages can read it now

            connectivity.Start();
            identification.Start();

            // Before the scans, which can take minutes: the database is all the server needs.
            await sharing.ResumeAsync().ConfigureAwait(false);
            _sharingSettled.TrySetResult();

            BackUpLibrary();

            await ScanInTurnAsync(line, ct, scanned => _ = IdentifyAsync(ct)).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            watcher.Start();
            players.Start(); // the files it will find are in the library by now
            _recheckTimer = recheck.Clock.CreateTimer(_ => OnRecheckDue(), null, recheck.Interval, Timeout.InfiniteTimeSpan);

            // A run started by identification.Start() is not tied to ct, so stop waiting for it on close.
            await identification.WhenIdleAsync().WaitAsync(ct).ConfigureAwait(false);
            ArchiveGoneFiles(); // the last folder's scan may have failed, and only one that worked is followed by a check
            // An ongoing show is checked when it is opened. The ratings shown follow the keys and the choice, from what
            // is already stored.
            imdbData?.Reconcile(); // IMDb's file may have been deleted or copied in while the app was closed
            refresher.SyncRatings(settings.Load().LeadRating);
            library.NotifyChanged();
            imdb?.FillMissing(); // IMDb ratings the run before, or a scan over OMDb's limit, left out
            await BackfillAsync(ct).ConfigureAwait(false);
            if (renewal is not null) _renewing = renewal.KeepAsync(ct); // last: what is missing matters more than what is old
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception e)
        {
            // A rescan does the scans and the identification over. What startup had not reached yet (watching the
            // folders, following players) only a restart starts.
            hub.Log(
                ActivityLevel.Error,
                $"Library update stopped: {e.Message}",
                "Press Rescan library in the status bar to scan the folders again. If the library still doesn't update, restart ReelCabin.");
        }
        finally
        {
            _sharingSettled.TrySetResult();
        }
    }

    // Before the scans write to it. A copy that can't be made is said once per launch, and the library works without it.
    private void BackUpLibrary()
    {
        try
        {
            db.BackUpIfDue(recheck.Clock);
        }
        catch (SqliteException e)
        {
            // The library itself is at fault, so the advice is the one for a library that won't open.
            hub.Log(ActivityLevel.Warning, $"Couldn't back up the library: {e.Message}", OpenHint(db.Describe(e), db.FilePath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(db.FilePath));
            hub.Log(
                ActivityLevel.Warning,
                $"Couldn't back up the library: {e.Message}",
                $"Check that you can write to {folder} and that its disk has free space, then restart ReelCabin.");
        }
    }

    // Creates or upgrades the database here rather than on the UI thread. A library.db that won't open ends startup:
    // the status bar and Home say what to do about this failure, and the activity panel opens.
    private bool TryOpenDatabase()
    {
        try
        {
            db.Open().Dispose();
            hub.SetLibraryError(null);
            if (db.SetAside is { } kept)
            {
                hub.Log(ActivityLevel.Warning, "Started a new library. The old one is from a test build this version can't open.",
                    $"The old library is saved as {Path.GetFileName(kept)} in {Path.GetDirectoryName(kept)}.");
            }

            return true;
        }
        catch (Exception e)
        {
            var hint = OpenHint(db.Describe(e), db.FilePath);
            hub.Log(ActivityLevel.Error, $"Can't open the library: {e.Message}", hint);
            hub.SetLibraryError(hint);
            return false;
        }
    }

    /// <summary>
    /// What to do about a library that won't open. Going back to a copy is done by hand, so the hint names the files
    /// and their folder. The WAL and its index go out with the database, or SQLite would replay them into the copy.
    /// </summary>
    public static string OpenHint(LibraryProblem problem, string databasePath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        var file = Path.GetFileName(databasePath);
        var moveOut = $"close ReelCabin and move {file}, {file}-wal and {file}-shm out of {folder}";
        var backup = problem.Backup is null ? null : Path.GetFileName(problem.Backup);
        return problem.Kind switch
        {
            LibraryProblemKind.Damaged when backup is not null =>
                $"The library file is damaged. To go back to the last copy, {moveOut}, then copy {backup} there as {file}. Changes made after that copy are lost.",
            LibraryProblemKind.Damaged =>
                $"The library file is damaged. To start a new library, {moveOut}. Folders and watched marks have to be set again.",
            LibraryProblemKind.BackupFailed =>
                $"Couldn't copy the library before updating it. Free some space on the disk with {folder}, check that you can write there, then restart ReelCabin.",
            LibraryProblemKind.UpgradeFailed when backup is not null =>
                $"This version couldn't update the library, and the file is unchanged. Restart ReelCabin to try again. If it fails again, install the version you had before. A copy from before the update is {backup} in {folder}.",
            LibraryProblemKind.UpgradeFailed =>
                "This version couldn't update the library, and the file is unchanged. Restart ReelCabin to try again. If it fails again, install the version you had before.",
            LibraryProblemKind.NewerThanApp when backup is not null =>
                $"A newer ReelCabin saved this library. Install the newest version to open it. To stay on this version, {moveOut}, then copy {backup} there as {file}. Changes the newer version made are lost.",
            LibraryProblemKind.NewerThanApp => "A newer ReelCabin saved this library. Install the newest version to open it.",
            _ => $"Make sure no other program is using {databasePath} and that you can write to it, then restart ReelCabin.",
        };
    }

    /// <summary>
    /// Scans one folder now and records the result. For a folder the user just added, enabled or re-pointed. A failed
    /// scan is logged and shown on the status bar, not thrown. Identification is a separate step
    /// (<see cref="IdentifyPendingAsync"/>), so a caller never waits on the library's whole identification queue.
    /// Throws <see cref="OperationCanceledException"/> when <paramref name="ct"/> or the app closing cancels it.
    /// </summary>
    /// <returns>True when the scan worked.</returns>
    public async Task<bool> ScanFolderAsync(LibraryFolder folder, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping.Token);
        return await ScanAsync(folder, waits: null, linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Identifies what is pending, then tells the pages. Covers every folder, so only closing the app cancels it.
    /// The task ends when the whole queue is done, which can take minutes.
    /// </summary>
    public Task IdentifyPendingAsync() => IdentifyAsync(_stopping.Token);

    /// <summary>
    /// A key was saved in Settings, changed or not. It counts as working until its service rejects it again,
    /// identification asks with it, and with an OMDb key the IMDb ratings the library lacks start to come in.
    /// </summary>
    public void RetryKeys()
    {
        var current = settings.Load();
        lock (_keyGate)
        {
            hub.SetKeyState(current.CanFindTitles ? KeyState.Ok : KeyState.Missing);
            hub.SetRatingsKeyState(KeyState.Ok);
        }

        identification.LiftKeyBlock();
        imdb?.FillMissing();
    }

    /// <summary>Identification asks again with a key that was rejected, as a rescan the person asked for does.</summary>
    public void LiftKeyBlock() => identification.LiftKeyBlock();

    /// <summary>Forgets a removed or switched-off folder's failed scan and unavailable state, so the status bar stops naming it.</summary>
    public void ForgetFolder(int folderId)
    {
        SetScanFailed(folderId, null);
        scanner.Forget(folderId);
    }

    /// <returns>True when the scan worked.</returns>
    private async Task<bool> ScanAsync(LibraryFolder folder, WorkPause? waits, CancellationToken ct)
    {
        try
        {
            var result = await scanner.ScanAsync(folder, ct, waits).ConfigureAwait(false);
            library.RecordScan(folder.Id, result);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't scan {folder.Path}: {e.Message}", RescanHint);
            ShowScanFailed(folder);
            return false;
        }

        SetScanFailed(folder.Id, null);
        return true;
    }

    // The status bar names the folder, and the Folders page reloads: its row leaves its scan text for "Scan failed".
    private void ShowScanFailed(LibraryFolder folder)
    {
        SetScanFailed(folder.Id, FolderName(folder.Path));
        library.NotifyChanged();
    }

    /// <summary>Records that a folder's last scan threw (a name) or worked (null), and publishes the failed folders.</summary>
    private void SetScanFailed(int folderId, string? name)
    {
        string[] names;
        int[] ids;
        lock (_failedScans)
        {
            var changed = name is null ? _failedScans.Remove(folderId) : _failedScans.TryAdd(folderId, name);
            if (!changed) return;
            names = _failedScans.Values.Order(StringComparer.OrdinalIgnoreCase).ToArray();
            ids = _failedScans.Keys.Order().ToArray();
        }

        hub.SetFailedScans(names, ids);
    }

    private static string FolderName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name; // a drive root has no name of its own
    }

    private async Task IdentifyAsync(CancellationToken ct)
    {
        // First, so a file matched in this run meets the title the library already holds for it.
        await LinkTitlesAsync(ct).ConfigureAwait(false);
        await identification.RunPendingAsync(ct).ConfigureAwait(false);
        library.NotifyChanged();
        ArchiveGoneFiles();
        imdb?.FillMissing(); // the run may have stored titles while OMDb's allowance was used up
        lock (_backfillGate) _backfill = Task.WhenAll(_backfill, BackfillAsync(_stopping.Token)); // the caller waits for identification only
    }

    /// <summary>
    /// What the scans found deleted leaves the library, when no scan or rescan is left that could still find it in another
    /// folder or bring a new copy of it. The scan that is left is followed by another check. The recheck timer makes the
    /// one it owes when it fails. Never throws: some callers don't watch the task.
    /// </summary>
    private void ArchiveGoneFiles()
    {
        if (_stopping.IsCancellationRequested) return;

        _goneFilesWait = hub.Current.FolderScans.Count > 0 || !watcher.IsQuiet;
        if (_goneFilesWait) return;

        try
        {
            library.ArchiveGoneFiles();
            hub.Resolve(ArchiveKey);
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't move titles to the Archive: {e.Message}", RescanHint, ArchiveKey);
        }
    }

    // Titles OMDb found get TMDB's data once there is a TMDB key. Never throws: some callers don't watch the task.
    private async Task LinkTitlesAsync(CancellationToken ct)
    {
        try
        {
            if (await links.RunAsync(ct).ConfigureAwait(false) > 0) library.NotifyChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Warning, $"Couldn't update titles from TMDB: {e.Message}");
        }
    }

    // Titles with no poster get one found with their files, shows get the seasons they have no files of, and titles get
    // the fields they were stored without. Never throws: some callers don't watch the task.
    private async Task BackfillAsync(CancellationToken ct)
    {
        if (filePosters is not null) await BackfillOneAsync(filePosters.RunAsync, "Couldn't read posters from the video files", ct).ConfigureAwait(false);
        await BackfillOneAsync(seasons.RunAsync, "Couldn't load show seasons", ct).ConfigureAwait(false);
        if (fields is not null) await BackfillOneAsync(fields.RunAsync, FieldsFailure, ct).ConfigureAwait(false);
        if (!ct.IsCancellationRequested) credits?.FillMissing(); // goes on by itself: 1,200 files take it about 12 minutes
    }

    private const string FieldsFailure = "Couldn't load title details";

    private static (TitleSource Sources, TitleFields Movies, TitleFields Shows) FieldsInUse(AppSettings current) =>
        (current.SourcesOn, current.WantedFields(TitleKind.Movie), current.WantedFields(TitleKind.Show));

    // A source that was switched on, or a field only one source has, can add to the titles already stored.
    private void SyncFields(AppSettings current)
    {
        var used = FieldsInUse(current);
        lock (_keyGate)
        {
            if (_lastFields == used) return;
            _lastFields = used;
        }

        if (fields is null) return;

        lock (_backfillGate) _backfill = Task.WhenAll(_backfill, BackfillOneAsync(RunAgainAsync, FieldsFailure, _stopping.Token));

        // A run already going has passed titles by the settings as they were, so another follows it.
        // The seasons come after: a show read again can have some its last source had no list of.
        async Task<int> RunAgainAsync(CancellationToken ct) =>
            await fields.RunAsync(ct).ConfigureAwait(false) + await fields.RunAsync(ct).ConfigureAwait(false)
            + await seasons.RunAsync(ct).ConfigureAwait(false);
    }

    private async Task BackfillOneAsync(Func<CancellationToken, Task<int>> run, string failure, CancellationToken ct)
    {
        try
        {
            if (await run(ct).ConfigureAwait(false) > 0) library.NotifyChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Warning, $"{failure}: {e.Message}");
        }
    }

    // A watcher rescan only reports the folder id, so there is no result for RecordScan. The watcher raises this
    // only after a scan that worked. A failed rescan is logged by the watcher itself.
    private void OnRescanned(int folderId)
    {
        SetScanFailed(folderId, null);
        library.NotifyChanged();
        _ = IdentifyAsync(_stopping.Token);
    }

    // Off the timer's thread. The timer is re-armed once a check is done, so checks never overlap.
    private void OnRecheckDue() => _ = Task.Run(async () =>
    {
        try
        {
            await RecheckFoldersAsync(_stopping.Token).ConfigureAwait(false);
            hub.Resolve(RecheckKey);
            if (_goneFilesWait) ArchiveGoneFiles();
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            // The timer below is set again whatever happened, so the next check is one interval away.
            hub.Log(
                ActivityLevel.Error,
                $"Couldn't check the folders: {e.Message}",
                "The check repeats by itself. To scan now, press Rescan library in the status bar.",
                RecheckKey);
        }

        if (!_stopping.IsCancellationRequested) _recheckTimer?.Change(recheck.Interval, Timeout.InfiniteTimeSpan);
    });

    /// <summary>
    /// An unavailable folder that exists again (the drive was plugged back in) is scanned and identified. The
    /// watcher is refreshed every time, so it picks up such a folder and replaces a watcher that broke.
    /// </summary>
    private async Task RecheckFoldersAsync(CancellationToken ct)
    {
        var unavailable = scanner.UnavailableFolderIds();
        var back = folders.All().Where(f => f.Enabled && unavailable.Contains(f.Id) && Directory.Exists(f.Path)).ToList();
        using var line = new FolderLine(hub, back);
        await ScanInTurnAsync(line, ct, folder =>
        {
            hub.Log(ActivityLevel.Info, $"Folder available again: {FolderName(folder.Path)}");
            library.NotifyChanged();
            _ = IdentifyAsync(ct);
        }).ConfigureAwait(false);

        watcher.Refresh();
    }

    /// <summary>
    /// Scans the folders in line one after another. <paramref name="scanned"/> runs after each scan that worked. Each
    /// folder is read again when its turn comes: one the user switched off or removed while it waited is skipped,
    /// and one they moved is scanned where it is now.
    /// </summary>
    private async Task ScanInTurnAsync(FolderLine line, CancellationToken ct, Action<LibraryFolder> scanned)
    {
        for (var i = 0; i < line.Folders.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var folder = ReadAgain(line.Folders[i]);
            var worked = folder is { Enabled: true } && await ScanAsync(folder, pause, ct).ConfigureAwait(false);
            line.Leave(i);
            if (worked) scanned(folder!);
        }
    }

    /// <summary>
    /// The folder as it is now, or null when it was removed. A read that fails counts as a failed scan of that folder,
    /// so the rest of the line, the watcher and the recheck timer still start.
    /// </summary>
    private LibraryFolder? ReadAgain(LibraryFolder queued)
    {
        try
        {
            return folders.All().FirstOrDefault(f => f.Id == queued.Id);
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't scan {queued.Path}: {e.Message}", RescanHint);
            ShowScanFailed(queued);
            return null;
        }
    }

    /// <summary>
    /// Folders waiting for their turn to scan: each shows as waiting from the moment the line is made, so its row never
    /// says it is empty. Disposing it lets go of the ones still in line, as when closing cuts the run short.
    /// </summary>
    private sealed class FolderLine : IDisposable
    {
        private readonly IDisposable[] _queued;

        public FolderLine(ActivityHub hub, IReadOnlyList<LibraryFolder> folders)
        {
            Folders = folders;
            _queued = folders.Select(f => hub.QueueScan(f.Id)).ToArray();
        }

        public IReadOnlyList<LibraryFolder> Folders { get; }

        public void Leave(int index) => _queued[index].Dispose();

        public void Dispose()
        {
            foreach (var queued in _queued) queued.Dispose();
        }
    }

    // Watched marks and resume positions show on Home, the grids and the title page.
    private void OnProgressChanged() => library.NotifyProgressChanged();

    // The drive of the file that was just played is awake.
    private void OnPlayingChanged()
    {
        if (!playback.IsPlaying) credits?.FillMissing();
    }

    // Identification also runs by itself when the connection returns, the key changes or the request limit frees up.
    // When its queue empties, the library has new matches to show. When what it waits for changes, the titles
    // without a match say so.
    private void OnStatusChanged(StatusSnapshot status)
    {
        var previous = Interlocked.Exchange(ref _lastPending, status.PendingIdentification);
        var emptied = previous > 0 && status.PendingIdentification == 0;
        var pauseBefore = Interlocked.Exchange(ref _lastPause, status.IdentificationPause);
        if (emptied || pauseBefore?.Reason != status.IdentificationPause?.Reason) library.NotifyChanged();
        if (!emptied) return;

        imdb?.FillMissing();
        _goneFilesWait = true; // a run that started by itself is followed by no check
    }

    // Off the caller's thread: the library announces a change from wherever it was made, the UI thread included.
    private void OnLibraryChanged() => _ = Task.Run(_noEpisode.Update);

    private void OnSettingsChanged(AppSettings changed)
    {
        if (SyncKeyState(changed)) _ = LinkTitlesAsync(_stopping.Token);
        SyncRatingsKey(changed);
        SyncRatingSource(changed.LeadRating);
        SyncFields(changed);

        // "Online" is about the service in use: when that changes, the answer may too.
        var service = (int)ServiceInUse(changed);
        if (Interlocked.Exchange(ref _lastService, service) != service) connectivity.CheckSoon();
    }

    /// <summary>The service titles are found with. TMDB while none is set up.</summary>
    public static ApiService ServiceInUse(AppSettings current) => current.TitleService ?? ApiService.Tmdb;

    // The rating the library shows first follows the keys and the choice. It is read from the cache, so nothing is fetched.
    private void SyncRatingSource(RatingSource source)
    {
        if (Interlocked.Exchange(ref _lastSource, (int)source) == (int)source) return;

        _ = Task.Run(() =>
        {
            try
            {
                refresher.SyncRatings(source);
                library.NotifyChanged();
            }
            catch (Exception e)
            {
                hub.Log(ActivityLevel.Warning, $"Couldn't switch the ratings: {e.Message}");
            }
        });
    }

    // The OMDb key is optional, so no key is no problem. Like the TMDB key, a new one is assumed to work until OMDb
    // rejects it.
    private void SyncRatingsKey(AppSettings current)
    {
        var key = current.HasOmdbKey ? current.OmdbKey!.Trim() : null;
        lock (_keyGate)
        {
            if (key is null || key != _lastOmdbKey || hub.Current.RatingsKeyState == KeyState.Missing) hub.SetRatingsKeyState(KeyState.Ok);
            hub.SetHasOmdbKey(key is not null);
            _lastOmdbKey = key;
        }
    }

    // A new key is assumed to work until TMDB says otherwise. TmdbClient reports Rejected on its first 401. Titles can
    // come from OMDb or Wikidata instead, so a missing TMDB key is only a problem when neither is on.
    // True when the TMDB key is new.
    private bool SyncKeyState(AppSettings current)
    {
        var key = current.HasTmdbKey ? current.TmdbKey!.Trim() : null;
        lock (_keyGate)
        {
            var added = key is not null && key != _lastKey;
            if (key is null) hub.SetKeyState(current.CanFindTitles ? KeyState.Ok : KeyState.Missing);
            else if (added || hub.Current.KeyState == KeyState.Missing) hub.SetKeyState(KeyState.Ok);
            _lastKey = key;
            return added;
        }
    }
}
