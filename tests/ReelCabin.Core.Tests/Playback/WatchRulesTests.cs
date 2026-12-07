using ReelCabin.Core.Playback;

namespace ReelCabin.Core.Tests.Playback;

public sealed class WatchRulesTests
{
    [Theory]
    [InlineData(5400, 6000, true)]
    [InlineData(5399, 6000, false)]
    [InlineData(6000, 6000, true)]
    [InlineData(0, 6000, false)]
    [InlineData(100, 0, false)] // unknown duration
    public void IsWatched_NinetyPercent(double position, double duration, bool expected) =>
        Assert.Equal(expected, WatchRules.IsWatched(position, duration));

    [Theory]
    [InlineData(5385.0, 6000, true)]  // 10% + 15 s from the end
    [InlineData(5384.0, 6000, false)]
    [InlineData(600.0, 6000, false)]  // stopped early
    [InlineData(40.0, 60, true)]      // a clip: 10% + 15 s is 21 s of its 60
    [InlineData(30.0, 60, false)]
    [InlineData(100.0, 0, true)]      // no duration known
    public void EndedCountsAsWatched_OnlyNearTheEnd(double position, double duration, bool expected) =>
        Assert.Equal(expected, WatchRules.EndedCountsAsWatched(position, duration));

    [Fact]
    public void EndedCountsAsWatched_NoPositionKnown() => Assert.True(WatchRules.EndedCountsAsWatched(null, 6000));

    [Theory]
    [InlineData(0, 0, 6000, false)]      // instant close
    [InlineData(14, 0, 6000, false)]     // quick close
    [InlineData(300, 0, 6000, false)]    // 5 min of a 100-min film
    [InlineData(2159, 0, 6000, false)]   // just under 40% of remaining 5400 s
    [InlineData(2160, 0, 6000, true)]    // 40% of remaining 5400 s (e.g. fast playback / skipped parts)
    [InlineData(5400, 0, 6000, true)]    // watched in real time
    [InlineData(14, 5390, 6000, false)]  // even 10 s from 90%, closing under 15 s is still an instant close
    [InlineData(15, 5390, 6000, true)]   // resumed near the end and stayed 15 s
    [InlineData(79, 5200, 6000, false)]  // 200 s left to 90% -> needs 80 s
    [InlineData(80, 5200, 6000, true)]
    [InlineData(14, 0, 0, false)]        // unknown duration, quick close
    [InlineData(29, 0, 0, false)]        // unknown duration, under 30 s
    [InlineData(30, 0, 0, true)]         // unknown duration, 30 s or more
    [InlineData(-5, 0, 0, false)]        // negative elapsed never counts
    public void CouldHaveFinished_UsesElapsedTimeAndRemainingLength(double elapsedS, double startS, double durationS, bool expected) =>
        Assert.Equal(expected, WatchRules.CouldHaveFinished(TimeSpan.FromSeconds(elapsedS), startS, durationS));
}
