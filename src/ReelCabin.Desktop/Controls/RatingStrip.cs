using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Ten stars that fill up to a rating out of 100. Pointing at them shows the rating a click would give, and dragging
/// follows the pointer. The arrow keys move it by 1, Page Up and Page Down by 10, and Enter gives it.
/// </summary>
public sealed class RatingStrip : Control
{
    private const int Stars = 10;
    private const int Most = 100;
    private const double Gap = 3;

    public static readonly StyledProperty<int?> ValueProperty = AvaloniaProperty.Register<RatingStrip, int?>(nameof(Value));

    public static readonly DirectProperty<RatingStrip, int?> PreviewProperty =
        AvaloniaProperty.RegisterDirect<RatingStrip, int?>(nameof(Preview), strip => strip.Preview);

    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<RatingStrip, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> OutlineProperty = AvaloniaProperty.Register<RatingStrip, IBrush?>(nameof(Outline));

    public static readonly StyledProperty<IBrush?> RingBrushProperty = AvaloniaProperty.Register<RatingStrip, IBrush?>(nameof(RingBrush));

    private bool _dragging;

    static RatingStrip()
    {
        AffectsRender<RatingStrip>(ValueProperty, PreviewProperty, FillProperty, OutlineProperty, RingBrushProperty);
        AffectsMeasure<RatingStrip>(TextElement.FontSizeProperty);
    }

    public RatingStrip()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    /// <summary>The rating given, out of 100. Null draws empty stars.</summary>
    public int? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The rating pointed at or reached with the keys, which is not given yet.</summary>
    public int? Preview
    {
        get;
        private set => SetAndRaise(PreviewProperty, ref field, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public IBrush? Outline
    {
        get => GetValue(OutlineProperty);
        set => SetValue(OutlineProperty, value);
    }

    /// <summary>Drawn around the stars while they have the keyboard.</summary>
    public IBrush? RingBrush
    {
        get => GetValue(RingBrushProperty);
        set => SetValue(RingBrushProperty, value);
    }

    /// <summary>A rating was given.</summary>
    public event Action<int>? Picked;

    private double StarSize => Math.Round(GetValue(TextElement.FontSizeProperty) * 1.4);

    protected override Size MeasureOverride(Size availableSize) => new(Stars * StarSize + (Stars - 1) * Gap, StarSize + 4);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the gaps take the pointer too
        if (RingBrush is { } ring) context.DrawRectangle(null, new Pen(ring, 2), new Rect(Bounds.Size).Inflate(3), 5, 5);

        var size = StarSize;
        var filled = (Preview ?? Value ?? 0) / (double)Stars;
        var pen = new Pen(Outline, 1.3 * 24 / size, lineJoin: PenLineJoin.Round);
        for (var i = 0; i < Stars; i++)
        {
            var place = Matrix.CreateScale(size / 24, size / 24) * Matrix.CreateTranslation(i * (size + Gap), (Bounds.Height - size) / 2);
            using (context.PushTransform(place))
            {
                context.DrawGeometry(null, pen, RatingLabel.Star);
                var part = Math.Clamp(filled - i, 0, 1);
                if (part <= 0) continue;
                using (context.PushClip(new Rect(0, 0, 24 * part, 24)))
                    context.DrawGeometry(Fill, new Pen(Fill, pen.Thickness, lineJoin: PenLineJoin.Round), RatingLabel.Star);
            }
        }
    }

    // A star holds ten points, and the gap after it belongs to its last one.
    private int At(Point point)
    {
        var star = StarSize + Gap;
        var index = Math.Clamp((int)(point.X / star), 0, Stars - 1);
        var inside = Math.Clamp((point.X - index * star) / StarSize, 0, 1);
        return Math.Clamp(index * 10 + (int)Math.Ceiling(inside * 10), 1, Most);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _dragging = true;
        e.Pointer.Capture(this);
        Preview = At(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Preview = At(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;

        _dragging = false;
        Give();
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_dragging) Preview = null;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
        Preview = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.Key switch
        {
            Key.Left or Key.Down => -1,
            Key.Right or Key.Up => 1,
            Key.PageDown => -10,
            Key.PageUp => 10,
            _ => 0,
        };
        if (step != 0) Preview = Math.Clamp((Preview ?? Value ?? 0) + step, 1, Most);
        else if (e.Key == Key.Home) Preview = 1;
        else if (e.Key == Key.End) Preview = Most;
        else if (e.Key is Key.Enter or Key.Space && Preview is not null) Give();
        else if (e.Key == Key.Escape && Preview is not null) Preview = null;
        else return;

        e.Handled = true;
    }

    // What the keys reached is given when the focus goes on.
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (!_dragging && !IsPointerOver) Give();
    }

    private void Give()
    {
        if (Preview is not { } given) return;

        Preview = null;
        Picked?.Invoke(given);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(RatingStrip strip) : ControlAutomationPeer(strip), IRangeValueProvider
    {
        public bool IsReadOnly => false;

        public double Minimum => 0;

        public double Maximum => Most;

        public double Value => strip.Preview ?? strip.Value ?? 0;

        public double LargeChange => 10;

        public double SmallChange => 1;

        public void SetValue(double value) => strip.Picked?.Invoke(Math.Clamp((int)Math.Round(value), 1, Most));

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    }
}
