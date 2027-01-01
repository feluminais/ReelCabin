using System.Globalization;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// The words for a <see cref="MetadataProblem"/>, the same in the activity log and on every page: a short title for
/// what happened, and what to do about it or when it ends as a sentence of its own.
/// </summary>
public static class ProblemText
{
    public static string Name(ApiService service) => service switch
    {
        ApiService.Omdb => "OMDb",
        ApiService.Wikimedia => "Wikidata",
        _ => "TMDB",
    };

    /// <summary>"TMDB request limit reached", "No TMDB key", "OMDb rejected the key", "TMDB isn't answering", "TMDB refused the request", "Not found on TMDB" or "Offline".</summary>
    public static string Title(MetadataProblem problem)
    {
        var service = problem.Service is { } known ? Name(known) : null;
        return problem.Reason switch
        {
            UnavailableReason.RateLimited => service is null ? "Request limit reached" : $"{service} request limit reached",
            UnavailableReason.NoKey => $"No {service ?? "TMDB or OMDb"} key",
            UnavailableReason.KeyRejected => service is null ? "Key rejected" : $"{service} rejected the key",
            UnavailableReason.Offline => "Offline",
            UnavailableReason.NotFound => service is null ? "Not found" : $"Not found on {service}",
            UnavailableReason.Refused => $"{service ?? "The service"} refused the request",
            _ => $"{service ?? "The service"} isn't answering",
        };
    }

    /// <summary>What ends the problem: "Try again at 14:32.", "Check it in Settings.", "Connect to the internet."</summary>
    /// <param name="time">The clock a time is shown by. The system's when null.</param>
    /// <param name="ownKeys">False for a viewer, whose titles come with the owner's keys: a key problem then has no advice.</param>
    public static string? Advice(MetadataProblem problem, TimeProvider? time = null, bool ownKeys = true) => problem.Reason switch
    {
        UnavailableReason.RateLimited => problem.RetryAt is { } at ? $"Try again at {Clock(at, time)}." : "Try again later.",
        UnavailableReason.NoKey => ownKeys ? "Add one in Settings." : null,
        UnavailableReason.KeyRejected => ownKeys ? "Check it in Settings." : null,
        UnavailableReason.Offline => "Connect to the internet.",
        UnavailableReason.NotFound or UnavailableReason.Refused => null,
        _ => "Try again later.",
    };

    /// <summary>
    /// The problem as one line, for a place with a single text: the title and the advice, or for a missing key the
    /// action alone, "Add a TMDB or OMDb key in Settings".
    /// </summary>
    public static string Line(MetadataProblem problem, TimeProvider? time = null, bool ownKeys = true)
    {
        if (problem.Reason == UnavailableReason.NoKey && ownKeys)
        {
            return problem.Service switch
            {
                ApiService.Tmdb => "Add a TMDB key in Settings",
                ApiService.Omdb => "Add an OMDb key in Settings",
                _ => "Add a TMDB or OMDb key in Settings",
            };
        }

        return Advice(problem, time, ownKeys) is { } advice ? $"{Title(problem)}. {advice}" : Title(problem);
    }

    /// <summary>
    /// A local time of day, "14:32", with the date in front when it is another day: "2 Dec 14:32". Seconds round up
    /// to the next minute, so what waits for the time is over when the clock shows it.
    /// </summary>
    public static string Clock(DateTimeOffset at, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var whole = new DateTimeOffset(at.Ticks - at.Ticks % TimeSpan.TicksPerMinute, at.Offset);
        var local = TimeZoneInfo.ConvertTime(whole < at ? whole.AddMinutes(1) : whole, time.LocalTimeZone);
        var today = time.GetLocalNow().Date;
        return local.ToString(local.Date == today ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture);
    }
}
