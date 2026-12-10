using System.Globalization;
using System.Text;

namespace ReelCabin.Core.Metadata;

/// <summary>One of IMDb's episodes in a season, as OMDb lists it.</summary>
public sealed record ImdbListedEpisode(int Number, string Title, DateOnly? Released);

/// <summary>
/// Places TMDB's episodes on IMDb's where the two number a season differently. IMDb's ratings are keyed by IMDb's
/// episode number, and most shows number alike. SpongeBob SquarePants does not: TMDB lists each 11-minute segment,
/// IMDb each half-hour, titled "Fear of a Krabby Patty/Shell of a Man". A segment takes the IMDb episode whose title
/// holds its own, else the only IMDb episode that aired the same day. The result is kept on each episode as
/// <see cref="EpisodeDetails.ImdbEpisode"/>, so the list is asked for once a season.
/// </summary>
public static class ImdbNumbering
{
    /// <summary>
    /// TMDB lists more aired episodes than IMDb's highest rated number, and the season is not placed yet. A show whose
    /// newest episode IMDb has not rated yet passes too: its list then keeps TMDB's numbers.
    /// </summary>
    public static bool Needed(SeasonDetails season, IReadOnlyDictionary<int, ImdbRating> found, DateOnly today) =>
        found.Count > 0 && Aired(season, today).Count() > found.Keys.Max() && !Aired(season, today).All(e => e.ImdbEpisode is not null);

    /// <summary>Each aired episode placed on <paramref name="listed"/>. One IMDb has no place for gets 0.</summary>
    public static SeasonDetails Number(SeasonDetails season, IReadOnlyList<ImdbListedEpisode> listed, DateOnly today)
    {
        var alike = listed.Select(l => l.Number).Distinct().Count() >= Aired(season, today).Count();
        return season with
        {
            Episodes = [.. season.Episodes.Select(e => !IsAired(e, today) ? e : e with { ImdbEpisode = alike ? e.Number : Place(e, listed) })],
        };
    }

    /// <summary>The places <paramref name="previous"/> found, for the episodes that are still the same.</summary>
    public static SeasonDetails Carry(SeasonDetails season, SeasonDetails? previous)
    {
        var before = previous?.Episodes.Where(e => e.ImdbEpisode is not null).GroupBy(e => e.Number).ToDictionary(g => g.Key, g => g.First());
        if (before is not { Count: > 0 }) return season;

        return season with
        {
            Episodes = [.. season.Episodes.Select(e =>
                e.ImdbEpisode is null && before.GetValueOrDefault(e.Number) is { } old && old.Name == e.Name && old.AirDate == e.AirDate
                    ? e with { ImdbEpisode = old.ImdbEpisode }
                    : e)],
        };
    }

    private static int Place(EpisodeDetails episode, IReadOnlyList<ImdbListedEpisode> listed)
    {
        var name = Key(episode.Name);
        // OMDb can list an episode twice. One number is one place.
        var titled = name.Length == 0 ? [] : listed.Where(l => l.Title.Split('/', ';').Any(part => Key(part) == name)).DistinctBy(l => l.Number).ToList();
        if (titled.Count > 0)
        {
            if (titled.Count > 1) titled = titled.Where(l => l.Released == episode.AirDate).ToList();
            return titled.Count == 1 ? titled[0].Number : 0;
        }

        if (episode.AirDate is null) return 0;

        var sameDay = listed.Where(l => l.Released == episode.AirDate).DistinctBy(l => l.Number).ToList();
        return sameDay.Count == 1 ? sameDay[0].Number : 0;
    }

    private static IEnumerable<EpisodeDetails> Aired(SeasonDetails season, DateOnly today) =>
        season.Episodes.Where(e => e.Number > 0 && IsAired(e, today));

    private static bool IsAired(EpisodeDetails episode, DateOnly today) => episode.AirDate is not { } aired || aired <= today;

    // Letters and digits only, lowercased and without accents: "Squid's Visit" and TMDB's "Squid�s Visit" agree.
    private static string Key(string title)
    {
        var key = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c)) key.Append(char.ToLower(c, CultureInfo.InvariantCulture));
        }

        return key.ToString();
    }
}
