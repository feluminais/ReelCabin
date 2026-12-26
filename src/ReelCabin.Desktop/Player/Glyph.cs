using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player;

/// <summary>An icon on the app's 20 by 20 canvas: lines 1.5 thick with round ends, filled shapes, or both.</summary>
public sealed class FilmIcon
{
    private const string Screen = "M4.6 4.2H15.4Q17.2 4.2 17.2 6V14Q17.2 15.8 15.4 15.8H4.6Q2.8 15.8 2.8 14V6Q2.8 4.2 4.6 4.2Z";

    public static readonly FilmIcon Play = new(null, "M7.6 5.6Q6.9 5.2 6.9 6V14Q6.9 14.8 7.6 14.4L14.6 10.4Q15.3 10 14.6 9.6Z");
    public static readonly FilmIcon Pause = new(null, "M6.4 5.2H8V14.8H6.4ZM12 5.2H13.6V14.8H12Z");
    public static readonly FilmIcon Replay = new("M5.2 6.4A6.2 6.2 0 1 1 3.8 10.6M4.9 3V6.6H8.5");
    public static readonly FilmIcon SkipBack = new("M10 3.6A7.2 7.2 0 1 1 2.9 9.6M12.3 1.2L9.8 3.6L12.3 6");
    public static readonly FilmIcon SkipForward = new("M10 3.6A7.2 7.2 0 1 0 17.1 9.6M7.7 1.2L10.2 3.6L7.7 6");
    public static readonly FilmIcon Next = new("M14.6 5.2V14.8", "M5 5.6V14.4L11.6 10Z");
    public static readonly FilmIcon Volume = new("M3.2 8H5.8L9.4 5V15L5.8 12H3.2ZM12.2 7.8A3.2 3.2 0 0 1 12.2 12.2M14.4 5.6A6.4 6.4 0 0 1 14.4 14.4");
    public static readonly FilmIcon VolumeLow = new("M3.2 8H5.8L9.4 5V15L5.8 12H3.2ZM12.2 7.8A3.2 3.2 0 0 1 12.2 12.2");
    public static readonly FilmIcon Muted = new("M3.2 8H5.8L9.4 5V15L5.8 12H3.2ZM12.6 7.9L16.8 12.1M16.8 7.9L12.6 12.1");
    public static readonly FilmIcon Tracks = new(Screen + "M5.8 9.4H9M11.4 9.4H14.2M5.8 12.4H11.6M14 12.4H14.2");
    public static readonly FilmIcon Episodes = new("M3.5 5.5H4.5M3.5 10H4.5M3.5 14.5H4.5M7.5 5.5H16.5M7.5 10H16.5M7.5 14.5H16.5");
    public static readonly FilmIcon Chat = new("M4.6 3.8H15.4Q17.2 3.8 17.2 5.6V11.2Q17.2 13 15.4 13H9L5.6 16.2V13H4.6Q2.8 13 2.8 11.2V5.6Q2.8 3.8 4.6 3.8Z");
    public static readonly FilmIcon Mini = new(Screen, "M10.6 10H14.6V13.2H10.6Z");
    public static readonly FilmIcon More = new(null, "M4.7 10A1.3 1.3 0 1 0 7.3 10A1.3 1.3 0 1 0 4.7 10ZM8.7 10A1.3 1.3 0 1 0 11.3 10A1.3 1.3 0 1 0 8.7 10ZM12.7 10A1.3 1.3 0 1 0 15.3 10A1.3 1.3 0 1 0 12.7 10Z");
    public static readonly FilmIcon FullScreen = new("M3.5 7.2V3.5H7.2M12.8 3.5H16.5V7.2M16.5 12.8V16.5H12.8M7.2 16.5H3.5V12.8");
    public static readonly FilmIcon ExitFullScreen = new("M7.2 3.5V7.2H3.5M16.5 7.2H12.8V3.5M12.8 16.5V12.8H16.5M3.5 12.8H7.2V16.5");
    public static readonly FilmIcon Back = new("M12 4.5L6.5 10L12 15.5");
    public static readonly FilmIcon Forward = new("M8 4.5L13.5 10L8 15.5");
    public static readonly FilmIcon Check = new("M4.5 10.5L8.3 14.2L15.5 6.4");
    public static readonly FilmIcon Minus = new("M5.5 10H14.5");
    public static readonly FilmIcon Plus = new("M5.5 10H14.5M10 5.5V14.5");
    public static readonly FilmIcon Moon = new("M15.8 11.8A6.3 6.3 0 1 1 8.2 4.2A5 5 0 0 0 15.8 11.8Z");
    public static readonly FilmIcon Lock = new("M6.4 9H13.6Q15 9 15 10.4V14.6Q15 16 13.6 16H6.4Q5 16 5 14.6V10.4Q5 9 6.4 9ZM7 9V6.8A3 3 0 0 1 13 6.8V9");
    public static readonly FilmIcon Send = new("M10 15.5V4.5M5.5 9L10 4.5L14.5 9");
    public static readonly FilmIcon Return = new("M11.5 4H16V8.5M16 4L10.8 9.2M8.5 16H4V11.5M4 16L9.2 10.8");
    public static readonly FilmIcon Fast = new(null, "M4 5.8V14.2L9.8 10ZM10.4 5.8V14.2L16.2 10Z");
    public static readonly FilmIcon Close = new("M5.5 5.5L14.5 14.5M14.5 5.5L5.5 14.5");
    public static readonly FilmIcon ToTray = new("M5.5 5.5L12 12M12 7.5V12H7.5M15.5 9.5V15.5H9.5");
    public static readonly FilmIcon Minimise = new("M5 10.5H15");
    public static readonly FilmIcon Maximise = new("M5.5 5.5H14.5V14.5H5.5Z");
    public static readonly FilmIcon Restore = new("M7.5 5.5H14.5V12.5M5.5 7.5H12.5V14.5H5.5Z");

