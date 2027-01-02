using System.Globalization;

namespace ReelCabin.Core.Library;

/// <summary>How soon an episode comes out, in the words of Home's Upcoming row.</summary>
public static class AirDay
{
    /// <summary>
    /// "Today", "Tomorrow", the weekday for the rest of the week ahead, and from a week on, when the weekday would be
    /// today's again, the date.
    /// </summary>
    public static string Text(DateOnly day, DateOnly today) => (day.DayNumber - today.DayNumber) switch
    {
        0 => "Today",
        1 => "Tomorrow",
        > 1 and < 7 => day.ToString("dddd", CultureInfo.InvariantCulture),
        _ => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
    };
}
