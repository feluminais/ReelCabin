using System.Globalization;
using System.Text;

namespace ReelCabin.Core.Metadata.Imdb;

/// <summary>One of IMDb's rated episodes of a show, as the pack keeps it. Title and year are null in an older pack.</summary>
public sealed record ImdbSeriesEpisode(int Season, int Episode, string? Title, int? Year, ImdbRating Rating);

/// <summary>
/// Places a TMDB season's episodes on IMDb's by title, across the whole show. TMDB and IMDb split some shows differently:
/// TMDB lists SpongeBob's 11-minute segments where IMDb rates each half-hour ("Spy Buddies/Boat Smarts"), keeps Bleach in
/// one season where IMDb has sixteen, and gives Futurama's later seasons 26 episodes where IMDb has two seasons of 13.
/// Matching by number then shows another episode's score. An episode whose title names one IMDb episode is placed on it.
/// One without a match takes the place its two nearest placed neighbours agree on, or its own number when its one placed
/// neighbour has its own number too, in whichever IMDb season (One Piece numbers on across seasons). Neighbours in
/// different IMDb seasons agree when the episodes between them exactly fill the rest of the first season, every season between and the start
/// of the last. Otherwise it is left unrated, as around an episode TMDB merges from two of IMDb's. A title only matches
/// an IMDb episode from within a year of its air date, and one in another IMDb season only from the same year, since
/// shows reuse titles from season to season ("Day 5", a returning guest).
/// </summary>
public static class ImdbSeriesMatch
{
    /// <summary>
    /// Each episode's IMDb episode by TMDB number, null for one that can't be placed or IMDb has no rating for. Null when
    /// no title matches and IMDb's episodes of the same numbers aired in the same years, so numbers can stand.
    /// </summary>
    public static IReadOnlyDictionary<int, ImdbSeriesEpisode?>? Place(SeasonDetails season, IReadOnlyList<ImdbSeriesEpisode> series)
    {
        var byTitle = new Dictionary<string, List<ImdbSeriesEpisode>>(StringComparer.Ordinal);
        foreach (var episode in series)
        {
            foreach (var part in (episode.Title ?? "").Split('/', ';'))
            {
                var key = Key(part);
                if (key.Length == 0 || Generic(key)) continue;

                if (!byTitle.TryGetValue(key, out var same)) byTitle[key] = same = [];
                if (!same.Contains(episode)) same.Add(episode);
            }
        }

        var episodes = season.Episodes.Where(e => e.Number > 0).ToList();
        var anchors = new SortedDictionary<int, ImdbSeriesEpisode>();
        foreach (var episode in episodes)
        {
            if (Anchor(episode, season.Season, byTitle) is { } found) anchors[episode.Number] = found;
        }

        var byPlace = series.GroupBy(e => (e.Season, e.Episode)).ToDictionary(g => g.Key, g => g.First());
        if (anchors.Count == 0) return OtherYears(season, episodes, byPlace);

        // TMDB's "Twilight of the Apprentice" is IMDb's Part 1 and Part 2, and "Loved to Death / Carrion Death" is two
        // IMDb episodes: neither score is its own.
        var merged = episodes.Where(e => !anchors.ContainsKey(e.Number) && Merged(e.Name, byTitle)).Select(e => e.Number).ToHashSet();
        var claimed = anchors.Values.Select(a => (a.Season, a.Episode)).ToHashSet();
        var oneShift = anchors.Count >= 2 && anchors.Select(Shift).Distinct().Count() == 1;
        var seasons = series.GroupBy(e => e.Season).ToDictionary(g => g.Key, g => (Last: g.Max(e => e.Episode), Count: g.Count()));
        var placed = new Dictionary<int, ImdbSeriesEpisode?>();
        foreach (var episode in episodes)
        {
            placed[episode.Number] = anchors.TryGetValue(episode.Number, out var anchor) ? anchor
                : merged.Contains(episode.Number) ? null
                : Between(episode);
        }

        return placed;

        ImdbSeriesEpisode? Between(EpisodeDetails episode)
        {
            var number = episode.Number;
            KeyValuePair<int, ImdbSeriesEpisode>? before = null, after = null;
            foreach (var pair in anchors)
            {
                if (pair.Key < number) before = pair;
                else if (after is null) after = pair;
            }

            (int Season, int By) shift;
            if (before is { } b && after is { } a)
            {
                if (Shift(b) != Shift(a)) return AcrossSeasons(episode, b, a);
                shift = Shift(b);
            }
            else if (oneShift || Shift((before ?? after)!.Value).By == 0)
            {
                shift = Shift((before ?? after)!.Value);
            }
            else
            {
                return null;
            }

            return At((shift.Season, number + shift.By), episode);
        }

        ImdbSeriesEpisode? AcrossSeasons(EpisodeDetails episode, KeyValuePair<int, ImdbSeriesEpisode> before, KeyValuePair<int, ImdbSeriesEpisode> after)
        {
            var number = episode.Number;
            var (from, to) = (before.Value, after.Value);
            if (to.Season <= from.Season || !seasons.TryGetValue(from.Season, out var first)) return null;

            // Each stretch: its season, its first episode and how many follow. A season between counts only when IMDb
            // rates every number in it, so its length is sure.
            List<(int Season, int From, int Length)> stretches = [(from.Season, from.Episode + 1, first.Last - from.Episode)];
            for (var season = from.Season + 1; season < to.Season; season++)
            {
                if (!seasons.TryGetValue(season, out var whole) || whole.Count != whole.Last) return null;
                stretches.Add((season, 1, whole.Last));
            }

            stretches.Add((to.Season, 1, to.Episode - 1));
            if (stretches.Sum(s => s.Length) != after.Key - before.Key - 1) return null;

            var step = number - before.Key - 1;
            foreach (var (season, start, length) in stretches)
            {
                if (step < length) return At((season, start + step), episode);
                step -= length;
            }

            return null;
        }

        ImdbSeriesEpisode? At((int Season, int Episode) place, EpisodeDetails episode) =>
            claimed.Contains(place) || byPlace.GetValueOrDefault(place) is not { } found || YearsApart(episode, found) ? null : found;
    }

