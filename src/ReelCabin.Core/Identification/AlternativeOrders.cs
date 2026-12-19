using System.Globalization;
using System.Text.RegularExpressions;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Identification;

/// <summary>
/// Places a file whose numbers do not fit the season they name: a release that numbers an arc as its own season
/// ("Bleach Sennen Kessen-hen S01E01" is TMDB's S2E1), a part folder that starts again at 1 ("... війна 3 - 01" is
/// S2E27), or an episode past the season's end that an episode group lists ("S04 E29" is the special S0E36).
/// </summary>
/// <remarks>
/// Aired order stays the default. Another season needs two independent clues: its name in the file's folders or
/// title (in any language), a year inside its run and outside the named season's, or a part mapping that an episode
/// group and the season's broadcast blocks (cours) agree on. Every reading that fits is collected: identical answers
/// from several orders count once, and two different answers send the file to review.
/// </remarks>
internal static partial class AlternativeOrders
{
    /// <summary>A pause this long between two air dates ends a broadcast block (cour).</summary>
    private const int CourGapDays = 60;

    /// <summary>The fewest letters a season's own words need before they count as its name in a folder.</summary>
    private const int MinNameLetters = 5;

    public enum Verdict { None, Found, Ambiguous }

    public sealed record Result(Verdict Verdict, IReadOnlyList<EpisodeDetails> Episodes, string? Reason = null)
    {
        public static Result None { get; } = new(Verdict.None, []);
        public static Result Ambiguous { get; } = new(Verdict.Ambiguous, []);
    }

    [Flags]
    private enum Support { None = 0, Direct = 1, Order = 2, Cour = 4 }

