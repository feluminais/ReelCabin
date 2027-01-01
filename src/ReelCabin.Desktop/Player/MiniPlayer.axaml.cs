using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The film in a small window above all others, in place of the player's own. It keeps to a corner of its screen. Made
/// when it is wanted and closed for good after that.
/// </summary>
public partial class MiniPlayer : Window
{
    private const double Edge = 16;
    private const double LineHeight = 3;
    private const double LineHeightPointedAt = 5;

    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(150);

    /// <summary>As in <see cref="PlayerView"/>.</summary>
    public static readonly StyledProperty<double> UiScaleProperty = AvaloniaProperty.Register<MiniPlayer, double>("UiScale", 1);

    private readonly PlayerModel _model = null!;
    private readonly Fade _overlay = null!;
    private readonly Action _updateTime;
    private BuiltInPlayer? _followed;
    private WheelSteps _wheel;
    private int _timeWaits;
    private int _slide;
    private bool _wantsBack;

    /// <summary>For the XAML loader.</summary>
    public MiniPlayer()
    {
        InitializeComponent();
        _updateTime = UpdateTime;
        DataTemplates.Add(Tips.Template);
        Tips.Name(BackButton, "Back to player");
        Tips.Name(CloseButton, "Close");
        Bind(UiScaleProperty, this.GetResourceObservable("UiScale", value => value is double ? value : 1.0));
        ActualThemeVariantChanged += (_, _) => DarkScope.RequestedThemeVariant = Appearance.OverFilm(ActualThemeVariant);
        DarkScope.RequestedThemeVariant = Appearance.OverFilm(ActualThemeVariant);
    }

    internal MiniPlayer(PlayerModel model) : this()
    {
        _model = model;
        _overlay = new Fade(Overlay, model.Parts.Time);
        News.Attach(model.Parts.Time, Heard);
        Busy.Attach(model, Heard);
        model.Changed += Refresh;
        model.Told += News.Say;
        Refresh();
    }

    /// <summary>The viewer wants the film in the player's window again.</summary>
    public event Action? ReturnRequested;

    public FilmPicture? Picture
    {
        get => Surface.Picture;
        set => Surface.Picture = value;
    }

    /// <summary>Opens on the screen that the player's window is on, in the corner it was in last.</summary>
    internal void ShowBeside(Window player)
    {
        var screen = player.Screens.ScreenFromWindow(player) ?? player.Screens.Primary;
        if (screen is not null) Position = PlaceOn(screen);
        Show();
        GoToCorner(slides: false); // its scaling is known now
        Screens.Changed += OnScreensChanged;
        ScalingChanged += OnScreensChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _slide++;
        Screens.Changed -= OnScreensChanged;
        _model.Changed -= Refresh;
        _model.Told -= News.Say;
        Follow(null);
        Busy.Stop();
        News.Clear();
        Picture = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UiScaleProperty) FollowShape();
        else if (change.Property == IsPointerOverProperty || change.Property == IsActiveProperty) FollowPointer();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !e.Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        Focus();
        _wantsBack = e.ClickCount == 2;
        if (_wantsBack) return;

