using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A top-level folder a scan skipped because no video is below it.</summary>
public sealed record IgnoredFolder(string Name, string Label);

/// <summary>A file marked "not a movie or show", which Restore sends back to identification.</summary>
public sealed record NotMediaItem(int FileId, string RelPath, string Label);

/// <summary>
/// One library folder as the Folders page shows it. The row comes from the library. The scan state comes from the hub
/// and changes in place while a scan runs (<see cref="SetScan"/>), so the row's progress bar is not rebuilt.
/// </summary>
public sealed partial class FolderItem : ObservableObject
{
    public const string IgnoredLabel = "Ignored: no video";
    public const string NotMediaLabel = "Not a movie or show";

    private string _idleSummary = "";

    /// <param name="scanFailed">The folder's last scan threw (the status bar says so too).</param>
    /// <param name="scan">Where the folder's scan is. Null when none runs or waits.</param>
    public FolderItem(FolderRow row, bool scanFailed = false, FolderScan? scan = null)
    {
        Id = row.Id;
        Path = "";
        Name = "";
        Ignored = [];
        NotMedia = [];
        Fill(row, scanFailed);
        SetScan(scan);
    }

    /// <summary>
    /// Takes what the library says now. The row stays the same object, so the list keeps its controls and the
    /// button the viewer has focused is still there after the reload.
    /// </summary>
    internal void Refresh(FolderRow row, bool scanFailed, FolderScan? scan)
    {
        Fill(row, scanFailed);
        SetScan(scan);
        foreach (var name in Changeable) OnPropertyChanged(name);
    }

    private static readonly string[] Changeable =
    [
        nameof(Path), nameof(Name), nameof(IsEnabled), nameof(IsUnavailable), nameof(ToggleLabel),
        nameof(Ignored), nameof(HasIgnored), nameof(NotMedia), nameof(HasNotMedia),
    ];

    private void Fill(FolderRow row, bool scanFailed)
    {
        Path = row.Path;
        IsEnabled = row.Enabled;
        IsUnavailable = row.Unavailable;
        Name = NameOf(row.Path);
        Ignored = row.IgnoredFolders.Select(name => new IgnoredFolder(name, IgnoredLabel)).ToList();
        var notMedia = (row.NotMedia ?? []).Select(f => new NotMediaItem(f.FileId, f.RelPath, NotMediaLabel)).ToList();
        if (!NotMedia.SequenceEqual(notMedia)) NotMedia = notMedia;
        _idleSummary = row.Unavailable
            ? "Unavailable. Reconnect the drive, or locate the folder."
            : scanFailed ? "Scan failed. Press Rescan library to try again."
            : !row.Enabled ? "Disabled"
            : row.FileCount == 0 ? "No videos found"
            : CountTitles(row) ?? (row.FileCount == 1 ? "1 file" : $"{row.FileCount} files");
    }

