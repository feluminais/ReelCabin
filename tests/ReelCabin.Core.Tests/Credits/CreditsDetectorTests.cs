using ReelCabin.Core.Credits;

namespace ReelCabin.Core.Tests.Credits;

public sealed class CreditsDetectorTests
{
    private const long Story = 1_000_000;
    private const long Text = 200_000;

    [Theory]
    [InlineData("End Credits")]
    [InlineData("Ending Credits")]
    [InlineData("closing_credits")]
    [InlineData("Credits")]
    [InlineData("12. Credits")]
    [InlineData("Кінцеві титри")]
    [InlineData("Продовження / Кінцеві титри")]
    [InlineData("Générique de fin")]
    [InlineData("Abspann")]
    [InlineData("ED")]
    [InlineData("Outro")]
    public void Decide_ChapterNamedAsTheCredits_StartsThere(string name)
    {
        var video = Video(1300, chapters: [new(0, "Part A"), new(1210, name), new(1290, "Preview")]);

        Assert.Equal(new CreditsAnswer(1210, CreditsMethod.NamedChapter, CreditsConfidence.High), Alone(video));
    }

    [Theory]
    [InlineData("Post-Credits Scene")]
    [InlineData("Scene after the credits")]
    [InlineData("Вступні титри")]
    [InlineData("Opening Credits")]
    [InlineData("A Happy Ending")]
    [InlineData("The End of Credit")]
    [InlineData("Red")]
    public void Decide_ChapterNamedAsSomethingElse_IsNotTheCredits(string name) =>
        Assert.Null(Alone(Video(1300, chapters: [new(0, "Part A"), new(600, "Part B"), new(1210, name)])));

    [Theory]
    [InlineData("Ending")]
    [InlineData("Outro")]
    public void Decide_FilmWithAChapterCalledEnding_IsNotTheCredits(string name) =>
        Assert.Null(Alone(Video(7000, chapters: [new(0, "1"), new(3000, "2"), new(6500, name)])));

    [Theory]
    [InlineData(5)] // the logos
    [InlineData(700)] // more than a quarter of an episode
    public void Decide_NamedChapterAtAnUnlikelyPlace_IsLeftOut(double beforeEnd) =>
        Assert.Null(Alone(Video(1300, chapters: [new(0, "1"), new(1300 - beforeEnd, "End Credits")])));

    [Fact]
    public void Decide_FilmWhoseRateFallsAtItsLastChapter_StartsThere()
    {
        var film = Video(7000, creditsAt: 6580, chapters: [new(0, ""), new(3000, ""), new(6580, "")]);

        Assert.Equal(new CreditsAnswer(6580, CreditsMethod.LastChapter, CreditsConfidence.High), Alone(film));
    }

    [Theory] // The Menu: the last shot runs six seconds into the last chapter
    [InlineData("", CreditsMethod.LastChapter)]
    [InlineData("End Credits", CreditsMethod.NamedChapter)]
    public void Decide_StoryRunsOnPastTheChapter_StartsWhereTheRateFalls(string name, CreditsMethod method)
    {
        var film = Video(7000, creditsAt: 6586, chapters: [new(0, "1"), new(3000, "2"), new(6580, name)]);

        Assert.Equal(new CreditsAnswer(6586, method, CreditsConfidence.High), Alone(film));
    }

    [Fact] // Bullet Train: the last chapter is five minutes of story
    public void Decide_FilmWhoseLastChapterIsAScene_HasNoAnswer() =>
        Assert.Null(Alone(Video(7600, chapters: [new(0, ""), new(3000, ""), new(6830, "")])));

    [Fact] // Captain America: the last chapter is the scene after the credits
    public void Decide_FilmWhoseLastChapterFollowsTheCredits_HasNoAnswer() =>
        Assert.Null(Alone(Video(7100, creditsAt: 6460, chapters: [new(0, ""), new(3000, ""), new(7026, "")], storyAgainAt: 7026)));

    [Fact]
    public void Decide_QuietEndInOneEpisodeAlone_IsNotGivenOut()
    {
        var answer = Alone(Video(1300, creditsAt: 1260));

        Assert.Equal(CreditsMethod.Quiet, answer?.Method);
        Assert.Equal(CreditsConfidence.Low, answer?.Confidence);
        Assert.InRange(answer!.StartS, 1260, 1265);
    }

    [Fact]
    public void Decide_QuietEndsAsLongAsEachOther_BackEachOtherUp()
    {
        var season = new[] { Video(1300, creditsAt: 1260), Video(1320, creditsAt: 1281), Video(1280, creditsAt: 1239), Video(1350, creditsAt: 1250) };

        var answers = Decide(season);

        Assert.Equal(
            [CreditsConfidence.High, CreditsConfidence.High, CreditsConfidence.High, CreditsConfidence.Low],
            answers.Select(a => a!.Confidence));
    }

