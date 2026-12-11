using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Why a match can't be fixed right now, in the words the title page and the Needs review page both use.</summary>
internal static class MatchProblems
{
    public const string NoKey = "Add a TMDB or OMDb key in Settings";
    public const string KeyRejected = "TMDB rejected the key. Check it in Settings.";
    private const string Offline = "Connect to the internet to fix this match";

    /// <summary>What stands in the way of a fix made by hand according to the status bar's state. Null when the service should answer.</summary>
    public static string? Of(StatusSnapshot status) => status switch
    {
        { KeyState: KeyState.Missing } => NoKey,
        { KeyState: KeyState.Rejected } and not { HasOmdbKey: true, RatingsKeyState: KeyState.Ok } => KeyRejected,
        { Online: false } => Offline,
        _ => null,
    };

    /// <summary>
    /// What stands in the way of matching automatically. That is identification's work, so whatever its queue waits
    /// for (the request limit, a service that isn't answering) holds a new search up as well.
    /// </summary>
    public static string? OfAutomatic(StatusSnapshot status) =>
        Of(status) ?? (status.IdentificationPause is { } pause ? Of(pause) : null);

    /// <summary>What went wrong when the service did not answer a fix.</summary>
    public static string Of(MetadataProblem problem) =>
        problem.Reason == UnavailableReason.Offline ? Offline : ProblemText.Line(problem);
}
