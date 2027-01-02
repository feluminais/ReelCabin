namespace ReelCabin.Core.Playback;

/// <summary>When a file counts as watched.</summary>
public static class WatchRules
{
    /// <summary>
    /// A tracking player that closes sooner than this without ever reporting anything is treated as closed right
    /// after opening, not as a broken connection.
    /// </summary>
    public static readonly TimeSpan SilentGrace = TimeSpan.FromSeconds(15);

    /// <summary>How long a program that reports nothing is given to show its window.</summary>
    public static readonly TimeSpan ProgramOpens = TimeSpan.FromSeconds(3);

    // Minimum wall-clock time a player must stay open before "Did you finish?" is plausible, even near the end.
    private static readonly TimeSpan MinWatchToAsk = TimeSpan.FromSeconds(15);

    // When a file's duration isn't known, wait this long before asking "Did you finish?".
    private static readonly TimeSpan UnknownDurationMinWatch = TimeSpan.FromSeconds(30);

    // Fraction of remaining time (to the 90% watched mark) that must elapse before asking: lets 2x playback or
    // skipped intros/credits still trigger the prompt while filtering out quick previews and accidental opens.
    private const double MinRemainingFraction = 0.4;

    /// <summary>A position at or past 90% of the duration. An unknown duration (0 or less) is never watched.</summary>
    public static bool IsWatched(double positionS, double durationS) =>
        durationS > 0 && positionS * 10 >= durationS * 9;

    /// <summary>
    /// Whether the player's Ended event means the viewer saw the file out: the last known position is unknown, the
    /// duration is unknown, or the position is within 10% of the duration plus 15 s of the end. A player that stops
    /// early (VLC raises Ended when the user presses Stop) does not count.
    /// </summary>
    public static bool EndedCountsAsWatched(double? lastPositionS, double durationS)
    {
        if (lastPositionS is not { } position || durationS <= 0) return true;
        return durationS - position <= durationS * 0.1 + 15;
    }

    /// <summary>
    /// Whether the player stayed open long enough for the viewer to plausibly have finished the file, given where
    /// playback started and the file's duration. Used when progress wasn't reported, so an instant close or brief
    /// peek doesn't ask "Did you finish?".
    /// </summary>
    public static bool CouldHaveFinished(TimeSpan elapsed, double startPositionS, double durationS)
    {
        if (elapsed < MinWatchToAsk) return false;
        if (durationS <= 0) return elapsed >= UnknownDurationMinWatch;

        var remainingS = Math.Max(0, durationS * 0.9 - Math.Max(0, startPositionS));
        var neededS = Math.Max(MinWatchToAsk.TotalSeconds, remainingS * MinRemainingFraction);
        return elapsed.TotalSeconds >= neededS;
    }
}