    [Fact] // a quiet last shot reads as part of the credits
    public void Decide_CreditsThatSeemLongerThanTheRestOfTheSeason_StartAsLateAsTheOthers()
    {
        var season = new[] { Video(1300, creditsAt: 1260), Video(1320, creditsAt: 1280), Video(1280, creditsAt: 1240), Video(1350, creditsAt: 1308) };

        Assert.Equal([1260, 1280, 1240, 1310], Decide(season).Select(a => a!.StartS));
    }

    [Fact]
    public void Decide_QuietEndWithAChapterRightAfter_StartsAtTheChapter()
    {
        var answer = Alone(Video(1300, creditsAt: 1252, chapters: [new(0, ""), new(1258, "")]));

        Assert.Equal(1258, answer?.StartS);
        Assert.Equal(CreditsConfidence.High, answer?.Confidence);
    }

    [Fact]
    public void Decide_SomeoneStillSpeaksOverTheDark_StartsAfterTheLastLine()
    {
        var video = Video(1300, creditsAt: 1250) with { Lines = [new(1245, 1249), new(1255, 1258.5)] };

        Assert.Equal(1258.5, Alone(video)?.StartS);
    }

    [Fact]
    public void Decide_DarkSceneBeforeTheEnd_IsNotTheCredits() =>
        Assert.Null(Alone(Video(1300, creditsAt: 1150, storyAgainAt: 1200)));

    [Fact]
    public void Decide_SameEndInThreeEpisodes_StartsWhereItBegins()
    {
        // The credits take as much as the story, so only the cuts give them away.
        var season = new[] { WithEnding(1300, seed: 1), WithEnding(1310, seed: 2), WithEnding(1290, seed: 3) };

        var answers = Decide(season);

        Assert.All(answers, a => Assert.Equal((CreditsMethod.Repeat, CreditsConfidence.High), (a!.Method, a.Confidence)));
        Assert.All(answers.Zip(season), pair => Assert.Equal(pair.Second.DurationS - 90, pair.First!.StartS, 1));
    }

    [Fact] // MobLand: alike for longer than is compared, so where that begins isn't known
    public void Decide_SameEndLongerThanIsCompared_HasNoAnswer() =>
        Assert.All(Decide([WithEnding(1300, seed: 1, 300), WithEnding(1310, seed: 2, 300), WithEnding(1290, seed: 3, 300)]), Assert.Null);

    [Fact] // a fixed distance between keyframes makes every end look the same
    public void Decide_KeyframesAtAFixedDistance_AreNoRepeat() =>
        Assert.All(Decide([Video(1300), Video(1300), Video(1300), Video(1300)]), Assert.Null);

    [Fact]
    public void Decide_VideoWithNoKeyframesListed_HasNoAnswer() =>
        Assert.Null(Alone(new VideoIndex(1300, [], [], [])));

    private static CreditsAnswer? Alone(VideoIndex video) => Decide([video])[0];

    private static IReadOnlyList<CreditsAnswer?> Decide(IReadOnlyList<VideoIndex> season) =>
        CreditsDetector.Decide(season.Select(v => CreditsDetector.Measure(v, episode: true)).ToList());

    /// <summary>A keyframe every 2 seconds, and fewer bits from the credits on.</summary>
    private static VideoIndex Video(double durationS, double? creditsAt = null, ChapterMark[]? chapters = null, double? storyAgainAt = null)
    {
        var keys = new List<Keyframe>();
        long position = 0;
        for (double at = 0; at < durationS; at += 2)
        {
            keys.Add(new Keyframe(at, position));
            // The story swings around its usual rate. The credits hardly do.
            var text = at >= creditsAt && !(at >= storyAgainAt);
            position += text ? Text : (long)(Story * (1 + (0.4 * Math.Sin(at))));
        }

        return new VideoIndex(durationS, keys, [], chapters ?? []);
    }

    /// <summary>Cuts of its own, then the same ending as every other.</summary>
    private static VideoIndex WithEnding(double durationS, int seed, double endingS = 90)
    {
        var keys = new List<Keyframe>();
        var (story, ending) = (new Random(seed), new Random(99));
        long position = 0;
        for (double at = 0; at < durationS - endingS;)
        {
            keys.Add(new Keyframe(Math.Round(at, 3), position));
            position += story.Next(400_000, 1_600_000);
            at = Math.Min(durationS - endingS, at + 1 + (story.NextDouble() * 5));
        }

        for (var at = durationS - endingS; at < durationS;)
        {
            keys.Add(new Keyframe(Math.Round(at, 3), position));
            position += ending.Next(400_000, 1_600_000);
            at += 1 + (ending.NextDouble() * 5);
        }

        return new VideoIndex(durationS, keys, [], []);
    }
}
