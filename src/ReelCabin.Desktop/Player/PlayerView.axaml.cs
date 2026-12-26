using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The film over the whole window, and the controls on it. While they are hidden it listens to nothing that comes with every
/// frame, redraws nothing and has no timer running. What each control does is in <see cref="PlayerModel"/>.
/// </summary>
public partial class PlayerView : UserControl
{
    // From the bottom edge to the top of the seek bar, and how far above that the subtitles stay.
    private const double BottomHeight = 74;
    private const double SubtitleGap = 32;

    private static readonly TimeSpan DragSeekEvery = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan UsualLength = TimeSpan.FromMinutes(90);

    /// <summary>How much larger than at 100% the controls are, from the UI size setting and the window's width.</summary>
    public static readonly StyledProperty<double> UiScaleProperty = AvaloniaProperty.Register<PlayerView, double>("UiScale", 1);

    private readonly Action _updateTime;
    private PlayerModel? _model;
    private UiTimer _minute = null!;
    private BuiltInPlayer? _followed;
    private WindowState _before;
    private int _timeWaits;
    private bool _isOn;
    private double _dragS;
    private long _soughtAt;
    private IReadOnlyList<FilmMark>? _marks;

    public PlayerView()
    {
        InitializeComponent();
        _updateTime = UpdateTime;
        DataTemplates.Add(Tips.Template);
        Tips.Name(BackButton, "Back", "Esc");
        Tips.Name(NextButton, "Next episode", "Shift+N");
        Tips.Name(TracksButton, "Audio and subtitles", "A");
        Tips.Name(EpisodesButton, "Episodes", "E");
        Tips.Name(MiniButton, "Mini player", "I");
        Tips.Name(ChatButton, "Chat", "C");
        Tips.Name(MoreButton, "More", "Right-click");
        Tips.Name(TrayButton, "Close to tray");
        Tips.Name(MinimiseButton, "Minimise");
        Tips.Name(CloseButton, "Close");
        Tips.Show(ChapterButton, new TipText("Chapters"));
        Tips.Name(SpeedButton, "Speed", "[ ]");
        Tips.Name(QualityButton, "Quality", "Q");

        Seek.MayDrag = () => _model is { IsOpen: true, CanSteer: true };
        Seek.Refused += () => _model?.SeekTo(_model.Position); // says why not
        Seek.PointedAt += PointAt;
        Seek.DragStarted += at => { ClosePanel(); DragTo(at); };
        Seek.Dragged += DragTo;
        Seek.DragEnded += EndDrag;
        Seek.Stepped += (steps, byWheel) =>
        {
            if (byWheel) _model?.SeekTo(_model.Position + TimeSpan.FromSeconds(5 * steps));
            else _model?.SkipBy(steps);
        };
        Seek.Spoken = () => _model is { } m ? $"{FilmTime.Text(m.Position, m.Duration)} of {FilmTime.Text(m.Duration, m.Duration)}" : "";

        VolumeSlider.DragStarted += SetVolume;
        VolumeSlider.Dragged += SetVolume;
        VolumeSlider.DragEnded += SetVolume;
        VolumeSlider.Stepped += (steps, _) => _model?.StepVolume(steps);
        VolumeSlider.Spoken = () => string.Create(CultureInfo.InvariantCulture, $"{_model?.Volume}%");

        ListenToPointer();
        Row.DroppedChanged += FollowDropped;
        Bind(UiScaleProperty, this.GetResourceObservable("UiScale", value => value is double ? value : 1.0));
        ActualThemeVariantChanged += (_, _) => FollowTheme();
        FollowTheme();
    }

    /// <summary>The viewer wants the library back.</summary>
    public event Action? CloseRequested;

    /// <summary>The film goes on in a small window.</summary>
    public event Action? MiniRequested;

    /// <summary>The window's "Close to tray" was pressed in the player.</summary>
    public event Action? ToTrayRequested;

