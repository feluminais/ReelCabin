using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// What the two parts of the colour picker share: a surface that the pointer drags over and the arrow keys step
/// across. <see cref="Picked"/> follows every step, and <see cref="Settled"/> comes when the pointer lets go or a key
/// is pressed.
/// </summary>
public abstract class ColorSurface : Control
{
    public static readonly StyledProperty<double> HueProperty =
        AvaloniaProperty.Register<ColorSurface, double>(nameof(Hue), defaultBindingMode: BindingMode.OneWay);

    public static readonly StyledProperty<IBrush?> RingBrushProperty =
        AvaloniaProperty.Register<ColorSurface, IBrush?>(nameof(RingBrush));

    private static readonly IPen Outline = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 1);
    private static readonly IPen Grip = new ImmutablePen(Brushes.White.ToImmutable(), 2);

    private bool _dragging;

    static ColorSurface() => AffectsRender<ColorSurface>(HueProperty, RingBrushProperty);

    protected ColorSurface()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>0 to 360.</summary>
    public double Hue
    {
        get => GetValue(HueProperty);
        set => SetValue(HueProperty, value);
    }

    /// <summary>Drawn around the surface while it has the keyboard.</summary>
    public IBrush? RingBrush
    {
        get => GetValue(RingBrushProperty);
        set => SetValue(RingBrushProperty, value);
    }

    /// <summary>A colour was pointed at. Carries the hue, saturation and brightness.</summary>
    public event Action<double, double, double>? Picked;

    public event Action? Settled;

    protected void Pick(double hue, double saturation, double brightness) => Picked?.Invoke(hue, saturation, brightness);

    /// <summary>Takes the colour at a place, given as fractions of the surface.</summary>
    protected abstract void PickAt(double x, double y);

    /// <summary>Moves by steps of the arrow keys. False when that direction does nothing here.</summary>
    protected abstract bool Step(int x, int y);

    protected void DrawFrame(DrawingContext context)
    {
        if (RingBrush is { } ring) context.DrawRectangle(null, new Pen(ring, 2), new Rect(Bounds.Size).Inflate(3), 6, 6);
    }

    protected static void DrawGrip(DrawingContext context, Point at, Color color)
    {
        context.DrawEllipse(new ImmutableSolidColorBrush(color), Grip, at, 7, 7);
        context.DrawEllipse(null, Outline, at, 8.5, 8.5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _dragging = true;
        e.Pointer.Capture(this);
        Focus();
        Follow(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) Follow(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        End();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        End();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var (x, y) = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, 1),
            Key.Down => (0, -1),
            _ => (0, 0),
        };
        if ((x, y) == (0, 0) || !Step(x, y)) return;

        Settled?.Invoke();
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    private void Follow(PointerEventArgs e)
    {
        var at = e.GetPosition(this);
        if (Bounds.Width > 0 && Bounds.Height > 0)
            PickAt(Math.Clamp(at.X / Bounds.Width, 0, 1), Math.Clamp(at.Y / Bounds.Height, 0, 1));
    }

    private void End()
    {
        if (!_dragging) return;

        _dragging = false;
        Settled?.Invoke();
    }
}

/// <summary>The colours of one hue: paler to the left, darker to the bottom.</summary>
public sealed class ColorField : ColorSurface
{
    public static readonly StyledProperty<double> SaturationProperty =
        AvaloniaProperty.Register<ColorField, double>(nameof(Saturation));

    public static readonly StyledProperty<double> BrightnessProperty =
        AvaloniaProperty.Register<ColorField, double>(nameof(Brightness));

    private const double KeyStep = 0.02;

    private static readonly IBrush Paler = Fade(new RelativePoint(1, 0, RelativeUnit.Relative), Colors.White, Color.FromArgb(0, 255, 255, 255));
    private static readonly IBrush Darker = Fade(new RelativePoint(0, 1, RelativeUnit.Relative), Color.FromArgb(0, 0, 0, 0), Colors.Black);

    static ColorField() => AffectsRender<ColorField>(SaturationProperty, BrightnessProperty);

    /// <summary>0 to 1.</summary>
    public double Saturation
    {
        get => GetValue(SaturationProperty);
        set => SetValue(SaturationProperty, value);
    }

    /// <summary>0 to 1.</summary>
    public double Brightness
    {
        get => GetValue(BrightnessProperty);
        set => SetValue(BrightnessProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(new ImmutableSolidColorBrush(new HsvColor(1, Hue, 1, 1).ToRgb()), null, bounds, 4, 4);
        context.DrawRectangle(Paler, null, bounds, 4, 4);
        context.DrawRectangle(Darker, null, bounds, 4, 4);
        DrawFrame(context);
        DrawGrip(context, new Point(Saturation * bounds.Width, (1 - Brightness) * bounds.Height), new HsvColor(1, Hue, Saturation, Brightness).ToRgb());
    }

    protected override void PickAt(double x, double y) => Pick(Hue, x, 1 - y);

    protected override bool Step(int x, int y)
    {
        Pick(Hue, Math.Clamp(Saturation + (x * KeyStep), 0, 1), Math.Clamp(Brightness + (y * KeyStep), 0, 1));
        return true;
    }

    private static IBrush Fade(RelativePoint to, Color from, Color until) => new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft,
        EndPoint = to,
        GradientStops = { new GradientStop(from, 0), new GradientStop(until, 1) },
    }.ToImmutable();
}

/// <summary>Every hue, side by side.</summary>
public sealed class HueStrip : ColorSurface
{
    public static readonly StyledProperty<double> SaturationProperty = ColorField.SaturationProperty.AddOwner<HueStrip>();

    public static readonly StyledProperty<double> BrightnessProperty = ColorField.BrightnessProperty.AddOwner<HueStrip>();

    /// <summary>Every hue from red round to red.</summary>
    public static readonly IBrush Hues = Rainbow(1, 1);

    // Keep the tiny folder legible without full-intensity primaries against the page.
    public static readonly IBrush SwatchHues = Rainbow(0.56, 0.88);

    private const double KeyStep = 3;
    private const double Last = 359; // 360 is red again, where the grip would jump back to the start

    public double Saturation
    {
        get => GetValue(SaturationProperty);
        set => SetValue(SaturationProperty, value);
    }

    public double Brightness
    {
        get => GetValue(BrightnessProperty);
        set => SetValue(BrightnessProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(Hues, null, bounds, bounds.Height / 2, bounds.Height / 2);
        DrawFrame(context);
        DrawGrip(context, new Point(Math.Min(Hue, Last) / 360 * bounds.Width, bounds.Height / 2), new HsvColor(1, Hue, 1, 1).ToRgb());
    }

    protected override void PickAt(double x, double y) => PickHue(x * 360);

    protected override bool Step(int x, int y)
    {
        if (x == 0) return false;

        PickHue(Hue + (x * KeyStep));
        return true;
    }

    // Grey and black have no hue to show, so the strip gives them one: its answer is a colour with the least of both.
    private void PickHue(double hue) => Pick(Math.Clamp(hue, 0, Last), Math.Max(Saturation, 0.1), Math.Max(Brightness, 0.1));

    private static IBrush Rainbow(double saturation, double brightness)
    {
        var brush = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (var i = 0; i <= 6; i++) brush.GradientStops.Add(new GradientStop(new HsvColor(1, i * 60 % 360, saturation, brightness).ToRgb(), i / 6.0));
        return brush.ToImmutable();
    }
}
