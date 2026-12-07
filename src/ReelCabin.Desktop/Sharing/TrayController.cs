using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Sharing;

/// <summary>Something that shows the tray icon while it applies, and can ask before quitting.</summary>
public interface ITrayReason
{
    /// <summary>Raised on any thread when any of the rest changes.</summary>
    event Action? Changed;

    bool Applies { get; }

    /// <summary>The line this reason adds to the tray tooltip.</summary>
    string Status { get; }

    /// <summary>What to ask before quitting, or null when quitting costs nobody anything.</summary>
    string? QuitQuestion { get; }

    /// <summary>
    /// When this was the last reason and the window is in the tray, the window comes back: there is something to tell.
    /// Read as the reason ends.
    /// </summary>
    bool ShowsWhenOver { get; }
}

/// <summary>The user's choice when closing the window while a tray reason is active.</summary>
public enum QuitAction
{
    Cancel,
    Quit,
    HideToTray,
}

/// <summary>While sharing is on, the tray says so, and closing asks whether to quit or hide to the tray.</summary>
public sealed class SharingTrayReason(SharingController sharing) : ITrayReason
{
    public event Action? Changed
    {
        add => sharing.Changed += value;
        remove => sharing.Changed -= value;
    }

    public bool Applies => sharing.Status == SharingStatus.On;

    public string Status => sharing.Summary ?? "";

    public string? QuitQuestion => sharing.Watching switch
    {
        0 => "Sharing is on. Quit and stop sharing?",
        1 => "Quit and stop 1 stream?",
        var watching => string.Create(CultureInfo.InvariantCulture, $"Quit and stop {watching} streams?"),
    };

    public bool ShowsWhenOver => false;
}

public sealed class PartyTrayReason : ITrayReason
{
    private readonly PartyBarViewModel _party;

    public PartyTrayReason(PartyBarViewModel party)
    {
        _party = party;
        party.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PartyBarViewModel.IsVisible))
                Changed?.Invoke();
        };
    }

    public event Action? Changed;
    public bool Applies => _party.IsVisible;
    public string Status => "Watch Together";
    public string? QuitQuestion => null;
    public bool ShowsWhenOver => false;
}

/// <summary>
/// A viewer's stream runs through the app, so the tray says what plays. When the player goes while the window is in
/// the tray and the viewer still needs telling something, the window is how.
/// </summary>
public sealed class PlaybackTrayReason : ITrayReason
{
    private readonly ActivityHub _hub;
    private readonly PlaybackService _playback;

    public PlaybackTrayReason(ActivityHub hub, PlaybackService playback)
    {
        _hub = hub;
        _playback = playback;
        hub.StatusChanged += _ => Changed?.Invoke();
    }

    public event Action? Changed;

    public bool Applies => _hub.Current.PlayerName is not null;

    public string Status => $"Playing in {_hub.Current.PlayerName}";

    public string? QuitQuestion => null;

    public bool ShowsWhenOver => _playback.EndedWithNews;
}

/// <summary>
/// The tray icon and the window's way there. Closing the window quits, asking first whatever the reasons need asked;
/// <see cref="HideToTray"/> is the way into the tray. The icon shows while the window is in the tray or a reason
/// applies. A start in the tray with no reason once settled brings the window up, since nothing would explain the icon.
/// </summary>
public sealed class TrayController
{
    private readonly Window _window;
    private readonly IReadOnlyList<ITrayReason> _reasons;
    private readonly Func<string, Task<bool>> _confirmQuit;
    private readonly Func<string, Task<QuitAction>>? _askOnClose;
    private IReadOnlyList<ITrayReason> _heldBy = [];
    private bool _settling;
    private bool _inTray;
    private bool _quitting;
    private bool _asking;
    private bool _closed;

    /// <param name="window">The main window.</param>
    /// <param name="reasons">What keeps the tray icon up and can ask before quitting.</param>
    /// <param name="confirmQuit">Asks a reason's question when quitting from the tray; true to go ahead.</param>
    /// <param name="openParty">Brings up the Watch Together window from the tray menu, when available.</param>
    /// <param name="askOnClose">Asks when closing the window, offering Quit, Hide to tray, or Cancel.</param>
    public TrayController(
        Window window,
        IEnumerable<ITrayReason> reasons,
        Func<string, Task<bool>> confirmQuit,
        Action? openParty = null,
        Func<string, Task<QuitAction>>? askOnClose = null)
    {
        _window = window;
        _reasons = [.. reasons];
        _confirmQuit = confirmQuit;
        _askOnClose = askOnClose;

        var open = new NativeMenuItem("Open");
        open.Click += (_, _) => ShowWindow();
        var menu = new NativeMenu { open };
        if (openParty is not null)
        {
            var party = new NativeMenuItem("Watch Together");
            party.Click += (_, _) => openParty();
            menu.Add(party);
        }
        var quit = new NativeMenuItem("Quit");
        quit.Click += OnQuitClicked;
        menu.Add(quit);
        Icon = new TrayIcon
        {
            Icon = AppIcons.Current(),
            IsVisible = false,
            Menu = menu,
        };
        Icon.Clicked += (_, _) => ShowWindow();
        if (Application.Current is { } app) app.ActualThemeVariantChanged += (_, _) => Icon.Icon = AppIcons.Current();

        _window.Closed += (_, _) => _closed = true;
        foreach (var reason in _reasons) reason.Changed += () => Dispatcher.UIThread.Post(Sync);
    }