    /// <summary>"3 shows, 12 movies": what the folder holds, not how many files. Null while none of its files has a title yet.</summary>
    private static string? CountTitles(FolderRow row)
    {
        var parts = new List<string>(2);
        if (row.ShowCount > 0) parts.Add(row.ShowCount == 1 ? "1 show" : $"{row.ShowCount} shows");
        if (row.MovieCount > 0) parts.Add(row.MovieCount == 1 ? "1 movie" : $"{row.MovieCount} movies");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    public int Id { get; }

    public string Path { get; private set; }

    /// <summary>The last part of the path, for the remove question.</summary>
    public string Name { get; private set; }

    public bool IsEnabled { get; private set; }

    public bool IsUnavailable { get; private set; }

    public string ToggleLabel => IsEnabled ? "Disable" : "Enable";

    /// <summary>
    /// The folder is being removed. Removing switches it off first and tells the library, so for a moment the row reads
    /// disabled. Enabling it then would start a scan just before the rows go.
    /// </summary>
    [ObservableProperty]
    public partial bool IsRemoving { get; set; }

    /// <summary>"Scanning… 120 of 810 files", "Waiting to scan", "No videos found", "3 shows, 12 movies"…</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    /// <summary>The scan state shown, or null when the row shows its counts.</summary>
    public FolderScan? Scan { get; private set; }

    /// <summary>A scan of this folder is running: a thin progress bar sits under the summary.</summary>
    [ObservableProperty]
    public partial bool IsScanning { get; private set; }

    /// <summary>The scan is still listing the folder, so how far it is can't be told yet.</summary>
    [ObservableProperty]
    public partial bool IsScanIndeterminate { get; private set; }

    /// <summary>0 to 100 while a scan with a known total runs.</summary>
    [ObservableProperty]
    public partial double ScanPercent { get; private set; }

    public IReadOnlyList<IgnoredFolder> Ignored { get; private set; }

    public bool HasIgnored => Ignored.Count > 0;

    /// <summary>The folder's files marked "not a movie or show", each with a Restore button.</summary>
    public IReadOnlyList<NotMediaItem> NotMedia { get; private set; }

    public bool HasNotMedia => NotMedia.Count > 0;

    /// <summary>Shows a scan that runs or waits, or (null) the folder's counts again.</summary>
    public void SetScan(FolderScan? scan)
    {
        // A folder switched off while still in line for a startup scan is skipped when its turn comes.
        if (!IsEnabled && scan?.State == FolderScanState.Waiting) scan = null;
        Scan = scan;
        Summary = scan switch
        {
            null => _idleSummary,
            { State: FolderScanState.Waiting } => "Waiting to scan",
            { Total: > 0 } => string.Create(CultureInfo.InvariantCulture, $"Scanning… {scan.Done} of {scan.Total} files"),
            _ => "Scanning…",
        };
        IsScanning = scan?.State == FolderScanState.Scanning;
        IsScanIndeterminate = IsScanning && scan!.Total <= 0;
        ScanPercent = IsScanning && !IsScanIndeterminate ? Math.Clamp(scan!.Done * 100.0 / scan.Total, 0, 100) : 0;
    }

    /// <summary>The last part of a path. A drive root has no name of its own, so it is the path.</summary>
    public static string NameOf(string path)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}

/// <summary>
/// Folders: the library folders with their state, and add, disable, remove and re-point. Locate… is always offered:
/// a library copied to a new drive is pointed there, which keeps what Remove and Add would lose. Each folder also
/// lists its files marked "not a movie or show", with a Restore that sends one back to identification. The folder
/// picker and the remove question are passed in so tests (and the real dialogs) can stand in for them. Commands
/// never throw: a refusal or a failure shows as <see cref="Message"/>.
/// </summary>
public sealed partial class FoldersViewModel : PageViewModel
{
    private readonly ILibrary _library;
    private readonly IFolderActions _actions;
    private readonly ActivityHub _hub;
    private readonly Func<Task<string?>> _pickFolder;
    private readonly Func<ConfirmPrompt, Task<bool>> _confirm;
    private readonly BackgroundQuery _query;

    public FoldersViewModel(
        ILibrary library,
        IFolderActions actions,
        ActivityHub hub,
        Func<Task<string?>> pickFolder,
        Func<ConfirmPrompt, Task<bool>> confirm)
        : base("Folders")
    {
        _library = library;
        _actions = actions;
        _hub = hub;
        _pickFolder = pickFolder;
        _confirm = confirm;
        _query = new BackgroundQuery(hub, "the folders");
        _ = new StatusFeed(hub, ApplyScans);
    }