    /// <summary>The film's picture. Null shows black.</summary>
    public FilmPicture? Picture
    {
        get => Surface.Picture;
        set => Surface.Picture = value;
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    private bool IsFullScreen => Window is { WindowState: WindowState.FullScreen };

    /// <summary>Gives the view what it shows. Once, before the first film.</summary>
    public void Attach(PlayerModel model)
    {
        _model = model;
        var time = model.Parts.Time;
        _minute = new UiTimer(time, UpdateEnds);
        ListenToTime(time);
        Busy.Attach(model, Heard);
        ListenToRoom(model);
        model.Changed += Update;
        model.Told += Tell;
    }

    /// <summary>A film opens, or went on to another one. Full screen stays.</summary>
    public void Show()
    {
        Picture = null;
        _marks = null;
        DropPreviews();
        TakeOver();
    }

    /// <summary>The film comes back from the small window.</summary>
    public void Show(FilmPicture? picture)
    {
        Picture = picture;
        TakeOver();
    }

    private void TakeOver()
    {
        _isOn = true;
        _overControl = false;
        FollowSize();
        SnapControls();
        Update();
        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>The window shows the library again, and is what it was before the film.</summary>
    public void Hide()
    {
        _isOn = false;
        Picture = null;
        StopShowing();
        DropPreviews();
        if (Window is { WindowState: WindowState.FullScreen } window) window.WindowState = _before;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UiScaleProperty) FollowSize();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        FollowSize();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Window is { } window) window.PropertyChanged += OnWindowChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (e.RootVisual is Window window) window.PropertyChanged -= OnWindowChanged;
    }

    private double UiScale => GetValue(UiScaleProperty);

    // The strip lines up with the window's own buttons, which don't grow. In full screen they are gone.
    private void FollowSize()
    {
        Resize(Scaled, UiScale);
        Resize(StripScaled, IsFullScreen ? UiScale : 1);
        PlaceChat();
        CoverSubtitles();

        static void Resize(LayoutTransformControl control, double scale)
        {
            if ((control.LayoutTransform as ScaleTransform)?.ScaleX != scale) control.LayoutTransform = new ScaleTransform(scale, scale);
        }
    }

