using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// One library folder as the Folders page shows it. The row comes from the library. The scan state comes from the hub
/// and changes in place while a scan runs (<see cref="SetScan"/>), so the row's progress bar is not rebuilt.
/// </summary>
public sealed partial class FolderItem : DiskPlace
{
    /// <summary>A longer list of ignored items starts folded.</summary>
    private const int OpenIgnored = 6;

    private readonly Action<FolderKindChoice, FolderContents>? _setType;
    private string _idleSummary = "";
    private bool? _ignoredOpen;

    /// <param name="scanFailed">The folder's last scan threw (the status bar says so too).</param>
    /// <param name="scan">Where the folder's scan is. Null when none runs or waits.</param>
    /// <param name="setType">Says what a folder in it, or it itself, holds. Null where that can't be changed.</param>
    /// <param name="hasOtherMedia">There is an Other media page for videos that are no movies or shows.</param>
    public FolderItem(FolderRow row, bool scanFailed = false, FolderScan? scan = null,
        Action<FolderKindChoice, FolderContents>? setType = null, bool hasOtherMedia = false)
    {
        Id = row.Id;
        Name = "";
        Ignored = [];
        Marked = [];
        _setType = setType;
        HasOtherMedia = hasOtherMedia;
        Type = setType is null ? null : new FolderKindChoice(row.Id, "", setType);
        Fill(row, scanFailed);
        SetScan(scan);
    }

    /// <summary>
    /// Takes what the library says now. The row stays the same object, so the list keeps its controls and the
    /// button the viewer has focused is still there after the reload.
    /// </summary>
    internal void Refresh(FolderRow row, bool scanFailed, FolderScan? scan, bool hasOtherMedia = false)
    {
        HasOtherMedia = hasOtherMedia;
        Fill(row, scanFailed);
        SetScan(scan);
        foreach (var name in Changeable) OnPropertyChanged(name);
    }

    private static readonly string[] Changeable =
    [
        nameof(Path), nameof(PathTip), nameof(ShortPath), nameof(Name), nameof(IsEnabled), nameof(IsUnavailable), nameof(ToggleLabel),
        nameof(Ignored), nameof(HasIgnored), nameof(IgnoredTitle), nameof(IgnoredReason), nameof(IsIgnoredOpen),
        nameof(Marked), nameof(HasMarked), nameof(ShowsType),
    ];

    private void Fill(FolderRow row, bool scanFailed)
    {
        Path = row.Path;
        IsEnabled = row.Enabled;
        IsUnavailable = row.Unavailable;
        Name = NameOf(row.Path);
        FillMarked(row);
        FillIgnored(row);
        _idleSummary = row.Unavailable
            ? "Unavailable. Reconnect the drive, or locate the folder."
            : scanFailed ? "Scan failed. Press Rescan library to try again."
            : !row.Enabled ? "Disabled"
            : Count(row);
    }

    private void FillMarked(FolderRow row)
    {
        Type?.Show(row.Contents, HasOtherMedia);
        ShowsType = Type is not null && (HasOtherMedia || row.Contents != FolderContents.Titles);
        if (_setType is null) return;

        var marks = (row.Marked ?? []).Where(m => m.RelPath.Length > 0).ToList();
        if (!Marked.Select(m => (m.Folder, m.Path)).SequenceEqual(marks.Select(m => (m, System.IO.Path.Combine(row.Path, m.RelPath)))))
        {
            var types = Marked.ToDictionary(m => m.Type.RelPath, m => m.Type, StringComparer.OrdinalIgnoreCase);
            Marked = marks.ConvertAll(m => new MarkedItem(m, row.Path, types.GetValueOrDefault(m.RelPath) ?? new FolderKindChoice(row.Id, m.RelPath, _setType)));
        }

        foreach (var item in Marked) item.Type.Show(item.Folder.Contents, HasOtherMedia);
    }