        // Windows moves it, and comes back here once the button is up.
        _slide++;
        BeginMoveDrag(e);
        LetGo();
    }

    // On the release, so that it doesn't land on whatever is behind this window.
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_wantsBack) return;
        _wantsBack = false;
        ReturnRequested?.Invoke();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        if (_wheel.Take(e.Delta.Y) is var steps and not 0) _model.StepVolume(steps);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e is { Key: Key.Tab, Handled: false })
        {
            _overlay.Set(true); // what is hidden can't have the focus
            MoveFocus(back: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }

        base.OnKeyDown(e);
        if (e.Handled || _model.Problem is not null) return;
        e.Handled = FilmKeys.Press(_model, e, out _);
        if (e.Handled || e is not { Key: Key.I, KeyModifiers: KeyModifiers.None }) return;
        e.Handled = true;
        ReturnRequested?.Invoke();
    }

    /// <summary>It was dragged somewhere: the nearest corner of that screen takes it, and is where it opens the next time.</summary>
    internal void LetGo()
    {
        var size = PixelSize.FromSize(ClientSize, RenderScaling);
        var middle = new PixelPoint(Position.X + size.Width / 2, Position.Y + size.Height / 2);
        if ((Screens.ScreenFromPoint(middle) ?? Screens.ScreenFromWindow(this)) is not { } screen) return;
        _model.SetMiniCorner(MiniPlace.Nearest(screen.WorkingArea, middle));
        GoToCorner(slides: true);
    }

    private void MoveFocus(bool back)
    {
        var stops = ((Control[])[PlayButton, BackButton, CloseButton]).Where(c => c is { IsVisible: true, IsEnabled: true }).ToList();
        var at = stops.FindIndex(c => c.IsFocused);
        var next = at < 0 ? back ? stops.Count - 1 : 0 : (at + (back ? -1 : 1) + stops.Count) % stops.Count;
        stops[next].Focus(NavigationMethod.Tab);
    }

    private void Refresh()
    {
        var (state, problem) = (_model.State, _model.Problem);
        FollowShape();
        Follow(_model.Player);
        Busy.Refresh();
        if (problem is null) News.Stand(_model.StandingNews);
        else News.Clear();

        var note = problem?.Title ?? (_model.IsBeforeStart ? "Waiting to start" : "");
        if (note.Length > 0 && note != NoteText.Text) Heard.Say(note, atOnce: problem is not null);
        NoteText.Text = note;
        NoteText.IsVisible = NoteText.Text.Length > 0;
        PlayButton.IsVisible = _model.IsOpen && !NoteText.IsVisible;
        PlayButton.Classes.Set("locked", _model.IsLocked);
        PlayGlyph.Icon = state.Ended ? FilmIcon.Replay : state.Playing ? FilmIcon.Pause : FilmIcon.Play;
        Tips.Name(PlayButton, state.Ended ? "Play again" : state.Playing ? "Pause" : "Play", "Space");
        if (_model.IsLocked) Tips.Show(PlayButton, new TipText(_model.LockedText));
        ChatDot.IsVisible = _model.InRoom && _model.Parts.Chat?.HasUnread == true;
        AutomationProperties.SetHelpText(BackButton, ChatDot.IsVisible ? _model.Parts.Chat!.Label : null);
        Line.IsVisible = _model.IsOpen;
        UpdateTime();
    }

    // The buttons show while the pointer is on the window, and while the keyboard is on one of them.
    private void FollowPointer()
    {
        if (_overlay is null) return;
        var on = IsPointerOver || IsActive && ((Control[])[PlayButton, BackButton, CloseButton]).Any(c => c.Classes.Contains(":focus-visible"));
        _overlay.Set(on);
        Line.Height = on ? LineHeightPointedAt : LineHeight;
        Busy.Opacity = on && PlayButton.IsVisible ? 0 : 1; // the button is in the same place
    }

    private void FollowShape()
    {
        if (_model is null) return;
        var scale = GetValue(UiScaleProperty);
        if ((Scaled.LayoutTransform as ScaleTransform)?.ScaleX != scale) Scaled.LayoutTransform = new ScaleTransform(scale, scale);
        var size = MiniPlace.SizeOf(_model.State.Shape, scale);
        if (size == new Size(Width, Height)) return;
        (Width, Height) = (size.Width, size.Height);
        if (IsVisible) GoToCorner(slides: false);
    }

    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (IsVisible) GoToCorner(slides: false);
    });

    private PixelPoint PlaceOn(Screen screen) => MiniPlace.At(screen.WorkingArea, PixelSize.FromSize(new Size(Width, Height), screen.Scaling),
        (int)Math.Round(Edge * screen.Scaling), _model.Settings.MiniCorner);

    private void GoToCorner(bool slides)
    {
        var run = ++_slide;
        if (Screens.ScreenFromWindow(this) is not { } screen) return;
        var (from, to) = (Position, PlaceOn(screen));
        if (from == to) return;
        if (!slides || StillMotion.On)
        {
            Position = to;
            return;
        }

        TimeSpan? began = null;
        RequestAnimationFrame(Move);

        void Move(TimeSpan now)
        {
            if (run != _slide) return; // taken again, or closed
            began ??= now;
            var part = Math.Min(1, (now - began.Value) / Slide);
            var way = 1 - Math.Pow(1 - part, 3);
            Position = new PixelPoint((int)Math.Round(from.X + (to.X - from.X) * way), (int)Math.Round(from.Y + (to.Y - from.Y) * way));
            if (part < 1) RequestAnimationFrame(Move);
        }
    }

    private void Follow(BuiltInPlayer? player)
    {
        if (player == _followed) return;
        if (_followed is { } before) before.Moved -= OnMoved;
        _followed = player;
        if (player is not null) player.Moved += OnMoved;
    }

    // On any thread, up to four times a second. One update waits at a time.
    private void OnMoved()
    {
        if (Interlocked.Exchange(ref _timeWaits, 1) == 0) Dispatcher.UIThread.Post(_updateTime, DispatcherPriority.Background);
    }

    private void UpdateTime()
    {
        Volatile.Write(ref _timeWaits, 0);
        Line.Value = _model.Duration > TimeSpan.Zero ? _model.Position / _model.Duration : 0;
    }

    private void OnBack(object? sender, RoutedEventArgs e) => ReturnRequested?.Invoke();

    private void OnPlay(object? sender, RoutedEventArgs e) => _model.PlayOrPause();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
