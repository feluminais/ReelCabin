using System.Text.RegularExpressions;

namespace ReelCabin.Core.Credits;

/// <summary>
/// Finds where the closing credits start from a video's index alone: its chapters, the bit rate near its end, and for a
/// show the end that its episodes share. A time that is too early would give away an ending, so where a sign is unsure
/// this takes the later time, or gives a low confidence.
/// </summary>
public static partial class CreditsDetector
{
    // From this length on it is a film, whose credits run for minutes.
    private const double FilmS = 70 * 60;

    private const double ShortestNamedS = 15;
    private const double ShortestS = 20;
    private const double ShortestFilmS = 90;
    private const double LongestEpisodeS = 300;
    private const double LongestFilmS = 20 * 60;

    // At a chapter that starts the credits the bit rate falls to this share of what it was or less.
    private const double DropShare = 0.55;

    // How far the last shot can run on into that chapter.
    private const double RunsOnS = 30;

    // Credits on black take 5 to 45% of the usual bit rate, and hardly any story stays that low.
    private const double QuietShare = 0.5;
    private const double RareShare = 0.03;
    private const double RareFloor = 0.3;

    // The logos after the credits.
    private const double LogosS = 20;

    // A picture between two cards.
    private const double HoleS = 4;

    private const double ShortestQuietS = 12;

    // How far a chapter may be from the start the other signs give to be the exact time of it.
    private const double ChapterBeforeS = 3;
    private const double ChapterAfterS = 15;

    // How many episodes on either side are compared, and how many of them have to agree.
    private const int Neighbours = 4;
    private const int Agreeing = 2;
    private const double SameStartS = 3;

    // An answer nothing in the file backs up counts when the credits of this many episodes are as long.
    private const int SameLength = 3;
    private const double SameLengthS = 4;

    /// <summary>Reads the signs of one video. <paramref name="episode"/>: it is one of a show, so it can be compared.</summary>
    public static CreditsMeasurement Measure(VideoIndex index, bool episode)
    {
        ArgumentNullException.ThrowIfNull(index);

        var rate = BitRate.Of(index);
        var near = index.Chapters.Select(c => c.StartS).Where(s => index.DurationS - s is > 0 and <= LongestFilmS + ChapterAfterS).ToList();
        return new CreditsMeasurement(
            index.DurationS, Named(index, rate), rate is null ? null : Dropped(index, rate), rate is null ? null : Quiet(index, rate), near,
            episode ? EndPattern.Of(index) : null);
    }

    /// <summary>
    /// The answers for the episodes of one season, or for a film alone. They are decided together because one episode's
    /// ending backs up another's.
    /// </summary>
    /// <param name="season">In the order they are watched.</param>
    /// <returns>One for each, in the same order. Null where nothing points to the credits.</returns>
    public static IReadOnlyList<CreditsAnswer?> Decide(IReadOnlyList<CreditsMeasurement> season)
    {
        ArgumentNullException.ThrowIfNull(season);

        var answers = season.Select((_, i) => Decide(season, i)).ToList();
        var lengths = answers.Select((a, i) => a is null ? (double?)null : season[i].DurationS - a.StartS).OfType<double>().ToList();
        return answers.Select((a, i) => a is { Confidence: CreditsConfidence.Low } ? BackedUp(a, season[i].DurationS, lengths) : a).ToList();
    }

    // Credits that seem longer than the season's start in a quiet last shot, so the length the others have is taken.
    private static CreditsAnswer BackedUp(CreditsAnswer answer, double durationS, List<double> lengths)
    {
        var alike = lengths.Where(l => Math.Abs(l - (durationS - answer.StartS)) <= SameLengthS).ToList();
        return alike.Count < SameLength
            ? answer
            : answer with { StartS = Math.Max(answer.StartS, durationS - BitRate.Median(alike)), Confidence = CreditsConfidence.High };
    }

    private static CreditsAnswer? Decide(IReadOnlyList<CreditsMeasurement> season, int at)
    {
        var video = season[at];
        if (video.Named is { } named) return new CreditsAnswer(named, CreditsMethod.NamedChapter, CreditsConfidence.High);
        if (video.Dropped is { } dropped) return new CreditsAnswer(dropped, CreditsMethod.LastChapter, CreditsConfidence.High);

        var (start, method) = Repeated(season, at) is { } repeated ? (repeated, CreditsMethod.Repeat) : (video.Quiet, CreditsMethod.Quiet);
        if (start is not { } from) return null;

        var chapter = video.Chapters.Where(c => c >= from - ChapterBeforeS && c <= from + ChapterAfterS).Cast<double?>().FirstOrDefault();
        var answer = chapter ?? from;
        return video.DurationS - answer < Shortest(video.DurationS)
            ? null
            : new CreditsAnswer(answer, method, chapter is null ? CreditsConfidence.Low : CreditsConfidence.High);
    }

    private static double Shortest(double durationS) => durationS >= FilmS ? ShortestFilmS : ShortestS;

    private static double Longest(double durationS) => durationS >= FilmS ? LongestFilmS : LongestEpisodeS;