    /// <summary>The rows. A reload keeps the row objects it can (<see cref="FolderItem.Refresh"/>), so focus on a row's button stays.</summary>
    public ObservableCollection<FolderItem> Folders { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Why the last action did nothing ("That folder is already in the library."). Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public bool ShowEmpty => IsLoaded && Folders.Count == 0;

    public override void Opened()
    {
        Message = null;
        _ = RefreshAsync();
    }

    public override Task RefreshAsync()
    {
        // Folders that are busy now may have their result recorded before the rows are read, or after.
        var busy = _hub.Current;
        return _query.RunAsync(_library.Folders, rows =>
        {
            var status = _hub.Current;
            var shown = Folders.ToDictionary(f => f.Id);
            var items = rows.Select(row =>
            {
                var failed = status.FailedScanIds.Contains(row.Id);
                var scan = status.ScanOf(row.Id) ?? HeldScan(row.Id, busy, shown);
                if (!shown.TryGetValue(row.Id, out var item)) return new FolderItem(row, failed, scan);

                item.Refresh(row, failed, scan);
                return item;
            }).ToList();
            CollectionSync.Sync(Folders, items);
            IsLoaded = true;
            OnPropertyChanged(nameof(ShowEmpty));
        });
    }

    // A folder that was busy when these rows were read and is idle now may come with counts from before its scan, and
    // for a folder just added that says "No videos found". Its row keeps the scan it showed. Recording the scan's
    // result tells the library it changed, and the reload that follows reads the new counts with the folder idle.
    private static FolderScan? HeldScan(int folderId, StatusSnapshot busy, Dictionary<int, FolderItem> shown) =>
        busy.ScanOf(folderId) is { } then ? shown.GetValueOrDefault(folderId)?.Scan ?? then : null;

    // UI thread, while scans run. A row whose scan just ended keeps showing it until the reload after the recorded
    // result brings its new counts: reloading here would read the library before that result is in.
    private void ApplyScans(StatusSnapshot status)
    {
        foreach (var item in Folders)
        {
            var scan = status.ScanOf(item.Id);
            if (scan is not null || item.Scan is null) item.SetScan(scan);
        }
    }

    [RelayCommand]
    private Task AddFolderAsync() => ActAsync(async () =>
    {
        var path = await _pickFolder();
        return path is null ? FolderOutcome.Done : await _actions.AddAsync(path);
    });

    [RelayCommand]
    private Task RemoveAsync(FolderItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        if (!await _confirm(RemovePrompt(item.Name))) return FolderOutcome.Done;

        item.IsRemoving = true;
        ToggleEnabledCommand.NotifyCanExecuteChanged();
        try
        {
            return await _actions.RemoveAsync(item.Id);
        }
        finally
        {
            item.IsRemoving = false;
            ToggleEnabledCommand.NotifyCanExecuteChanged();
        }
    });

    /// <summary>
    /// What goes with the folder's rows (FolderStore.Remove cascades): progress, matches and their rules, "not a movie
    /// or show" marks, what was set on single files, and the viewers' grants. A title's own name, hide, poster and
    /// collection are kept with the title and come back when the folder is added again.
    /// </summary>
    internal static ConfirmPrompt RemovePrompt(string name) => new(
        $"Remove \"{name}\" from the library?",
        "Deleted with it: watch progress, fixed matches, remembered picks, \"not a movie or show\" marks, " +
        "names and hides set on single files. Viewers lose access. " +
        "If the folder moved, use Locate… instead.",
        "Remove");

    [RelayCommand]
    private Task RestoreAsync(NotMediaItem? file) =>
        file is null ? Task.CompletedTask : ActAsync(() => _actions.RestoreFileAsync(file.FileId));

    [RelayCommand(CanExecute = nameof(CanToggleEnabled))]
    private Task ToggleEnabledAsync(FolderItem? item) =>
        item is null ? Task.CompletedTask : ActAsync(() => _actions.SetEnabledAsync(item.Id, !item.IsEnabled));

    private static bool CanToggleEnabled(FolderItem? item) => item is { IsRemoving: false };

    [RelayCommand]
    private Task RepointAsync(FolderItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        var path = await _pickFolder();
        return path is null ? FolderOutcome.Done : await _actions.RepointAsync(item.Id, path);
    });

    private async Task ActAsync(Func<Task<FolderOutcome>> action)
    {
        Message = null;
        try
        {
            Message = (await action()).Problem;
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, $"Folder action failed: {e.Message}", BackgroundQuery.FailureHint);
            Message = "Something went wrong. See the status panel.";
        }

        await RefreshAsync();
    }
}