    /// <summary>The icon; the application lists it in <see cref="TrayIcon.IconsProperty"/>.</summary>
    public TrayIcon Icon { get; }

    /// <summary>
    /// For a start that keeps the window closed. <paramref name="settled"/> finishes once any reason due at startup has
    /// had its chance, and only then does the absence of one bring the window up.
    /// </summary>
    public async Task StartHiddenAsync(Task settled)
    {
        _settling = true;
        await settled;
        _settling = false;
        _inTray = !_window.IsVisible && _reasons.Any(reason => reason.Applies);
        Sync();
    }

    /// <summary>Hides the window, leaving the app running behind the tray icon.</summary>
    public void HideToTray()
    {
        _inTray = true;
        _window.Hide();
        Sync();
    }

    /// <summary>During a room, the main window's close button leaves the room window and playback running.</summary>
    public bool HideForRoom(WindowClosingEventArgs e, bool inRoom)
    {
        if (!inRoom || _quitting || e.CloseReason != WindowCloseReason.WindowClosing)
            return false;

        e.Cancel = true;
        HideToTray();
        return true;
    }

    /// <summary>
    /// Call from the window's Closing, before anything else about closing. When a reason has a question, the close
    /// waits for the answer, which <see cref="QuitAsync"/> asks.
    /// </summary>
    /// <returns>True when the close was put off for a question.</returns>
    public bool AsksFirst(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_quitting || e.CloseReason != WindowCloseReason.WindowClosing || !Questions().Any()) return false;

        e.Cancel = true;
        Dispatcher.UIThread.Post(() => OnWindowCloseAsked());
        return true;
    }

    /// <summary>Does nothing once the window has closed, since a second start can ask during exit.</summary>
    public void ShowWindow()
    {
        if (_closed) return;

        _inTray = false;
        if (!_window.IsVisible) _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        Sync();
    }

    /// <summary>Asks whatever the reasons need asked, then closes the window for real. Saying no changes nothing.</summary>
    public async Task QuitAsync()
    {
        // The tray menu still works behind an open dialog. A second question would stack on the first, and a second
        // close would pull the window out from under the player prompt.
        if (_asking || _quitting) return;

        _asking = true;
        try
        {
            foreach (var question in Questions().ToList())
            {
                if (!_window.IsVisible) ShowWindow(); // a dialog can't open over a hidden window
                if (!await _confirmQuit(question)) return;
            }
        }
        finally
        {
            _asking = false;
        }

        _quitting = true;
        _window.Close();
    }

    /// <summary>Asks whatever the reasons need asked when closing the window, allowing Hide to tray, Quit, or Cancel.</summary>
    public async Task ClosePromptAsync()
    {
        if (_asking || _quitting) return;
        if (_askOnClose is null)
        {
            await QuitAsync();
            return;
        }

        _asking = true;
        try
        {
            foreach (var question in Questions().ToList())
            {
                if (!_window.IsVisible) ShowWindow();
                var action = await _askOnClose(question);
                if (action == QuitAction.HideToTray)
                {
                    HideToTray();
                    return;
                }
                if (action != QuitAction.Quit) return;
            }
        }
        finally
        {
            _asking = false;
        }

        _quitting = true;
        _window.Close();
    }

    private async void OnWindowCloseAsked()
    {
        try
        {
            await ClosePromptAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Close prompt failed: {ex}");
        }
    }

    private IEnumerable<string> Questions() =>
        _reasons.Where(reason => reason.Applies).Select(reason => reason.QuitQuestion).OfType<string>();

    private async void OnQuitClicked(object? sender, EventArgs e)
    {
        try
        {
            await QuitAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Quit failed: {ex}");
        }
    }

    private void Sync()
    {
        // Sharing stops as the app exits, and a closed window can't be shown again.
        if (_closed) return;

        var holding = _reasons.Where(reason => reason.Applies).ToList();
        Icon.IsVisible = holding.Count > 0 || _inTray;
        Icon.ToolTipText = holding.Count > 0 ? string.Join('\n', holding.Select(reason => reason.Status)) : "ReelCabin";
        if (holding.Count > 0)
        {
            _heldBy = holding;
            return;
        }

        var ended = _heldBy;
        _heldBy = [];
        if (_settling || _window.IsVisible) return;

        if (!_inTray || ended.Any(reason => reason.ShowsWhenOver)) ShowWindow();
    }
}