    // The start that the most neighbours share, and the later one of two with as many.
    private static double? Repeated(IReadOnlyList<CreditsMeasurement> season, int at)
    {
        if (season[at].Pattern is not { } own) return null;

        var starts = new List<double>();
        for (var i = Math.Max(0, at - Neighbours); i <= Math.Min(season.Count - 1, at + Neighbours); i++)
        {
            if (i != at && season[i].Pattern is { } other && own.RepeatedIn(other) is { } left) starts.Add(season[at].DurationS - left);
        }

        return starts.Select(s => (Start: s, Count: starts.Count(o => Math.Abs(o - s) <= SameStartS)))
            .Where(s => s.Count >= Agreeing)
            .OrderByDescending(s => s.Count).ThenByDescending(s => s.Start)
            .Select(s => (double?)s.Start).FirstOrDefault();
    }

    private static double? Named(VideoIndex index, BitRate? rate) => index.Chapters
        .Where(c => (CreditsName().IsMatch(c.Name) || (index.DurationS < FilmS && EndingName().IsMatch(c.Name))) && !SceneName().IsMatch(c.Name))
        .Where(c => index.DurationS - c.StartS >= ShortestNamedS
            && index.DurationS - c.StartS <= Math.Min(LongestFilmS, index.DurationS / 4))
        .Select(c => (double?)(rate is null ? c.StartS : AfterTheStory(c.StartS, rate))).FirstOrDefault();

    // The last chapter alone can be the last scene, or a scene after the credits.
    private static double? Dropped(VideoIndex index, BitRate rate)
    {
        if (index.Chapters.Count < 3) return null;

        var start = index.Chapters[^1].StartS;
        var left = index.DurationS - start;
        if (left < Shortest(index.DurationS) || left > Math.Min(LongestFilmS, index.DurationS / 5)) return null;

        return rate.Between(start - 60, start) is { } before
            && rate.Between(start + 3, Math.Min(start + 90, index.DurationS - 5)) is { } after
            && after <= rate.Usual * DropShare && after <= before * DropShare
                ? AfterTheStory(start, rate)
                : null;
    }

    // A chapter can be set some seconds early, with the last shot still running. The credits start where the bit rate
    // falls. When it doesn't fall, they run over a picture, and the chapter is the only sign.
    private static double AfterTheStory(double chapter, BitRate rate)
    {
        var limit = Math.Min(rate.Usual, rate.Between(chapter - 60, chapter) ?? rate.Usual) * DropShare;
        var start = chapter;
        foreach (var stretch in rate.Stretches.Where(s => s.FromS >= chapter - 1 && s.FromS < chapter + RunsOnS))
        {
            if (stretch.Rate <= limit) return start;
            start = stretch.ToS;
        }

        return chapter;
    }

    // Walks back from the end, so that a start it can't be sure of comes out late.
    private static double? Quiet(VideoIndex index, BitRate rate)
    {
        var limit = Math.Min(rate.Usual * QuietShare, Math.Max(rate.Quantile(RareShare), rate.Usual * RareFloor));
        var all = rate.Stretches;
        var last = all.Count - 1;
        while (last >= 0 && all[last].Rate > limit) last--;
        if (last < 0 || index.DurationS - all[last].ToS > LogosS) return null;

        int? first = null;
        var levels = new List<double>();
        double hole = 0;
        for (var i = last; i >= 0 && index.DurationS - all[i].FromS <= Longest(index.DurationS); i--)
        {
            var level = levels.Count > 0 ? BitRate.Median(levels) : all[i].Rate;
            if (all[i].Rate <= limit && all[i].Rate <= Math.Max(level * 2.2, rate.Usual * 0.12))
            {
                first = i;
                levels.Add(all[i].Rate);
                hole = 0;
            }
            else if ((hole += all[i].LengthS) > HoleS)
            {
                break;
            }
        }

        if (first is not { } at || all[last].ToS - all[at].FromS < ShortestQuietS) return null;

        var start = all[at].FromS;
        var quiet = BitRate.Median(levels);
        if (all[at].Rate > quiet * 1.4)
        {
            // The story goes on into this stretch. How long follows from how much more it takes than the rest.
            var before = all.Where(s => s.FromS >= start - 20 && s.FromS < start).Select(s => s.Rate).ToList();
            var story = Math.Max(before.Count > 0 ? BitRate.Median(before) : 0, quiet * 2);
            start += Math.Min(1, (all[at].Rate - quiet) / (story - quiet)) * all[at].LengthS;
        }

        // Someone still speaks over the dark.
        foreach (var line in index.Lines)
        {
            if (line.StartS >= start - 1 && line.StartS <= start + 20 && line.EndS > start && index.DurationS - line.EndS > ShortestQuietS)
                start = line.EndS;
        }

        return start;
    }

    // Whole phrases, wherever they stand in the name, and single words only as the whole name: "A Happy Ending" is a scene.
    [GeneratedRegex(
        @"\b(end(ing)?|closing)[\s_-]*credits?\b|кінцеві\s+титри|(финальные|конечные)\s+титры|générique\s+de\s+fin|créditos\s+fina(les|is)|titoli\s+di\s+coda|napisy\s+końcowe"
        + @"|^[\W\d]*(credits?|титри|титры|abspann|générique|créditos|エンドロール|エンドクレジット)\W*\d*\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CreditsName();

    // What anime calls them. In a film these can name its last scene.
    [GeneratedRegex(
        @"^[\W\d]*(ed|ending|outro|エンディング)\W*\d*\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EndingName();

    // A scene before, between or after the credits.
    [GeneratedRegex(
        @"\b(pre|mid|post|before|after|scene)\b|після|после|сцена",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SceneName();
}
