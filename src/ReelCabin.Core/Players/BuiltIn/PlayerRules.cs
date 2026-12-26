namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>
/// Choices the built-in player shares with the phone's: SmartSeek.kt, PlayerButtons.kt and PlayerControls.kt hold the same, and
/// tests/fixtures/player/player-spec.json checks both.
/// </summary>
public static class PlayerRules
{
    /// <summary>The speeds to choose from.</summary>
    public static readonly IReadOnlyList<double> Speeds = [0.5, 0.75, 1, 1.25, 1.5, 2];

    /// <summary>The next episode is offered this long before the end when nobody knows where the credits start.</summary>
    public static readonly TimeSpan NextEpisodeWindow = TimeSpan.FromSeconds(90);

    // A seek to a chapter can land a little before it.
    private const double ChapterSlackS = 0.25;
    private const double RestartChapterAfterS = 3;

    /// <summary>The number of the chapter playing at a place, from 0. -1 before the first.</summary>
    public static int ChapterAt(IReadOnlyList<PlayerChapter> chapters, TimeSpan at)
    {
        var index = -1;
        while (index + 1 < chapters.Count && chapters[index + 1].TimeS <= at.TotalSeconds + ChapterSlackS) index++;
        return index;
    }

    /// <summary>
    /// Where "Previous chapter" goes: the start of this one, or of the one before within its first seconds. Null before the first chapter.
    /// </summary>
    public static TimeSpan? PreviousChapter(IReadOnlyList<PlayerChapter> chapters, TimeSpan at)
    {
        var index = ChapterAt(chapters, at);
        if (index < 0) return null;
        var restarts = index == 0 || at.TotalSeconds - chapters[index].TimeS > RestartChapterAfterS;
        return TimeSpan.FromSeconds(chapters[restarts ? index : index - 1].TimeS);
    }

    /// <summary>Where the next chapter starts. Null in the last one.</summary>
    public static TimeSpan? NextChapter(IReadOnlyList<PlayerChapter> chapters, TimeSpan at)
    {
        var next = ChapterAt(chapters, at) + 1;
        return next < chapters.Count ? TimeSpan.FromSeconds(chapters[next].TimeS) : null;
    }
}