    // Marked files first: someone put them there, and there are few of them. What is listed already keeps its row, and an
    // unchanged list stays the same one, so the list keeps its place.
    private void FillIgnored(FolderRow row)
    {
        var shown = Ignored.Where(i => i.Path == System.IO.Path.Combine(row.Path, i.Entry.RelPath)).ToDictionary(i => i.Entry);
        // What is on the Other media page is not ignored.
        var aside = (row.NotMedia ?? []).Where(f => !(HasOtherMedia && f.IsOther)).ToList();
        // A camera's folder can hold thousands, which one line stands for.
        var camera = aside.Where(f => f.IsFromCamera).Select(f => f.FileId).ToList();
        if (camera.Count > 1) aside.RemoveAll(f => f.IsFromCamera);
        else camera.Clear();
        var marked = Marked.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = aside.Select(f => new IgnoredEntry(row.Id, f.RelPath, f.FileId))
            .Concat(row.IgnoredFolders.Where(name => !marked.Contains(name)).Select(name => new IgnoredEntry(row.Id, name)))
            .Select(entry => shown.GetValueOrDefault(entry) ?? new IgnoredItem(entry, row.Path))
            .ToList();
        if (camera.Count > 0)
        {
            var line = shown.GetValueOrDefault(IgnoredItem.CameraEntry(row.Id));
            items.Insert(0, line is not null && line.Files.SequenceEqual(camera) ? line : IgnoredItem.Camera(row.Id, row.Path, camera));
        }

        if (!Ignored.SequenceEqual(items)) Ignored = items;

        // The heading says why for the folders if there are any, else for the marked files, else for the extras.
        var extras = (row.NotMedia ?? []).Where(f => f.IsExtra).Select(f => f.FileId).ToHashSet();
        var hasFolders = items.Exists(i => i.IsFolder);
        var onlyExtras = !hasFolders && extras.Count == Ignored.Count;
        IgnoredReason = hasFolders ? "no video" : onlyExtras ? "trailers and extras" : "not a movie or show";
        foreach (var item in Ignored)
        {
            item.Explain(item.IsFolder ? null
                : item.Entry.FileId is not { } file ? hasFolders ? "Not a movie or show" : null
                : extras.Contains(file) ? onlyExtras ? null : "Extra"
                : hasFolders ? "Not a movie or show"
                : null);
        }
    }

    /// <summary>"3 shows, 12 movies, 40 other videos, 2 need review": what the folder holds, or how many files while none has a title yet.</summary>
    private string Count(FolderRow row)
    {
        var parts = new List<string>(4);
        if (row.ShowCount > 0) parts.Add(Plural.Of(row.ShowCount, "show"));
        if (row.MovieCount > 0) parts.Add(Plural.Of(row.MovieCount, "movie"));
        if (parts.Count == 0 && row.FileCount > 0) parts.Add(Plural.Of(row.FileCount, "file"));
        var marked = row.Marked ?? [];
        var others = marked.Where(m => m.Contents == FolderContents.Other).Sum(m => m.FileCount) + (row.NotMedia ?? []).Count(f => f.IsOther);
        if (HasOtherMedia && others > 0) parts.Add(parts.Count == 0 ? Plural.Of(others, "video") : Plural.Of(others, "other video"));
        if (row.WaitingCount > 0) parts.Add(MainWindowViewModel.ReviewLabel(row.WaitingCount));
        if (parts.Count > 0) return string.Join(", ", parts);

        return marked.Sum(m => m.FileCount) is > 0 and var ignored ? $"{Plural.Of(ignored, "video")} ignored" : "No videos found";
    }

    public int Id { get; }

    internal bool HasOtherMedia { get; private set; }

    /// <summary>What the folder holds, to change. Null where that can't be changed.</summary>
    public FolderKindChoice? Type { get; }

    /// <summary>There is a choice: an Other media page, or a mark to take back.</summary>
    public bool ShowsType { get; private set; }

    /// <summary>The folders in it that were marked as something else than movies and shows.</summary>
    public IReadOnlyList<MarkedItem> Marked { get; private set; }

    public bool HasMarked => Marked.Count > 0;

