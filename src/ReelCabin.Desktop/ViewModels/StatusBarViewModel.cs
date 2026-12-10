using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The always-visible bottom strip. Each property is one segment. A null segment is hidden. Hub changes arrive on
/// the UI thread through a <see cref="StatusFeed"/>, which applies the latest snapshot even when two threads'
/// events arrive out of order.
/// </summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    private readonly List<ActivityEntry> _unseenProblems = [];
    private string? _connectionLine;
    private string? _updateUrl;
    private readonly ActivityHub _hub;
    private readonly Action<string>? _openUrl;
    private readonly TimeProvider _time;

    /// <param name="hub">What the strip shows.</param>
    /// <param name="openUrl">Opens a release's page, or null where nothing can.</param>
    /// <param name="time">The clock a pause's end is shown by. The system's when null.</param>
    public StatusBarViewModel(ActivityHub hub, Action<string>? openUrl = null, TimeProvider? time = null)
    {
        _hub = hub;
        _openUrl = openUrl;
        _time = time ?? TimeProvider.System;
        Apply(hub.Current);
        _ = new StatusFeed(hub, Apply);
        hub.EntryLogged += OnEntryLogged;
        hub.EntryReplaced += (_, entry) => OnKeyChanged(entry);
        hub.EntryResolved += OnKeyChanged;
    }

    /// <summary>Raised when the user clicks the TMDB key segment.</summary>
    public event Action? SettingsRequested;

    /// <summary>Raised when the user clicks the sharing segment.</summary>
    public event Action? SharingRequested;

    /// <summary>"Scanning Supernatural, 12 of 44", "Up to date", or null while only identification runs.</summary>
    [ObservableProperty]
    public partial string? Progress { get; private set; }

    /// <summary>"Identifying 37", "Identification paused until 14:32" while the queue waits, or null when nothing waits.</summary>
    [ObservableProperty]
    public partial string? Identifying { get; private set; }

    /// <summary>While identification is paused: why, and how many wait. "TMDB request limit reached. 37 left to identify."</summary>
    [ObservableProperty]
    public partial string? IdentifyingDetail { get; private set; }

    /// <summary>A scan or identification is running: the strip draws a progress bar and the accent colour.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>The scan's total is not known yet, or only identification runs (it has no total).</summary>
    [ObservableProperty]
    public partial bool IsBusyIndeterminate { get; private set; }

    /// <summary>How far the scan is, 0 to 100, when <see cref="IsBusyIndeterminate"/> is false.</summary>
    [ObservableProperty]
    public partial double BusyPercent { get; private set; }

    [ObservableProperty]
    public partial string Connection { get; private set; } = "";

    /// <summary>"No TMDB or OMDb key" or "TMDB key rejected", else "OMDb key rejected". Null when the keys work.</summary>
    [ObservableProperty]
    public partial string? KeyProblem { get; private set; }

    /// <summary>"Folder unavailable: Torrent Downloads". Null when every folder can be read.</summary>
    [ObservableProperty]
    public partial string? UnavailableFolders { get; private set; }

    /// <summary>"Can't open the library" when the database could not be opened.</summary>
    [ObservableProperty]
    public partial string? LibraryProblem { get; private set; }

    /// <summary>What to do about <see cref="LibraryProblem"/>; Home shows it.</summary>
    [ObservableProperty]
    public partial string? LibraryErrorHint { get; private set; }

    /// <summary>"Scan failed: Movies" until a scan of that folder works again.</summary>
    [ObservableProperty]
    public partial string? FailedScans { get; private set; }

    /// <summary>
    /// Warnings and errors logged since the activity panel was last open: the latest message, or "3 problems".
    /// Null when there is nothing unseen. Clicking the strip opens the panel, which clears it.
    /// </summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>The activity panel is open (set by the shell): problems logged meanwhile are seen as they arrive.</summary>
    [ObservableProperty]
    public partial bool IsActivityOpen { get; set; }

    /// <summary>The player's name while a file plays.</summary>
    [ObservableProperty]
    public partial string? Player { get; private set; }

    /// <summary>"New version 0.3.0" while a newer release is known.</summary>
    [ObservableProperty]
    public partial string? UpdateNotice { get; private set; }

    /// <summary>"Sharing: 2 watching" while sharing is on.</summary>
    [ObservableProperty]
    public partial string? Sharing { get; private set; }

    /// <summary>A viewer's line about the server, which takes the place of "Online" and of a scan's "Up to date".</summary>
    public void ShowConnection(string line)
    {
        _connectionLine = line;
        Connection = line;
        Progress = null;
    }

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke();

    [RelayCommand]
    private void OpenSharing() => SharingRequested?.Invoke();

    [RelayCommand]
    private void OpenUpdate()
    {
        if (_updateUrl is not { } url) return;

        try
        {
            _openUrl?.Invoke(url);
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Warning, $"Couldn't open the browser: {e.Message}", $"Open {url} yourself.");
        }
    }

    partial void OnIsActivityOpenChanged(bool value)
    {
        if (!value) return;
        _unseenProblems.Clear();
        ShowProblems();
    }

    // Raised on the logging thread. Counted on the UI thread, where IsActivityOpen lives.
    private void OnEntryLogged(ActivityEntry entry)
    {
        if (entry.Level == ActivityLevel.Info) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (IsActivityOpen) return;

            if (entry.Key is { } key)
            {
                SyncUnseen(key, isNew: true);
                return;
            }

            _unseenProblems.Add(entry);
            if (_unseenProblems.Count > ActivityHub.MaxEntries) _unseenProblems.RemoveAt(0);
            ShowProblems();
        });
    }

    // New text for a problem already seen is no new problem. One still unseen shows the new text.
    private void OnKeyChanged(ActivityEntry entry) => Dispatcher.UIThread.Post(() =>
    {
        if (entry.Key is { } key) SyncUnseen(key, isNew: false);
    });

    // Counts a keyed problem as the hub has it now: its events can arrive in either order (see ActivityPanelViewModel).
    private void SyncUnseen(string key, bool isNew)
    {
        var current = _hub.Find(key) is { Level: not ActivityLevel.Info } problem ? problem : null;
        var at = _unseenProblems.FindIndex(e => e.Key == key);
        if (current is null)
        {
            if (at >= 0) _unseenProblems.RemoveAt(at);
        }
        else if (at >= 0)
        {
            _unseenProblems[at] = current;
        }
        else if (isNew)
        {
            _unseenProblems.Add(current);
            if (_unseenProblems.Count > ActivityHub.MaxEntries) _unseenProblems.RemoveAt(0);
        }

        ShowProblems();
    }

    private void ShowProblems() => Problem = _unseenProblems.Count switch
    {
        0 => null,
        1 => _unseenProblems[0].Message,
        _ => string.Create(CultureInfo.InvariantCulture, $"{_unseenProblems.Count} problems"),
    };

    private void Apply(StatusSnapshot s)
    {
        // A queue that waits (for the request limit, a key, the connection) is not work in progress.
        var paused = s.PendingIdentification > 0 ? s.IdentificationPause : null;
        IsBusy = s.IsScanning || (s.PendingIdentification > 0 && paused is null);
        IsBusyIndeterminate = IsBusy && !(s.IsScanning && s.ScanTotal > 0); // never animating while hidden
        BusyPercent = IsBusyIndeterminate ? 0 : Math.Clamp(s.ScanDone * 100.0 / s.ScanTotal, 0, 100);
        Progress = s switch
        {
            { ScanFolder: { } folder, ScanTotal: > 0 } => string.Create(CultureInfo.InvariantCulture,
                $"Scanning {folder}, {s.ScanDone} of {s.ScanTotal}"),
            { ScanFolder: { } folder } => $"Scanning {folder}",
            // "Up to date" would be wrong next to any of these.
            { PendingIdentification: > 0 } or { LibraryError: not null } or { FailedScans.Count: > 0 } => null,
            _ when _connectionLine is not null => null,
            _ => "Up to date",
        };
        LibraryProblem = s.LibraryError is null ? null : "Can't open the library";
        LibraryErrorHint = s.LibraryError;
        FailedScans = s.FailedScans.Count switch
        {
            0 => null,
            1 => $"Scan failed: {s.FailedScans[0]}",
            _ => $"Scans failed: {string.Join(", ", s.FailedScans)}",
        };
        Identifying = s.PendingIdentification == 0 ? null
            : paused is null ? string.Create(CultureInfo.InvariantCulture, $"Identifying {s.PendingIdentification}")
            : LibraryBusy.Paused(paused, _time);
        IdentifyingDetail = paused is null
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{ProblemText.Title(paused)}. {s.PendingIdentification} left to identify.");
        Connection = _connectionLine ?? (s.Online ? "Online" : "Offline");
        KeyProblem = s.KeyState switch
        {
            KeyState.Missing => "No TMDB or OMDb key",
            KeyState.Rejected => "TMDB key rejected",
            _ => s.RatingsKeyState switch
            {
                KeyState.Missing => "OMDb key missing",
                KeyState.Rejected => "OMDb key rejected",
                _ => null,
            },
        };
        UnavailableFolders = s.UnavailableFolders.Count switch
        {
            0 => null,
            1 => $"Folder unavailable: {s.UnavailableFolders[0]}",
            _ => $"Folders unavailable: {string.Join(", ", s.UnavailableFolders)}",
        };
        Player = s.PlayerName;
        Sharing = s.Sharing;
        _updateUrl = s.Update?.Url;
        UpdateNotice = s.Update is { } update ? $"New version {update.Version}" : null;
    }
}
