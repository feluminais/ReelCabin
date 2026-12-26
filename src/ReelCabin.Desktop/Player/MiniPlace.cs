using Avalonia;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Player;

/// <summary>Where the small window goes, in the pixels of the screen it is on.</summary>
internal static class MiniPlace
{
    private const double Tall = 225;
    private const double MostWide = 480;
    private const double UsualShape = 16.0 / 9;

    /// <summary>The film's own shape, so there are no black bars around it.</summary>
    public static Size SizeOf(double? shape, double scale)
    {
        var wide = shape is { } known and > 0 ? known : UsualShape;
        var height = Math.Min(Tall, MostWide / wide);
        return new Size(Math.Round(height * wide * scale), Math.Round(height * scale));
    }

    public static PixelPoint At(PixelRect area, PixelSize size, int edge, ScreenCorner corner) => new(
        corner is ScreenCorner.TopLeft or ScreenCorner.BottomLeft ? area.X + edge : area.Right - size.Width - edge,
        corner is ScreenCorner.TopLeft or ScreenCorner.TopRight ? area.Y + edge : area.Bottom - size.Height - edge);

    public static ScreenCorner Nearest(PixelRect area, PixelPoint middle) => (middle.X < area.Center.X, middle.Y < area.Center.Y) switch
    {
        (true, true) => ScreenCorner.TopLeft,
        (false, true) => ScreenCorner.TopRight,
        (true, false) => ScreenCorner.BottomLeft,
        _ => ScreenCorner.BottomRight,
    };
}