    public string ShortPath => Shorten(Path);

    /// <summary>The last part of the path: the row's heading.</summary>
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

    /// <summary>The folder's files marked "not a movie or show" and its extras, then its folders with no video.</summary>
    public IReadOnlyList<IgnoredItem> Ignored { get; private set; }

    public bool HasIgnored => Ignored.Count > 0;

    public string IgnoredTitle => $"Ignored ({Ignored.Count})";

    /// <summary>Why they are ignored, once for all of them. One that is there for another reason says so itself.</summary>
    public string IgnoredReason { get; private set; } = "";

    /// <summary>The ignored items are listed under their heading. Stays as chosen while the app runs.</summary>
    public bool IsIgnoredOpen => _ignoredOpen ?? Ignored.Count <= OpenIgnored;

    [RelayCommand]
    private void ToggleIgnored()
    {
        _ignoredOpen = !IsIgnoredOpen;
        OnPropertyChanged(nameof(IsIgnoredOpen));
    }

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
/// lists what it has that is ignored, to delete or move, or, for a file marked "not a movie or show", to add back. The
/// folder pickers, the questions and the clipboard are passed in so tests (and the real dialogs) can stand in for them.
/// Commands never throw: a refusal or a failure shows as <see cref="Message"/>.
/// </summary>
public sealed partial class FoldersViewModel : PageViewModel
{
    private readonly ILibrary _library;
    private readonly IFolderActions _actions;
    private readonly ActivityHub _hub;
    private readonly Func<Task<string?>> _pickFolder;
    private readonly Func<ConfirmPrompt, Task<bool>> _confirm;
    private readonly Func<string?, Task<string?>> _pickTarget;
    private readonly Func<string, Task> _copy;
    private readonly Func<TitleServices>? _titles;
    private readonly BackgroundQuery _query;
    private DiskPlace? _copied;

