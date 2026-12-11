using System.Collections.Frozen;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// The small flag beside a language's name. Only languages most people tie to one flag have one (see <see cref="Has"/>).
/// Windows has no flag characters, so each flag is drawn here from plain shapes, simplified to read at this size.
/// </summary>
public sealed class LanguageFlag : Control
{
    private const double FlagWidth = 18;
    private const double FlagHeight = 12;

    public static readonly StyledProperty<string?> LanguageProperty = AvaloniaProperty.Register<LanguageFlag, string?>(nameof(Language));

    // Keeps a white or black stripe apart from the page in either theme.
    private static readonly ImmutablePen Edge = new(new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80)), 1);

    private static readonly FrozenDictionary<string, Action<DrawingContext>> Flags = new Dictionary<string, Action<DrawingContext>>
    {
        ["bg"] = Rows("#FFFFFF", "#00966E", "#D62612"),
        ["cs"] = Both(Rows("#FFFFFF", "#D7141A"), Shape("#11457E", "M0,0 L9,6 L0,12 Z")),
        ["da"] = Cross("#C8102E", "#FFFFFF"),
        ["de"] = Rows("#000000", "#DD0000", "#FFCC00"),
        ["el"] = Both(
            Rows("#0D5EAF", "#FFFFFF", "#0D5EAF", "#FFFFFF", "#0D5EAF", "#FFFFFF", "#0D5EAF", "#FFFFFF", "#0D5EAF"),
            Shape("#0D5EAF", "M0,0 H6.67 V6.67 H0 Z"), Shape("#FFFFFF", "M2.67,0 H4 V6.67 H2.67 Z M0,2.67 H6.67 V4 H0 Z")),
        ["en"] = Both(
            Shape("#012169", "M0,0 H18 V12 H0 Z"), Stroke("#FFFFFF", 2.6, "M0,0 L18,12 M18,0 L0,12"), Stroke("#C8102E", 1, "M0,0 L18,12 M18,0 L0,12"),
            Stroke("#FFFFFF", 4, "M9,0 V12 M0,6 H18"), Stroke("#C8102E", 2.4, "M9,0 V12 M0,6 H18")),
        ["es"] = Both(Rows("#AA151B", "#F1BF00", "#F1BF00", "#AA151B")),
        ["et"] = Rows("#0072CE", "#000000", "#FFFFFF"),
        ["fi"] = Cross("#FFFFFF", "#002F6C"),
        ["fr"] = Columns("#0055A4", "#FFFFFF", "#EF4135"),
        ["he"] = Both(
            Shape("#FFFFFF", "M0,0 H18 V12 H0 Z"), Shape("#0038B8", "M0,1.2 H18 V2.8 H0 Z M0,9.2 H18 V10.8 H0 Z"),
            Stroke("#0038B8", 0.7, "M9,3.6 L11.1,7.2 H6.9 Z M9,8.4 L6.9,4.8 H11.1 Z")),
        ["hu"] = Rows("#CD2A3E", "#FFFFFF", "#436F4D"),
        ["id"] = Rows("#CE1126", "#FFFFFF"),
        ["is"] = Cross("#02529C", "#FFFFFF", "#DC1E35"),
        ["it"] = Columns("#009246", "#FFFFFF", "#CE2B37"),
        ["ja"] = Both(Shape("#FFFFFF", "M0,0 H18 V12 H0 Z"), Disc("#BC002D", 9, 6, 3.6)),
        ["ko"] = Both(
            Shape("#FFFFFF", "M0,0 H18 V12 H0 Z"), Disc("#0047A0", 9, 6, 3), Shape("#CD2E3A", "M6,6 A3,3 0 0 1 12,6 A1.5,1.5 0 0 1 9,6 A1.5,1.5 0 0 0 6,6 Z"),
            Stroke("#000000", 1.6, "M2.6,3.6 L4.6,1.6 M13.4,1.6 L15.4,3.6 M2.6,8.4 L4.6,10.4 M13.4,10.4 L15.4,8.4")),
        ["lt"] = Rows("#FDB913", "#006A44", "#C1272D"),
        ["lv"] = Rows("#9E3039", "#9E3039", "#FFFFFF", "#9E3039", "#9E3039"),
        ["nl"] = Rows("#AE1C28", "#FFFFFF", "#21468B"),
        ["no"] = Cross("#BA0C2F", "#FFFFFF", "#00205B"),
        ["pl"] = Rows("#FFFFFF", "#DC143C"),
        ["pt"] = Both(Shape("#DA291C", "M0,0 H18 V12 H0 Z"), Shape("#046A38", "M0,0 H7.2 V12 H0 Z"), Disc("#FFE900", 7.2, 6, 2.8), Disc("#DA291C", 7.2, 6, 1.5)),
        ["ro"] = Columns("#002B7F", "#FCD116", "#CE1126"),
        ["sk"] = Both(
            Rows("#FFFFFF", "#0B4EA2", "#EE1C25"), Shape("#FFFFFF", "M2.4,2.4 H8.6 V6.4 Q8.6,9 5.5,10.2 Q2.4,9 2.4,6.4 Z"),
            Shape("#EE1C25", "M3,3 H8 V6.4 Q8,8.6 5.5,9.5 Q3,8.6 3,6.4 Z"), Stroke("#FFFFFF", 0.8, "M5.5,3.6 V8.6 M4.3,4.8 H6.7 M3.9,6.4 H7.1")),
        ["sv"] = Cross("#006AA7", "#FECC02"),
        ["th"] = Rows("#A51931", "#FFFFFF", "#2D2A4A", "#2D2A4A", "#FFFFFF", "#A51931"),
        ["tr"] = Both(Shape("#E30A17", "M0,0 H18 V12 H0 Z"), Disc("#FFFFFF", 6.8, 6, 3), Disc("#E30A17", 7.6, 6, 2.4), Star("#FFFFFF", 11.4, 6, 1.6)),
        ["uk"] = Rows("#0057B7", "#FFD700"),
        ["vi"] = Both(Shape("#DA251D", "M0,0 H18 V12 H0 Z"), Star("#FFFF00", 9, 6.3, 3.8)),
        ["zh"] = Both(
            Shape("#EE1C25", "M0,0 H18 V12 H0 Z"), Star("#FFFF00", 4, 4, 2.4),
            Disc("#FFFF00", 7.6, 1.7, 0.6), Disc("#FFFF00", 9, 3.2, 0.6), Disc("#FFFF00", 9, 5.2, 0.6), Disc("#FFFF00", 7.6, 6.7, 0.6)),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    static LanguageFlag()
    {
        AffectsRender<LanguageFlag>(LanguageProperty);
        AutomationProperties.AccessibilityViewProperty.OverrideDefaultValue<LanguageFlag>(AccessibilityView.Raw); // the name beside it says the same
    }

    /// <summary>The language's two-letter code, "uk". One with no flag draws nothing.</summary>
    public string? Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    /// <summary>Whether the language has a flag most people know it by. Arabic, Hindi and others spoken under many flags have none.</summary>
    public static bool Has(string? language) => language is not null && Flags.ContainsKey(language);

    protected override Size MeasureOverride(Size availableSize) => new(FlagWidth, FlagHeight);

    public override void Render(DrawingContext context)
    {
        if (Language is not { } language || !Flags.TryGetValue(language, out var draw)) return;

        using (context.PushClip(new RoundedRect(new Rect(0, 0, FlagWidth, FlagHeight), 2))) draw(context);
        context.DrawRectangle(null, Edge, new Rect(0.5, 0.5, FlagWidth - 1, FlagHeight - 1), 1.5, 1.5);
    }

    private static ImmutableSolidColorBrush Brush(string color) => new(Color.Parse(color));

    private static Action<DrawingContext> Both(params Action<DrawingContext>[] layers) => context =>
    {
        foreach (var layer in layers) layer(context);
    };

    // Equal stripes, top to bottom.
    private static Action<DrawingContext> Rows(params string[] colors) => Stripes(colors, (i, n) => new Rect(0, FlagHeight * i / n, FlagWidth, FlagHeight / n));

    // Equal stripes, left to right.
    private static Action<DrawingContext> Columns(params string[] colors) => Stripes(colors, (i, n) => new Rect(FlagWidth * i / n, 0, FlagWidth / n, FlagHeight));

    private static Action<DrawingContext> Stripes(string[] colors, Func<int, int, Rect> place)
    {
        var brushes = Array.ConvertAll(colors, Brush);
        return context =>
        {
            for (var i = 0; i < brushes.Length; i++) context.FillRectangle(brushes[i], place(i, brushes.Length));
        };
    }

    // The Nordic cross, with a narrower one inside it where the flag has two.
    private static Action<DrawingContext> Cross(string field, string cross, string? inner = null)
    {
        const string lines = "M6.5,0 V12 M0,6 H18";
        var outer = Both(Shape(field, "M0,0 H18 V12 H0 Z"), Stroke(cross, inner is null ? 2.4 : 3.4, lines));
        return inner is null ? outer : Both(outer, Stroke(inner, 1.6, lines));
    }

    private static Action<DrawingContext> Shape(string color, string path)
    {
        var brush = Brush(color);
        Geometry? geometry = null; // a geometry belongs to the thread that makes it, so it waits for the first drawing
        return context => context.DrawGeometry(brush, null, geometry ??= StreamGeometry.Parse(path));
    }

    private static Action<DrawingContext> Stroke(string color, double width, string path)
    {
        var pen = new ImmutablePen(Brush(color), width);
        Geometry? geometry = null;
        return context => context.DrawGeometry(null, pen, geometry ??= StreamGeometry.Parse(path));
    }

    private static Action<DrawingContext> Disc(string color, double x, double y, double radius)
    {
        var brush = Brush(color);
        return context => context.DrawEllipse(brush, null, new Point(x, y), radius, radius);
    }

    private static Action<DrawingContext> Star(string color, double x, double y, double radius)
    {
        var points = Enumerable.Range(0, 10).Select(i =>
        {
            var (r, angle) = (i % 2 == 0 ? radius : radius * 0.4, Math.PI * (i / 5.0 - 0.5));
            return FormattableString.Invariant($"{x + r * Math.Cos(angle):0.###},{y + r * Math.Sin(angle):0.###}");
        });
        return Shape(color, "M" + string.Join(" L", points) + " Z");
    }
}