    [GeneratedRegex(@"\b(?:part|pt|cour)\s*0*(?<n>\d{1,2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex NamedPart();

    [GeneratedRegex(@"^(?<before>.*\S)\s+0*(?<n>\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingNumber();

    private static readonly HashSet<string> SeasonWords =
        new(["s", "season", "series", "staffel", "saison", "temporada", "stagione", "сезон", "volume", "vol"], StringComparer.Ordinal);

    /// <summary>
    /// True when the file's numbers give a reason to look at other orders: its season is missing, a number is past
    /// the season's end, its folders or title name a part, or its year lies outside the season's run (a year that is
    /// the show's own start year says nothing).
    /// </summary>
    public static bool Triggered(ParsedMedia parsed, SeasonDetails? own, EpisodeContext context)
    {
        if (parsed.Episodes.Count == 0) return false;
        if (own is null || parsed.Episodes.Any(n => own.Episodes.All(e => e.Number != n))) return true;
        if (PartOf(parsed, context) is not null) return true;

        return YearOf(parsed, context) is { } year && Run(own) is { } run && !Within(run, year);
    }

    public static async Task<Result> ResolveAsync(
        ParsedMedia parsed, SeasonDetails? own, Func<int, Task<SeasonDetails?>> season, ShowNumbering numbering,
        EpisodeContext context)
    {
        var ownNumber = parsed.Season ?? 1;
        var texts = Texts(parsed, context);
        var showWords = Words(context.ShowName ?? "").ToHashSet(StringComparer.Ordinal);

        var named = numbering.Seasons
            .Where(s => s.Names.Any(n => Names(n, s.Season, showWords, texts, parsed)))
            .Select(s => s.Season)
            .Distinct()
            .ToList();
        var others = named.Where(s => s != ownNumber).ToList();

        // Two other seasons named, or the file's own season named too: the names say nothing certain.
        if (others.Count > 1 || (others.Count == 1 && named.Contains(ownNumber))) return Result.None;

        var target = others.Count == 1 ? others[0] : ownNumber;
        var targetSeason = target == ownNumber ? own : await season(target).ConfigureAwait(false);
        if (targetSeason is null) return Result.None;

        var part = PartOf(parsed, context);
        var sources = Partitions(targetSeason, numbering);
        var keys = new List<EpisodeKey>();
        var support = Support.None;
        foreach (var number in parsed.Episodes.Distinct())
        {
            var readings = Readings(number, part, targetSeason, sources);
            var distinct = readings.Select(r => r.Key).Distinct().ToList();
            if (distinct.Count == 0) return Result.None;
            if (distinct.Count > 1) return Result.Ambiguous;

            keys.Add(distinct[0]);
            support |= readings.Aggregate(Support.None, (all, r) => all | r.Support);
        }

        var episodes = new List<EpisodeDetails>();
        foreach (var key in keys)
        {
            var holder = key.Season == targetSeason.Season ? targetSeason : await season(key.Season).ConfigureAwait(false);
            if (holder?.Episodes.FirstOrDefault(e => e.Number == key.Number) is not { } episode) return Result.None;
            episodes.Add(episode);
        }

        var year = YearOf(parsed, context);
        var mapped = support.HasFlag(Support.Order) && support.HasFlag(Support.Cour);
        if (target == ownNumber)
        {
            // The plain number: nothing for this lookup to change.
            if (support == Support.Direct) return Result.None;

            var aired = year is { } y && episodes.All(e => e.AirDate is { } at && Math.Abs(at.Year - y) <= 1);
            if (!mapped && !aired) return Result.None;
            return Found(episodes, mapped
                ? $"Part {part}: the show's episode groups and air dates agree"
                : "Numbered past the season's end, and listed in one of the show's episode groups");
        }

        var inRun = year is { } fileYear && Run(targetSeason) is { } targetRun && Within(targetRun, fileYear)
                    && (own is null || Run(own) is not { } ownRun || !Within(ownRun, fileYear));
        var clues = 1 + (inRun ? 1 : 0) + (mapped ? 1 : 0);
        if (clues < 2) return Result.None;

        var why = new List<string> { "the folder or title names it" };
        if (inRun) why.Add($"{year} falls in its run");
        if (mapped) why.Add($"part {part} by episode groups and air dates");
        return Found(episodes, $"Season {target}: {string.Join(", ", why)}");
    }

    private static Result Found(List<EpisodeDetails> episodes, string reason) =>
        new(Verdict.Found, [.. episodes.OrderBy(e => e.Season).ThenBy(e => e.Number)], reason);

    /// <summary>
    /// Every episode the number can be in the season: itself when the season has it (and it lies in the named part),
    /// the episode at that place in the named part (numbering that starts again in each part), and past the season's
    /// end the episode at that place in an order that lists more for the season.
    /// </summary>
    private static List<(EpisodeKey Key, Support Support)> Readings(
        int number, int? part, SeasonDetails season, IReadOnlyList<(Support Kind, IReadOnlyList<IReadOnlyList<EpisodeKey>> Parts)> sources)
    {
        var readings = new List<(EpisodeKey, Support)>();
        var own = season.Episodes.Any(e => e.Number == number) ? new EpisodeKey(season.Season, number) : (EpisodeKey?)null;

        if (own is { } key)
        {
            var splitting = part is { } p ? sources.Where(s => s.Parts.Count >= p).ToList() : [];
            if (splitting.All(s => s.Parts[part!.Value - 1].Contains(key))) readings.Add((key, Support.Direct));
        }

        if (part is { } named && named > 1)
        {
            foreach (var (kind, parts) in sources)
            {
                if (parts.Count >= named && number <= parts[named - 1].Count) readings.Add((parts[named - 1][number - 1], kind));
            }
        }

        if (own is null)
        {
            foreach (var (kind, parts) in sources.Where(s => s.Kind == Support.Order))
            {
                var all = parts.SelectMany(p => p).ToList();
                if (number <= all.Count) readings.Add((all[number - 1], kind));
            }
        }

        return readings;
    }

    /// <summary>
    /// The ways the season is split into parts: each episode group's parts that hold mostly this season's episodes,
    /// and the season's broadcast blocks when it has more than one.
    /// </summary>
    private static List<(Support Kind, IReadOnlyList<IReadOnlyList<EpisodeKey>> Parts)> Partitions(
        SeasonDetails season, ShowNumbering numbering)
    {
        var sources = new List<(Support, IReadOnlyList<IReadOnlyList<EpisodeKey>>)>();
        foreach (var order in numbering.Orders)
        {
            // Story arcs and disc volumes cut a season elsewhere than its broadcast parts: "Part 2" is neither.
            if (order.Type is StoryArcOrder or DvdOrder && SplitsSeason(order, season.Season)) continue;

            var parts = order.Parts
                .Where(p => p.Episodes.Count(e => e.Season == season.Season) * 2 > p.Episodes.Count)
                .Select(p => p.Episodes)
                .ToList();
            if (parts.Count > 0) sources.Add((Support.Order, parts));
        }

        var cours = Cours(season);
        if (cours.Count > 1) sources.Add((Support.Cour, cours));
        return sources;
    }

    /// <summary>TMDB's episode group types whose parts are story arcs and disc volumes.</summary>
    private const int DvdOrder = 3;
    private const int StoryArcOrder = 5;

    private static bool SplitsSeason(EpisodeOrder order, int season) =>
        order.Parts.Count(p => p.Episodes.Count(e => e.Season == season) * 2 > p.Episodes.Count) > 1;

    private static List<IReadOnlyList<EpisodeKey>> Cours(SeasonDetails season)
    {
        var dated = season.Episodes.Where(e => e.AirDate is not null).OrderBy(e => e.AirDate).ThenBy(e => e.Number).ToList();
        if (dated.Count != season.Episodes.Count) return [];

        var cours = new List<IReadOnlyList<EpisodeKey>>();
        var current = new List<EpisodeKey>();
        DateOnly? last = null;
        foreach (var episode in dated)
        {
            if (last is { } previous && episode.AirDate!.Value.DayNumber - previous.DayNumber > CourGapDays)
            {
                cours.Add(current);
                current = [];
            }

            current.Add(new EpisodeKey(episode.Season, episode.Number));
            last = episode.AirDate;
        }

        cours.Add(current);
        return cours;
    }

    /// <summary>
    /// A season's name is in the file's folders or title: its own words (the show's name taken out) appear in that
    /// order, or the title's own words all appear in the name. A name that only says "Season 2" in some language
    /// counts for nothing.
    /// </summary>
    private static bool Names(string name, int seasonNumber, HashSet<string> showWords, List<List<string>> texts, ParsedMedia parsed)
    {
        var words = Words(name).Where(w => !showWords.Contains(w)).ToList();
        var letters = words.Where(w => !IsNumber(w)).ToList();
        if (letters.Count == 0 || letters.Sum(w => w.Length) < MinNameLetters) return false;
        if (words.Any(w => IsNumber(w) && int.Parse(w, CultureInfo.InvariantCulture) == seasonNumber) && letters.Count <= 2) return false;
        if (letters.All(SeasonWords.Contains)) return false;

        if (texts.Any(t => ContainsRun(t, words))) return true;

        var title = Words(parsed.Title).Where(w => !showWords.Contains(w) && !IsNumber(w)).ToList();
        return title.Count >= 2 && title.All(words.Contains);
    }

    private static bool ContainsRun(List<string> text, List<string> run)
    {
        for (var i = 0; i + run.Count <= text.Count; i++)
        {
            if (run.Select((w, j) => text[i + j] == w).All(x => x)) return true;
        }

        return false;
    }

    /// <summary>The file's title, show folder and every folder it lies in, as words.</summary>
    private static List<List<string>> Texts(ParsedMedia parsed, EpisodeContext context) =>
    [
        .. new[] { parsed.Title, parsed.ShowFolder ?? "" }.Concat(context.Folders)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.Ordinal)
            .Select(Words),
    ];

    private static List<string> Words(string text) =>
        [.. TitleNormalizer.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static bool IsNumber(string word) => word.All(char.IsAsciiDigit);

    /// <summary>
    /// The part the file's nearest folder, else its title, names: "Part 3", "Cour 2", or a number ending a name of
    /// two words or more ("Бліч Тисячолітня кривава війна 3"). A number after a season word is the season, not a part.
    /// </summary>
    public static int? PartOf(ParsedMedia parsed, EpisodeContext context)
    {
        foreach (var text in context.Folders.Reverse().Append(parsed.Title))
        {
            var normalized = TitleNormalizer.Normalize(text);
            if (NamedPart().Match(normalized) is { Success: true } named) return int.Parse(named.Groups["n"].Value, CultureInfo.InvariantCulture);

            if (TrailingNumber().Match(normalized) is { Success: true } trailing)
            {
                var before = trailing.Groups["before"].Value.Split(' ');
                if (before.Length >= 2 && !SeasonWords.Contains(before[^1]) && !IsNumber(before[^1]))
                    return int.Parse(trailing.Groups["n"].Value, CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    /// <summary>The year the file names for itself: its episode's air year, else its year unless it is the show's start.</summary>
    private static int? YearOf(ParsedMedia parsed, EpisodeContext context) =>
        parsed.AirYear ?? (parsed.Year is { } year && year != context.ShowYear ? year : null);

    private static (int First, int Last)? Run(SeasonDetails season)
    {
        var years = season.Episodes.Where(e => e.AirDate is not null).Select(e => e.AirDate!.Value.Year).ToList();
        return years.Count == 0 ? null : (years.Min(), years.Max());
    }

    /// <summary>Inside the run, a year either side allowed for a season that crosses New Year or a late release.</summary>
    private static bool Within((int First, int Last) run, int year) => year >= run.First - 1 && year <= run.Last + 1;
}
