using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// A line that scrolls sideways when it doesn't fit, the way a station sign does: it rests, moves until its end shows,
/// rests, and starts again. The pace is the limit the EU sets for scrolling rail displays, six characters a second
/// (Regulation 1300/2014, points 5.3.1.1 and 5.3.2.7). The same points ask for each word to show for two seconds,
/// which a long word in a narrow line gets only at the ends, where the line rests.
/// <para>
/// While <see cref="IsScrolling"/> is off the child gets the room there is, so text ends in its ellipsis and a wrapping
/// panel wraps, and <see cref="Tip"/> pops up over a line that is cut short.
/// </para>
/// </summary>
public sealed class Marquee : Decorator
{
    public const double CharactersPerSecond = 6;

    /// <summary>How long the line stands at its start, and again at its end.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan TipDelay = TimeSpan.FromMilliseconds(150);

    public static readonly StyledProperty<bool> IsScrollingProperty = AvaloniaProperty.Register<Marquee, bool>(nameof(IsScrolling));

    public static readonly StyledProperty<string?> TipProperty = AvaloniaProperty.Register<Marquee, string?>(nameof(Tip));

    // The width of an average character, as a share of the font size, for a child that isn't one run of text.
    private const double CharacterWidth = 0.5;

    private readonly TranslateTransform _shift = new();
    private double _natural;
    private TimeSpan? _start;
    private bool _attached;
    private bool _framePending;

    static Marquee()
    {
        AffectsMeasure<Marquee>(IsScrollingProperty);
        AffectsArrange<Marquee>(TipProperty);
    }

    public Marquee() => ClipToBounds = true;

    public bool IsScrolling
    {
        get => GetValue(IsScrollingProperty);
        set => SetValue(IsScrollingProperty, value);
    }

    /// <summary>What pops up while the line is cut short. Null for nothing.</summary>
    public string? Tip
    {
        get => GetValue(TipProperty);
        set => SetValue(TipProperty, value);
    }

    /// <summary>How far the line has to move for its end to show; 0 while it fits or isn't scrolling.</summary>
    public double Overflow { get; private set; }

    /// <summary>The line is wider than its room, whether or not scrolling is on.</summary>
    public bool IsCut { get; private set; }

    /// <summary>How far to the left the line stands now.</summary>
    public double Offset => -_shift.X;

    /// <summary>Where a line stands <paramref name="elapsed"/> after it started, moving <paramref name="speed"/> pixels a second.</summary>
    public static double OffsetAt(TimeSpan elapsed, double overflow, double speed)
    {
        if (overflow <= 0 || speed <= 0) return 0;

        var travel = overflow / speed;
        var rest = Rest.TotalSeconds;
        var at = elapsed.TotalSeconds % (rest + travel + rest);
        return Math.Clamp((at - rest) * speed, 0, overflow);
    }

    /// <summary>Pixels a second: six characters of the child's text, measured where it is text.</summary>
    public double Speed => Child is TextBlock { Text.Length: > 0 } text && _natural > 0
        ? CharactersPerSecond * _natural / text.Text.Length
        : CharactersPerSecond * CharacterWidth * (Child?.GetValue(TextElement.FontSizeProperty) ?? 0);

    /// <summary>Moves the line to where it stands at <paramref name="now"/>, the time of an animation frame.</summary>
    public void Step(TimeSpan now)
    {
        if (_start is null || now < _start) _start = now;
        _shift.X = -OffsetAt(now - _start.Value, Overflow, Speed);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;

        child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var natural = child.DesiredSize.Width;
        if (Math.Abs(natural - _natural) > 0.5) Restart(); // other text: from its beginning
        _natural = natural;

        if (!IsScrolling)
        {
            child.Measure(availableSize);
            return child.DesiredSize;
        }

        return new Size(Math.Min(natural, availableSize.Width), child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child) return finalSize;

        var cut = _natural > finalSize.Width + 0.5;
        IsCut = cut;
        Overflow = IsScrolling && cut ? _natural - finalSize.Width : 0;
        child.Arrange(new Rect(0, 0, IsScrolling ? Math.Max(finalSize.Width, Math.Ceiling(_natural)) : finalSize.Width, finalSize.Height));
        child.RenderTransform = _shift;
        if (Overflow <= 0) Restart();

        var tip = Tip ?? (child is TextBlock tb ? tb.Text : null);
        ToolTip.SetShowDelay(child, (int)TipDelay.TotalMilliseconds);
        ToolTip.SetTip(child, cut ? tip : null);

        RequestFrame();
        return finalSize;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Restart(); // a recycled card shows another title
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Restart();
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
    }

    private void Restart()
    {
        _start = null;
        _shift.X = 0;
    }

    // Frames are asked for one at a time, and only while there is something to move.
    private void RequestFrame()
    {
        if (_framePending || !_attached || Overflow <= 0 || TopLevel.GetTopLevel(this) is not { } top) return;

        _framePending = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan now)
    {
        _framePending = false;
        if (!_attached || Overflow <= 0) return;

        // Nothing is redrawn for a line nobody can see.
        if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not Window { WindowState: WindowState.Minimized }) Step(now);
        RequestFrame();
    }
}