    /// <param name="pickTarget">Asks where to move something, starting in the given folder. Null uses <paramref name="pickFolder"/>.</param>
    /// <param name="copy">Puts a path on the clipboard.</param>
    /// <param name="titles">Where folders are marked as other than movies and shows, asked for once the page is used. Null offers no such thing.</param>
    public FoldersViewModel(
        ILibrary library,
        IFolderActions actions,
        ActivityHub hub,
        Func<Task<string?>> pickFolder,
        Func<ConfirmPrompt, Task<bool>> confirm,
        Func<string?, Task<string?>>? pickTarget = null,
        Func<string, Task>? copy = null,
        Func<TitleServices>? titles = null)
        : base("Folders")
    {
        _library = library;
        _actions = actions;
        _hub = hub;
        _pickFolder = pickFolder;
        _confirm = confirm;
        _pickTarget = pickTarget ?? (_ => pickFolder());
        _copy = copy ?? (_ => Task.CompletedTask);
        _titles = titles;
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

    /// <summary>An action is over and the rows show what it did.</summary>
    public event Action? Acted;

    public override void Opened()
    {
        Message = null;
        ShowCopied(null);
        _ = RefreshAsync();
    }

    public override Task RefreshAsync()
    {
        // Folders that are busy now may have their result recorded before the rows are read, or after.
        var busy = _hub.Current;
        var hasOtherMedia = _titles?.Invoke().HasOtherMedia == true;
        return _query.RunAsync(_library.Folders, rows =>
        {
            var status = _hub.Current;
            var shown = Folders.ToDictionary(f => f.Id);
            var items = rows.Select(row =>
            {
                var failed = status.FailedScanIds.Contains(row.Id);
                var scan = status.ScanOf(row.Id) ?? HeldScan(row.Id, busy, shown);
                if (!shown.TryGetValue(row.Id, out var item)) return new FolderItem(row, failed, scan, _titles is null ? null : SetType, hasOtherMedia);

                item.Refresh(row, failed, scan, hasOtherMedia);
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
        if (await _pickFolder() is not { } path) return FolderOutcome.Done;
        if (_titles?.Invoke() is not { HasOtherMedia: true } titles) return await _actions.AddAsync(path);

        return await titles.Dialogs.AskFolderKind(path) is { } contents ? await _actions.AddAsync(path, contents) : FolderOutcome.Done;
    });

    private void SetType(FolderKindChoice type, FolderContents contents) => _ = SetTypeAsync(type, contents);

    private async Task SetTypeAsync(FolderKindChoice type, FolderContents contents)
    {
        await ActAsync(async () =>
        {
            await AsideActions.SetFolderAsync(_titles!(), type.FolderId, type.RelPath, contents);
            return FolderOutcome.Done;
        });
        type.Reset();
    }

    [RelayCommand]
    private Task RemoveAsync(FolderItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        if (!await _confirm(RemovePrompt(item.Name, _library is IOwnerLibrary { ArchivesDeleted: true }))) return FolderOutcome.Done;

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
    /// What goes with the folder's rows: the place each file was left at, matches and their rules, "not a movie or show"
    /// marks, what was set on single files, and the viewers' grants. An archived title keeps its watch history, name,
    /// hide, poster and collections, and comes back with them when the folder is added again.
    /// </summary>
    /// <param name="archives">Titles left with no file are archived. Otherwise they are deleted.</param>
    internal static ConfirmPrompt RemovePrompt(string name, bool archives) => new(
        $"Remove \"{name}\" from the library?",
        (archives
            ? "Titles with no other files move to the Archive with their watch history. "
            : "Titles found nowhere else are deleted with their watch history. ") +
        "Also deleted: resume positions, fixed matches, remembered picks, \"not a movie or show\" marks, " +
        "names and hides set on single files. Viewers lose access. " +
        "If the folder moved, use Locate… instead.",
        "Remove");

    [RelayCommand]
    private Task AddBackAsync(IgnoredItem? item) =>
        item is not { CanAddBack: true } ? Task.CompletedTask : ActAsync(() => _actions.RestoreFilesAsync(item.Files));

    [RelayCommand]
    private Task DeleteIgnoredAsync(IgnoredItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        var look = await _actions.LookAtIgnoredAsync(item.Entry);
        if (look.Preview is not { } preview) return new FolderOutcome(look.Problem);
        if (!await _confirm(DeletePrompt(item.Name, preview))) return FolderOutcome.Done;

        return await BusyAsync(item, "Deleting…", () => _actions.DeleteIgnoredAsync(preview));
    });

    internal static ConfirmPrompt DeletePrompt(string name, IgnoredPreview preview) => new(
        $"Delete \"{name}\"?",
        preview.FileCount == 0
            ? "The empty folder goes to the Recycle Bin."
            : $"{Plural.Of(preview.FileCount, "file")} ({MediaInfoViewModel.FormatSize(preview.Size)}) " +
              $"{(preview.FileCount == 1 ? "goes" : "go")} to the Recycle Bin.",
        "Delete");

    [RelayCommand]
    private Task MoveIgnoredAsync(IgnoredItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        var startIn = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.Path));
        var target = await _pickTarget(startIn);
        return target is null
            ? FolderOutcome.Done
            : await BusyAsync(item, "Moving…", () => _actions.MoveIgnoredAsync(item.Entry, target));
    });

    private static async Task<FolderOutcome> BusyAsync(IgnoredItem item, string doing, Func<Task<FolderOutcome>> work)
    {
        item.SetBusy(doing);
        try
        {
            return await work();
        }
        finally
        {
            item.SetBusy(null);
        }
    }

    [RelayCommand]
    private async Task CopyPathAsync(DiskPlace? place)
    {
        if (place is null) return;

        await _copy(place.Path);
        ShowCopied(place);
    }

    // One row at a time says "Copied": the one whose path the clipboard has.
    private void ShowCopied(DiskPlace? place)
    {
        if (_copied is not null) _copied.IsCopied = false;
        _copied = place;
        if (place is not null) place.IsCopied = true;
    }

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
        Acted?.Invoke();
    }
}