    /// <summary>The season with <paramref name="placed"/>'s ratings.</summary>
    public static SeasonDetails Apply(SeasonDetails season, IReadOnlyDictionary<int, ImdbSeriesEpisode?> placed) => season with
    {
        Episodes = [.. season.Episodes.Select(e => placed.TryGetValue(e.Number, out var found) ? Rated(e, found, season.Season) : e)],
    };

    // Letters and digits only, lowercased and without accents. "&" reads "and", "×" reads "x", and "Part 2" is "(2)",
    // so TMDB's "Lecture Circuit (1)" meets IMDb's "Lecture Circuit: Part 1".
    internal static string Key(string title)
    {
        var key = new StringBuilder(title.Length);
        var words = title.Replace("&", " and ", StringComparison.Ordinal).Replace('×', 'x').Normalize(NormalizationForm.FormD)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words)
        {
            var letters = new StringBuilder(word.Length);
            foreach (var c in word)
            {
                if (char.IsLetterOrDigit(c)) letters.Append(char.ToLower(c, CultureInfo.InvariantCulture));
            }

            if (letters.ToString() != "part") key.Append(letters);
        }

        return key.ToString();
    }

    // Numbers stand unless IMDb's episode of the same number aired years away, as Bleach's 2022 season against IMDb's
    // season 2 of 2005. Then the episodes that disagree are left unrated.
    private static Dictionary<int, ImdbSeriesEpisode?>? OtherYears(
        SeasonDetails season, List<EpisodeDetails> episodes, Dictionary<(int Season, int Episode), ImdbSeriesEpisode> byPlace)
    {
        var numbered = episodes.ToDictionary(e => e.Number, e => byPlace.GetValueOrDefault((season.Season, e.Number)));
        var apart = episodes.Where(e => numbered[e.Number] is { } imdb && YearsApart(e, imdb)).Select(e => e.Number).ToList();
        if (apart.Count == 0) return null;

        foreach (var number in apart) numbered[number] = null;
        return numbered;
    }

    private static bool YearsApart(EpisodeDetails episode, ImdbSeriesEpisode imdb) =>
        episode.AirDate is { } aired && imdb.Year is { } year && Math.Abs(aired.Year - year) > 1;

    private static bool OtherYear(EpisodeDetails episode, ImdbSeriesEpisode imdb) =>
        episode.AirDate is { } aired && imdb.Year is { } year && aired.Year != year;

    private static bool Merged(string name, Dictionary<string, List<ImdbSeriesEpisode>> byTitle) =>
        Parts(Key(name), byTitle.Keys) >= 2
        || (Holding(name, byTitle) is null && Split(name, byTitle) is { Count: >= 2 } parts && parts.All(p => p.Count > 0));

    // The IMDb episodes whose title holds every part of a name TMDB joins with "/" (a host and a musical guest).
    private static List<ImdbSeriesEpisode>? Holding(string name, Dictionary<string, List<ImdbSeriesEpisode>> byTitle) =>
        Split(name, byTitle) is { Count: >= 2 } parts && parts.Aggregate((a, b) => [.. a.Intersect(b)]) is { Count: > 0 } all ? all : null;

    private static List<List<ImdbSeriesEpisode>>? Split(string name, Dictionary<string, List<ImdbSeriesEpisode>> byTitle)
    {
        var keys = name.Split('/', ';').Select(Key).Where(k => k.Length > 0 && !Generic(k)).ToList();
        return keys.Count < 2 ? null : [.. keys.Select(k => byTitle.GetValueOrDefault(k) ?? [])];
    }

    // How many IMDb titles are this one with a part number after it.
    private static int Parts(string key, IEnumerable<string> titles) => key.Length < 4 ? 0
        : titles.Count(t => t.Length > key.Length && t.StartsWith(key, StringComparison.Ordinal) && t.AsSpan(key.Length).IndexOfAnyExceptInRange('0', '9') < 0);

    private static (int Season, int By) Shift(KeyValuePair<int, ImdbSeriesEpisode> anchor) =>
        (anchor.Value.Season, anchor.Value.Episode - anchor.Key);

    // "Episode 12" and IMDb's "Episode #1.12" name no story.
    private static bool Generic(string key) => key.StartsWith("episode", StringComparison.Ordinal) && key[7..].All(char.IsAsciiDigit);

    private static ImdbSeriesEpisode? Anchor(EpisodeDetails episode, int season, Dictionary<string, List<ImdbSeriesEpisode>> byTitle)
    {
        var key = Key(episode.Name);
        if (key.Length == 0 || Generic(key)) return null;
        if (!byTitle.TryGetValue(key, out var found) && (found = Holding(episode.Name, byTitle)) is null) return null;

        found = [.. found.Where(e => !YearsApart(episode, e) && (e.Season == season || !OtherYear(episode, e)))];

        if (found.Count > 1 && episode.AirDate is { } aired)
        {
            var sameYear = found.Where(e => e.Year == aired.Year).ToList();
            if (sameYear.Count > 0) found = sameYear;
        }

        if (found.Count > 1)
        {
            var sameSeason = found.Where(e => e.Season == season).ToList();
            if (sameSeason.Count > 0) found = sameSeason;
        }

        return found.Count == 1 ? found[0] : null;
    }

    // An episode the pack can't place loses the pack's score, which was another episode's. A score OMDb gave stays.
    private static EpisodeDetails Rated(EpisodeDetails episode, ImdbSeriesEpisode? found, int season)
    {
        if (found is null && episode.ImdbRating is not null && !episode.ImdbFromFile) return episode;

        int? imdbSeason = found is null || found.Season == season ? null : found.Season;
        var number = found?.Episode ?? 0;
        // OMDb's score beside the pack's was asked by the old place.
        var kept = episode.ImdbEpisode == number && episode.ImdbSeason == imdbSeason ? episode : episode with { OmdbRating = null, OmdbVotes = 0 };
        return found is null
            ? kept with { ImdbEpisode = 0, ImdbSeason = null, ImdbRating = null, ImdbVotes = 0, ImdbFrom = null }
            : kept with
            {
                ImdbEpisode = number, ImdbSeason = imdbSeason, ImdbRating = found.Rating.Value, ImdbVotes = found.Rating.Votes,
                ImdbFrom = ImdbOrigin.File,
            };
    }
}