    private void FollowTheme() => DarkScope.RequestedThemeVariant = Appearance.OverFilm(ActualThemeVariant);

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Avalonia.Controls.Window.WindowStateProperty) return;
        FollowSize();
        UpdateWindow();
    }

    /// <summary>Everything but the time, after something changed. With the controls hidden, only what shows without them.</summary>
    private void Update()
    {
        if (!_isOn || _model is not { } model) return;
        Follow(model.Player);
        UpdateCentre();
        UpdateChat();
        UpdateNews();
        UpdateShowing();
        UpdateCard();
        if (_controls == Controls.Hidden) return;

        UpdateWindow();
        UpdateRow(model);
        UpdateTime();
        UpdateEnds();
        _panel?.Refresh();
    }

    private void UpdateRow(PlayerModel model)
    {
        var state = model.State;
        var ready = model.IsOpen;
        var locked = model.IsLocked;
        var lockedTip = locked ? new TipText(model.LockedText) : null;

        PlayGlyph.Icon = state.Ended ? FilmIcon.Replay : state.Playing ? FilmIcon.Pause : FilmIcon.Play;
        Tips.Name(PlayButton, state.Ended ? "Play again" : state.Playing ? "Pause" : "Play", "Space");
        SkipBackGlyph.Number = SkipForwardGlyph.Number = model.Settings.SkipSeconds;
        Tips.Name(SkipBackButton, $"Back {model.Settings.SkipSeconds} seconds", "←");
        Tips.Name(SkipForwardButton, $"Forward {model.Settings.SkipSeconds} seconds", "→");
        foreach (var button in (Button[])[PlayButton, SkipBackButton, SkipForwardButton])
        {
            button.IsEnabled = ready;
            button.Classes.Set("locked", locked);
            if (lockedTip is not null) Tips.Show(button, lockedTip);
        }

        Seek.IsEnabled = Seek.HasKnob = ready;
        Seek.Opacity = locked ? 0.42 : 1;
        Tips.Show(Seek, lockedTip);

        NextButton.IsVisible = model.CanPlayNext;
        EpisodesButton.IsVisible = !model.InRoom && model.Facts is { Episodes.Count: > 1 };
        SpeedButton.IsVisible = !model.InRoom;
        SpeedButton.Content = PlayerModel.SpeedText(model.Tuning.Speed);
        SpeedButton.Classes.Set("on", model.Tuning.Speed != 1);
        QualityButton.IsVisible = model.Quality is not null;
        QualityButton.Content = model.QualityText;
        TracksButton.IsEnabled = SpeedButton.IsEnabled = QualityButton.IsEnabled = ready;
        UpdateChatButton();
        VolumeGlyph.Icon = model.VolumeIcon;
        Tips.Name(VolumeButton, model.Volume == 0 ? "Unmute" : "Mute", "M");
        VolumeSlider.Value = model.Volume / 100.0;

        // The times have their room before they are known. In a narrow window other buttons would take it, and leave a moment later.
        Time.Length = ready ? model.Duration : UsualLength;
        Time.CountsDown = model.Settings.ShowTimeLeft;
        TimeButton.IsEnabled = ready;
        TimeButton.Opacity = ready ? 1 : 0;
        Tips.Name(TimeButton, model.Settings.ShowTimeLeft ? "Show length" : "Show time left");

        Seek.Scale = (Math.Max(1, model.Duration.TotalSeconds), model.Settings.SkipSeconds);
        var marks = model.Marks;
        if (!ReferenceEquals(marks, _marks))
        {
            _marks = marks;
            Seek.Marks = model.Duration > TimeSpan.Zero
                ? marks.Where(m => m.TimeS > 1).Select(m => m.TimeS / model.Duration.TotalSeconds).Where(at => at < 1).ToList()
                : [];
        }

        SleepBadge.IsVisible = model.Sleep != SleepChoice.Off;
        SleepText.Text = model.Sleep.Text(model.IsEpisode);
        AutomationProperties.SetName(SleepBadge, $"Sleep timer, {SleepText.Text}");

        TitleText.Text = model.Facts?.Title ?? "";
        EpisodeText.Text = model.Facts?.EpisodeLine is { } line ? "\u2002 " + line : "";
        TitleLine.Tip = TitleText.Text + EpisodeText.Text;
    }

    private void UpdateWindow()
    {
        var full = IsFullScreen;
        WindowButtons.IsVisible = !full;
        FullScreenGlyph.Icon = full ? FilmIcon.ExitFullScreen : FilmIcon.FullScreen;
        Tips.Name(FullScreenButton, full ? "Exit full screen" : "Full screen", "F");
        var maximised = Window is { WindowState: WindowState.Maximized };
        MaximiseGlyph.Icon = maximised ? FilmIcon.Restore : FilmIcon.Maximise;
        Tips.Name(MaximiseButton, maximised ? "Restore" : "Maximise");
    }

    // On any thread, up to four times a second while the controls show. One update waits at a time.
    private void OnMoved()
    {
        if (Interlocked.Exchange(ref _timeWaits, 1) == 0) Dispatcher.UIThread.Post(_updateTime, DispatcherPriority.Background);
    }

    // Draws the line and the time again, and nothing around them.
    private void UpdateTime()
    {
        Volatile.Write(ref _timeWaits, 0);
        if (_model is not { } model || _controls == Controls.Hidden) return;
        var length = model.Duration.TotalSeconds;
        var at = Seek.IsDragging ? TimeSpan.FromSeconds(_dragS) : model.Position;
        Seek.Value = length > 0 ? at.TotalSeconds / length : 0;
        Seek.Arrived = length > 0 && !model.Parts.HasFiles && model.Player is { } player
            ? Math.Min(1, (model.Position.TotalSeconds + player.Feed.AheadS) / length) : 0;
        Time.At = TimeSpan.FromSeconds(Math.Floor(at.TotalSeconds));

        var chapter = model.ChapterNow;
        ChapterButton.IsVisible = chapter is not null;
        if (chapter is not null) ChapterText.Text = chapter;
        if (_controls == Controls.Peek) ShowPreview(Seek.Value, withPicture: false);
    }

    private void UpdateEnds()
    {
        if (_model is not { } model || _controls == Controls.Hidden) return;
        EndsButton.IsVisible = model.IsLoading || model.IsOpen && !model.State.Ended;
        EndsButton.IsEnabled = model.IsOpen;
        EndsButton.Opacity = model.IsOpen ? 1 : 0;
        if (!EndsButton.IsVisible)
        {
            _minute.Stop();
            return;
        }

        var ends = model.EndsAt;
        EndsText.Text = ends.Text;
        AutomationProperties.SetName(EndsButton, ends.Text);
        Tips.Show(EndsButton, ends.Tip is { } tip ? new TipText(tip) : null);
        EndsButton.IsHitTestVisible = EndsButton.IsTabStop = ends.Tip is not null;

        // It moves on with the clock: at each minute while it plays, and while it is paused, when the film ends later and later.
        var now = model.Parts.Time.GetLocalNow();
        _minute.Start(TimeSpan.FromSeconds(60 - now.Second));
    }

    private void Follow(BuiltInPlayer? player)
    {
        var follow = _controls == Controls.Hidden ? null : player;
        if (follow == _followed) return;
        if (_followed is { } before) before.Moved -= OnMoved;
        _followed = follow;
        if (follow is not null) follow.Moved += OnMoved;
    }

    private void DragTo(double at)
    {
        if (_model is not { } model) return;
        _dragS = at * model.Duration.TotalSeconds;
        UpdateTime();
        ShowPreview(at, withPicture: true);

        // The picture of a file on this PC follows the knob, at full pictures. It stands exactly where the knob is let go.
        var time = model.Parts.Time;
        if (model.InRoom || !model.Parts.HasFiles || time.GetElapsedTime(_soughtAt) < DragSeekEvery) return;
        _soughtAt = time.GetTimestamp();
        model.SeekTo(TimeSpan.FromSeconds(_dragS), exact: false);
    }

    private void EndDrag(double at)
    {
        if (_model is not { } model) return;
        model.SeekTo(TimeSpan.FromSeconds(at * model.Duration.TotalSeconds));
        UpdateTime();
        Poke();
    }

    private void SetVolume(double at) => _model?.SetVolume((int)Math.Round(at * 100));

    private void OnBack(object? sender, RoutedEventArgs e)
    {
        if (_chatCovers) SetChat(false);
        else Leave();
    }

    private void OnPlay(object? sender, RoutedEventArgs e) => _model?.PlayOrPause();

    private void OnSkipBack(object? sender, RoutedEventArgs e) => _model?.SkipBy(-1);

    private void OnSkipForward(object? sender, RoutedEventArgs e) => _model?.SkipBy(1);

    private void OnNext(object? sender, RoutedEventArgs e) => _model?.PlayNext();

    private void OnMute(object? sender, RoutedEventArgs e) => _model?.ToggleMute();

    private void OnTime(object? sender, RoutedEventArgs e) => _model?.ToggleTimeLeft();

    private void OnEnds(object? sender, RoutedEventArgs e) => _model?.ToggleCredits();

    private void OnFullScreen(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void OnToTray(object? sender, RoutedEventArgs e) => ToTrayRequested?.Invoke();

    private void OnMinimise(object? sender, RoutedEventArgs e)
    {
        if (Window is { } window) window.WindowState = WindowState.Minimized;
    }

    private void OnMaximise(object? sender, RoutedEventArgs e)
    {
        if (Window is { } window) window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseWindow(object? sender, RoutedEventArgs e) => Window?.Close();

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

    private void Leave()
    {
        ClosePanel();
        CloseRequested?.Invoke();
    }
}
