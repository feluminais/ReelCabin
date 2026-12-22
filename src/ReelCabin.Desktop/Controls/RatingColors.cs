using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// The colours of the episode graph's cells. Each band's colour sits at the middle of its range and the colours blend
/// between them, so 7.9 and 8.0 look nearly alike while 7.0 and 9.0 stay far apart.
/// </summary>
public static class RatingColors
{
    // (rating, colour), lowest first: garbage, bad, average, good, great, awesome, absolute.
    private static readonly (double Rating, Color Color)[] Stops =
    [
        (3.0, Color.Parse("#6B3FA0")),
        (5.0, Color.Parse("#E5483B")),
        (6.5, Color.Parse("#F29B1D")),
        (7.5, Color.Parse("#F4CF40")),
        (8.5, Color.Parse("#2BB567")),
        (9.35, Color.Parse("#17753D")),
        (9.85, Color.Parse("#1E96F0")),
    ];

    private static readonly IBrush UnratedFill = new ImmutableSolidColorBrush(Color.Parse("#C9C6C0"));

    // Black and white text read equally well on a fill of this luminance. Lighter fills take black.
    private const double EvenLuminance = 0.179;

    // One brush per tenth from 0.0 to 10.0: ratings are coloured as they are drawn, to one decimal.
    private static readonly IBrush[] Fills = Enumerable.Range(0, 101).Select(i => (IBrush)new ImmutableSolidColorBrush(At(i / 10.0))).ToArray();
    private static readonly bool[] Darks = Enumerable.Range(0, 101).Select(i => Luminance(At(i / 10.0)) > EvenLuminance).ToArray();

    /// <summary>The fill of a rating, taken as it is drawn (one decimal). Null is unrated.</summary>
    public static IBrush Fill(double? rating) => rating is { } value ? Fills[Index(value)] : UnratedFill;

    /// <summary>Dark text on the light fills, white on the dark ones.</summary>
    public static bool DarkText(double? rating) => rating is not { } value || Darks[Index(value)];

    /// <summary>The blended colour of a rating, clamped to the lowest and highest stops.</summary>
    public static Color At(double rating)
    {
        if (rating <= Stops[0].Rating)
            return Stops[0].Color;
        for (var i = 1; i < Stops.Length; i++)
        {
            var (high, to) = Stops[i];
            if (rating > high)
                continue;
            var (low, from) = Stops[i - 1];
            var t = (rating - low) / (high - low);
            return Color.FromRgb(Mix(from.R, to.R, t), Mix(from.G, to.G, t), Mix(from.B, to.B, t));
        }

        return Stops[^1].Color;
    }

    private static int Index(double rating) => (int)Math.Clamp(Math.Round(rating * 10), 0, 100);

    private static byte Mix(byte from, byte to, double t) => (byte)Math.Round(from + (to - from) * t);

    // WCAG relative luminance.
    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }
}
