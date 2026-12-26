using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Player;

// The mouse on the picture. Every control takes its own presses.
public partial class PlayerView
{
    // A bumped desk moves the pointer by less.
    private const double ShowingMove = 4;
    private const double HoldingMove = 6;

    private static readonly TimeSpan HoldAfter = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan SecondClickWait = TimeSpan.FromSeconds(0.3);
    private static readonly string[] SubtitleFiles = [".srt", ".ass", ".ssa", ".vtt", ".sub", ".sup"];

    private Point? _rested;
    private Point? _pressed;
    private bool _pressClosed;
    private int _clicks;
    private UiTimer? _hold;
    private UiTimer? _click;
    private WheelSteps _wheel;

    private void ListenToPointer()
    {
        AddHandler(PointerReleasedEvent, (_, _) => TakeFocusBack(), RoutingStrategies.Bubble, handledEventsToo: true);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = SubtitleIn(e.DataTransfer) is null ? DragDropEffects.None : DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (SubtitleIn(e.DataTransfer) is { } path) _ = _model?.AddSubtitlesAsync(path);
        });
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_pressed is { } from && Distance(from, at) >= HoldingMove && _model is { IsHeldFast: false }) _hold?.Stop();

        // The controls coming and going under a still pointer count as moves too.
        if (_controls != Controls.Shown && _rested is { } rested && Distance(rested, at) < ShowingMove) return;
        if (_rested == at || _model is { IsHeldFast: true }) return;
        _rested = at;
        _overControl = IsControl(e.Source as Visual) && !IsInside(e.Source as Visual, Side); // the chat needs no controls
        TitleLine.IsScrolling = TitleLine.IsPointerOver && this.TryFindResource("ScrollLongText", out var on) && on is true;
        _steppedFrame = false;
        Poke();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        // Windows takes the pointer over the title strip for the window's own, where it can still be on its way to a button.
        var onStrip = _rested is { } at && at.Y <= Strip.Bounds.Height && at.X > 0 && at.X < Bounds.Width - 1 && at.Y > 1;
        _overControl = false;
        if (_controls == Controls.Shown) Poke(onStrip ? HideAfter : HideAfterLeaving);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Properties.IsXButton1Pressed)
        {
            e.Handled = true;
            Leave();
            return;
        }

        if (_model is not { } model) return;
        if (!IsPicture(e.Source))
        {
            // Between two buttons there is nothing to press, but an open panel closes on any press beside it.
            if (!IsControl(e.Source as Visual) && ClosePanel()) e.Handled = true;
            return;
        }

        e.Handled = true;
        if (e.Properties.IsRightButtonPressed)
        {
            if (model.Problem is null && !model.IsBeforeStart) OpenMoreAt(e.GetPosition(Area));
            return;
        }

        if (!e.Properties.IsLeftButtonPressed) return;
        Focus();
        _pressed = e.GetPosition(this);
        _clicks = e.ClickCount;
        _pressClosed = ClosePanel();
        if (_pressClosed) return;
        _hold ??= new UiTimer(model.Parts.Time, OnHeld);
        _hold.Start(HoldAfter);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is null || e.InitialPressMouseButton != MouseButton.Left) return;
        var wasClick = !EndHold() && !_pressClosed && IsPicture(this.InputHitTest(e.GetPosition(this)));
        if (wasClick) Click(isSecond: _clicks % 2 == 0);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndHold();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Handled || IsInside(e.Source as Visual, PanelLayer) || IsInside(e.Source as Visual, Side)) return;
        e.Handled = true;
        if (_wheel.Take(e.Delta.Y) is var steps and not 0) _model?.StepVolume(steps);
    }

    // A click acts at once, and the second one of a double click takes that back. In a room everyone's film would stop and start,
    // so there the first one waits for the second.
    private void Click(bool isSecond)
    {
        if (_model is not { Problem: null } model) return;
        _click ??= new UiTimer(model.Parts.Time, () => _model?.PlayOrPause());
        if (!isSecond)
        {
            if (model.InRoom) _click.Start(SecondClickWait);
            else model.PlayOrPause();
            return;
        }

        if (_click.IsRunning) _click.Stop();
        else model.PlayOrPause();
        ToggleFullScreen();
    }

    private void OnHeld()
    {
        if (_pressed is null || _model?.HoldFast() != true) return;
        SetControls(Controls.Hidden);
        UpdateNews();
    }

    /// <summary>The button is up again. True when it was held for the higher speed, so that it isn't a click.</summary>
    private bool EndHold()
    {
        _pressed = null;
        _hold?.Stop();
        if (_model is not { IsHeldFast: true } model) return false;
        model.EndHold();
        UpdateNews();
        return true;
    }

    // Space always pauses for someone who uses the mouse: a click on a button leaves the focus on the picture. A row that is
    // gone after its click has left it nowhere.
    private void TakeFocusBack() => Dispatcher.UIThread.Post(() =>
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused == this || !IsEffectivelyVisible) return;
        var isAtText = focused is TextBox or SelectableTextBlock { SelectedText.Length: > 0 };
        if (focused is null || !isAtText && new Visual[] { Bottom, Strip, Centre, PanelLayer, Side }.Any(part => IsInside(focused, part))) Focus();
    });

    private bool IsPicture(object? source) => ReferenceEquals(source, Surface) || ReferenceEquals(source, Root);

    private bool IsControl(Visual? source) =>
        source is not null && (source.FindAncestorOfType<Button>(includeSelf: true) is not null || source is LineBar
            || IsInside(source, PanelLayer) || IsInside(source, Side) || IsInside(source, Centre));

    private static bool IsInside(Visual? visual, Visual container) =>
        visual is not null && (visual == container || container.IsVisualAncestorOf(visual));

    private static double Distance(Point a, Point b) => Point.Distance(a, b);

    private static string? SubtitleIn(IDataTransfer data) =>
        data.TryGetFiles()?.Select(file => file.TryGetLocalPath())
            .FirstOrDefault(path => path is not null && SubtitleFiles.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
}
