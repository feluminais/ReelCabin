using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The film over the whole window with the least a player needs: play and pause, a seek bar, full screen and a way back. While the
/// controls are hidden it listens to nothing and redraws nothing.
/// </summary>
public partial class PlayerView : UserControl
{
    private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DragSeekInterval = TimeSpan.FromMilliseconds(100);
    private static readonly Cursor NoCursor = new(StandardCursorType.None);
    private static readonly StreamGeometry PauseIcon = StreamGeometry.Parse("M7.5 5.5 V14.5 M12.5 5.5 V14.5");

    private readonly DispatcherTimer _hide = new() { Interval = HideAfter };
    private readonly Action _update;
    private BuiltInPlayer? _player;
    private WindowState _before;
    private Point? _pointer;
    private bool _listens;
    private bool _updating;
    private bool _dragging;
    private long _soughtAt;
    private int _updateWaits;

    public PlayerView()
    {
        InitializeComponent();
        _update = UpdateNow;
        _hide.Tick += (_, _) => ShowControls(false);
        Seek.ValueChanged += OnSeek;
        Seek.AddHandler(PointerPressedEvent, (_, _) => _dragging = true, RoutingStrategies.Tunnel);
        Seek.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        Seek.AddHandler(PointerReleasedEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The viewer wants the library back.</summary>
    public event Action? CloseRequested;

    /// <summary>The film's picture. Null shows black.</summary>
    public FilmPicture? Picture
    {
        get => Surface.Picture;
        set => Surface.Picture = value;
    }

    /// <summary>Follows a player that opens its film. Full screen stays from one film to the next.</summary>
    public void Show(BuiltInPlayer player)
    {
        Unfollow();
        Picture = null;
        _player = player;
        player.Changed += OnChanged;
        ShowControls(true);
        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>The film is over, and the window is what it was before.</summary>
    public void Hide()
    {
        Unfollow();
        Picture = null;
        if (Window is { WindowState: WindowState.FullScreen } window) window.WindowState = _before;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        // The controls coming and going under a still pointer count as moves too.
        var at = e.GetPosition(this);
        if (at == _pointer) return;
        _pointer = at;
        ShowControls(true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Space:
                PlayOrPause();
                break;
            case Key.F:
                ToggleFullScreen();
                break;
            case Key.Escape when Window is { WindowState: WindowState.FullScreen }:
                ToggleFullScreen();
                break;
            case Key.Escape:
                CloseRequested?.Invoke();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    private void Unfollow()
    {
        _hide.Stop();
        if (_player is not { } player) return;
        player.Changed -= OnChanged;
        player.Moved -= OnChanged;
        _player = null;
    }

    private void OnBack(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnPlay(object? sender, RoutedEventArgs e) => PlayOrPause();

    private void OnFullScreen(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void OnPicturePressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2 && e.Properties.IsLeftButtonPressed) ToggleFullScreen();
    }

    private void PlayOrPause()
    {
        if (_player is not { } player) return;
        if (player.State.Playing) player.Pause();
        else player.Play();
        ShowControls(true);
    }

    private void ToggleFullScreen()
    {
        if (Window is not { } window) return;
        if (window.WindowState == WindowState.FullScreen)
        {
            window.WindowState = _before;
            return;
        }

        _before = window.WindowState;
        window.WindowState = WindowState.FullScreen;
    }

    private void ShowControls(bool show)
    {
        if (_player is not { } player) return;

        // They stay while the film is paused or moved, and while the pointer is on them.
        show |= !player.State.Playing || _dragging || Bottom.IsPointerOver;
        _hide.Stop();
        if (show) _hide.Start();
        if (show == Overlay.IsVisible && show == _listens) return;

        player.Moved -= OnChanged;
        _listens = show;
        if (show) player.Moved += OnChanged;
        Overlay.IsVisible = show;
        Cursor = show ? Cursor.Default : NoCursor;
        player.CoverBottom(show && Bounds.Height > 0 ? Bottom.Bounds.Height / Bounds.Height : 0);
        if (show) UpdateNow();
    }

    // On any thread. One update waits at a time, however often the player tells of a change.
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _updateWaits, 1) == 0) Dispatcher.UIThread.Post(_update, DispatcherPriority.Background);
    }

    private void UpdateNow()
    {
        Volatile.Write(ref _updateWaits, 0);
        if (_player is not { } player) return;
        var state = player.State;
        var plays = state.Playing;
        if (!plays && !Overlay.IsVisible) ShowControls(true);
        if (!Overlay.IsVisible) return;

        PlayGlyph.Data = plays ? PauseIcon : (Geometry?)this.FindResource("IconPlay");
        ToolTip.SetTip(PlayButton, plays ? "Pause" : "Play");
        AutomationProperties.SetName(PlayButton, plays ? "Pause" : "Play");
        _updating = true;
        Seek.Maximum = Math.Max(1, state.Duration.TotalSeconds);
        if (!_dragging) Seek.Value = player.Position.TotalSeconds;
        _updating = false;
        Time.Text = $"{TimeText.Format(player.Position.TotalSeconds)} / {TimeText.Format(state.Duration.TotalSeconds)}";
    }

    private void OnSeek(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updating || _player is not { } player) return;
        if (!_dragging)
        {
            player.Seek(TimeSpan.FromSeconds(e.NewValue));
            return;
        }

        // The picture of a file on this PC follows the knob, at full pictures. It stands exactly where the knob is let go.
        if (player.File.StartsWith("http", StringComparison.Ordinal) || Stopwatch.GetElapsedTime(_soughtAt) < DragSeekInterval) return;
        _soughtAt = Stopwatch.GetTimestamp();
        player.Seek(TimeSpan.FromSeconds(e.NewValue), exact: false);
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        _player?.Seek(TimeSpan.FromSeconds(Seek.Value));
    }
}
