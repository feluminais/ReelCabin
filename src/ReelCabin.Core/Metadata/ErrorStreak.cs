namespace ReelCabin.Core.Metadata;

/// <summary>
/// Tells a background run when to stop asking: at once when the source cannot be asked at all, and after
/// <see cref="Most"/> errors in a row, when it is the source that is down and not one entry it fails on.
/// </summary>
internal sealed class ErrorStreak
{
    public const int Most = 3;

    private int _errors;

    /// <summary>The source answered.</summary>
    public void Answered() => _errors = 0;

    /// <summary>Whether to stop after the last request.</summary>
    /// <param name="problem">How it ended. Null when it was answered.</param>
    public bool Ends(MetadataProblem? problem)
    {
        if (problem is null || problem.Reason == UnavailableReason.NotFound)
        {
            Answered();
            return false;
        }

        return !problem.IsAboutOneEntry || ++_errors >= Most;
    }
}