    private readonly Lazy<Geometry?> _lines;
    private readonly Lazy<Geometry?> _shapes;

    private FilmIcon(string? lines, string? shapes = null)
    {
        _lines = new(() => lines is null ? null : StreamGeometry.Parse(lines));
        _shapes = new(() => shapes is null ? null : StreamGeometry.Parse(shapes));
    }

    internal Geometry? Lines => _lines.Value;

    internal Geometry? Shapes => _shapes.Value;
}

/// <summary>Draws a <see cref="FilmIcon"/> in the colour of the text around it.</summary>
public sealed class Glyph : Control
{
    public static readonly StyledProperty<FilmIcon?> IconProperty = AvaloniaProperty.Register<Glyph, FilmIcon?>(nameof(Icon));

    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Glyph, double>(nameof(Size), 20);

    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<Glyph, double>(nameof(Thickness), 1.5);

    /// <summary>A number inside the icon: how far a skip goes.</summary>
    public static readonly StyledProperty<int?> NumberProperty = AvaloniaProperty.Register<Glyph, int?>(nameof(Number));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Glyph>();

    private const double Canvas = 20;
    private const double NumberSize = 6.6;
    private const double NumberBaseline = 13.3;

    static Glyph()
    {
        AffectsRender<Glyph>(IconProperty, SizeProperty, ThicknessProperty, NumberProperty, ForegroundProperty);
        AffectsMeasure<Glyph>(SizeProperty);
    }

    public FilmIcon? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double Thickness
    {
        get => GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public int? Number
    {
        get => GetValue(NumberProperty);
        set => SetValue(NumberProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (Icon is not { } icon || Foreground is not { } brush) return;
        using (context.PushTransform(Matrix.CreateScale(Size / Canvas, Size / Canvas)))
        {
            if (icon.Shapes is { } shapes) context.DrawGeometry(brush, null, shapes);
            if (icon.Lines is { } lines)
                context.DrawGeometry(null, new Pen(brush, Thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), lines);
            if (Number is not { } number) return;

            var typeface = new Typeface(GetValue(TextElement.FontFamilyProperty), FontStyle.Normal, FontWeight.Bold);
            var text = new FormattedText(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, NumberSize, brush);
            context.DrawText(text, new Point((Canvas - text.Width) / 2, NumberBaseline - text.Baseline));
        }
    }
}
