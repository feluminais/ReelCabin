using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// A small square in the colours of a theme, in bands sized by how much of the app each one covers: the page, the panels,
/// the accent and one highlight. The theme that follows Windows shows its light bands above its dark ones.
/// </summary>
public sealed class ThemeTile : Control
{
    public static readonly StyledProperty<string?> ThemeIdProperty = AvaloniaProperty.Register<ThemeTile, string?>(nameof(ThemeId));

    static ThemeTile() => AffectsRender<ThemeTile>(ThemeIdProperty);

    public ThemeTile() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    /// <summary>The id a theme is saved under (Appearance); any id it does not know is the theme that follows Windows.</summary>
    public string? ThemeId
    {
        get => GetValue(ThemeIdProperty);
        set => SetValue(ThemeIdProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;

        // Square corners and bands inside the outline: at tile size a rounded corner or an outline drawn over the
        // bands would hide the narrow highlight band at the edge.
        var tile = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var inside = tile.Deflate(1);
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var theme = Appearance.Resolve(ThemeId);
        if (theme == ThemeVariant.Default)
        {
            var middle = Snap(inside.Top + inside.Height / 2, scale);
            Draw(context, inside, scale, ThemeVariant.Light, inside.Top, middle - inside.Top);
            Draw(context, inside, scale, ThemeVariant.Dark, middle, inside.Bottom - middle);
        }
        else
        {
            Draw(context, inside, scale, theme, inside.Top, inside.Height);
        }

        // An edge in the colours of the theme that is on, so a black tile still shows on a dark list.
        if (Brush("ButtonBorderBrush", ActualThemeVariant) is { } edge)
            context.DrawRectangle(null, new Pen(edge, 1), tile.Deflate(0.5));
    }

    // Equal thirds for page, accent, and one genuinely distinct contrast colour (text ink or distinct highlight).
    private static readonly double[] Bands = [1.0 / 3, 1.0 / 3, 1.0 / 3];

    // Band edges fall on whole screen pixels, also at 125% or 150%, so no blended sliver shows between two colours.
    private static void Draw(DrawingContext context, Rect area, double scale, ThemeVariant theme, double top, double height)
    {
        var left = area.Left;
        var covered = 0.0;
        foreach (var (brush, part) in Colours(theme).Zip(Bands))
        {
            covered += part;
            var right = Snap(area.Left + area.Width * covered, scale);
            if (brush is not null && right > left) context.FillRectangle(brush, new Rect(left, top, right - left, height));
            left = right;
        }
    }

    internal static IBrush?[] Colours(ThemeVariant theme)
    {
        var accent = Brush("AccentBrush", theme);
        var nav = Brush("NavIndicatorBrush", theme);
        var third = DistinctHue(nav, accent) ? nav : Brush("SystemControlForegroundBaseHighBrush", theme);
        return [Brush("PageBrush", theme), accent, third];
    }

    private static bool DistinctHue(IBrush? a, IBrush? b)
    {
        if (a is not ISolidColorBrush x || b is not ISolidColorBrush y) return false;
        if (!TryHue(x.Color, out var hueA) || !TryHue(y.Color, out var hueB)) return false;

        var diff = Math.Abs(hueA - hueB);
        if (diff > 180) diff = 360 - diff;
        return diff >= 35;
    }

    private static bool TryHue(Color c, out double hue)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var chroma = max - min;
        if (chroma < 0.15)
        {
            hue = 0;
            return false;
        }

        var sector = max == r ? (g - b) / chroma : max == g ? (b - r) / chroma + 2 : (r - g) / chroma + 4;
        hue = ((sector * 60) % 360 + 360) % 360;
        return true;
    }

    private static double Snap(double value, double scale) => Math.Round(value * scale) / scale;

    private static IBrush? Brush(string key, ThemeVariant theme) =>
        Application.Current?.TryGetResource(key, theme, out var found) == true ? found as IBrush : null;
}
