using System.Globalization;

namespace ReelCabin.Desktop.Player;

/// <summary>When the film ends, as Windows writes the time.</summary>
/// <param name="At">The time to show.</param>
/// <param name="Other">The time with the credits, or without them, whichever <paramref name="At"/> isn't. Null when they are the same.</param>
/// <param name="LeavesCredits"><paramref name="At"/> is where the credits start.</param>
public readonly record struct EndTime(string At, string? Other, bool LeavesCredits)
{
    /// <param name="now">The time on the PC's clock.</param>
    /// <param name="at">Where the film is.</param>
    /// <param name="length">How long the film is.</param>
    /// <param name="speed">1 is normal.</param>
    /// <param name="creditsS">Where the credits start. Null when that isn't known.</param>
    /// <param name="leaveCredits">Leave them out when they are known. Once they run, the end is all that is left.</param>
    /// <param name="culture">Whose clock it is written for.</param>
    public static EndTime Of(DateTime now, TimeSpan at, TimeSpan length, double speed, double? creditsS, bool leaveCredits, CultureInfo culture)
    {
        var end = Clock(length.TotalSeconds);
        if (creditsS is not { } start || start <= at.TotalSeconds || start >= length.TotalSeconds) return new(end, null, false);

        var credits = Clock(start);
        return leaveCredits ? new(credits, end, true) : new(end, credits, false);

        string Clock(double place) =>
            now.AddSeconds(Math.Max(0, place - at.TotalSeconds) / speed).ToString("t", culture);
    }

    public string Text => $"Ends at {At}";

    public string? Tip => Other is null ? null : LeavesCredits ? $"{Other} with credits" : $"{Other} without credits";
}
