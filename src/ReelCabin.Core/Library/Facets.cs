using System.Globalization;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

public enum FacetKind { Genre, Actor, Director, Decade, Collection, Studio, Country, Keyword }

/// <summary>A genre, person, decade or tag the search found among the titles.</summary>
/// <param name="Value">The genre, person or tag's name, or the decade as "1990s".</param>
/// <param name="Count">How many titles have it.</param>
/// <param name="PersonId">TMDB's id of an actor or director; 0 for the others.</param>
public sealed record Facet(FacetKind Kind, string Value, int Count, int PersonId = 0)
{
    /// <summary>For people, how many of the counted titles are only on the watchlist.</summary>
    public int WatchlistCount { get; init; }

    /// <summary>The filter that shows the titles with this facet.</summary>
    public TitleFilter ToFilter() => Kind switch
    {
        FacetKind.Genre => new TitleFilter(Genre: Value),
        FacetKind.Actor => new TitleFilter(Actor: Value),
        FacetKind.Director => new TitleFilter(Director: Value),
        FacetKind.Decade => new TitleFilter(Decade: int.Parse(Value.AsSpan(0, 4), CultureInfo.InvariantCulture)),
        _ => new TitleFilter { Tags = [new TitleTag(Facets.Tags.First(t => t.Kind == Kind).Field, Value)] },
    };
}

/// <summary>Searches genres, people, decades and tags of the library and the watchlist, without the network.</summary>
public interface IFacetSearch
{
    /// <param name="limit">The most to return of each kind.</param>
    IReadOnlyList<Facet> Find(string query, int limit);
}

public static class Facets
{
    // A name needs more typed than a genre: two letters start far too many of them.
    private const int MinGenreLength = 2;
    private const int MinNameLength = 3;

    /// <summary>The tags that are searched. The others are either few enough to pick from the filters, or people.</summary>
    internal static readonly (FacetKind Kind, TitleFields Field)[] Tags =
    [
        (FacetKind.Collection, TitleFields.Collection), (FacetKind.Studio, TitleFields.Studios),
        (FacetKind.Country, TitleFields.Countries), (FacetKind.Keyword, TitleFields.Keywords),
    ];

    /// <summary>
    /// The facets the query names: a decade ("1990s", "90s"), or a genre, person or tag with every typed word starting a
    /// word of it. Whole-name matches come first, then names starting with the query, then the others. More titles win a
    /// tie.
    /// </summary>
    /// <param name="limit">The most to return of each kind, so that many matching keywords leave the people in.</param>
    public static IReadOnlyList<Facet> Find(string query, IEnumerable<FilterSubject> subjects, int limit)
    {
        var typed = TitleNormalizer.Normalize(query ?? "");
        if (typed.Length < MinGenreLength || limit <= 0) return [];

        var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var decade = DecadeNamed(typed);
        var found = new Dictionary<(FacetKind Kind, string Value, int PersonId), (int Rank, int Count, int Watchlist)>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal); // a name's rank, worked out once

        if (decade is { } knownDecade)
        {
            var value = string.Create(CultureInfo.InvariantCulture, $"{knownDecade}s");
            found[(FacetKind.Decade, value, 0)] = (0, 0, 0);
        }

        void Count(FacetKind kind, string value, int personId, int minLength, bool watchlistOnly = false)
        {
            if (typed.Length < minLength) return;
            if (!seen.TryGetValue(value, out var rank)) seen[value] = rank = Rank(typed, words, TitleNormalizer.Normalize(value));
            if (rank < 0) return;

            var key = (kind, value, personId);
            var previous = found.GetValueOrDefault(key);
            found[key] = (rank, previous.Count + 1, previous.Watchlist + (watchlistOnly ? 1 : 0));
        }

        foreach (var subject in subjects)
        {
            if (decade is not null && TitleFilter.DecadeOf(subject.Year) == decade)
            {
                var key = (FacetKind.Decade, string.Create(CultureInfo.InvariantCulture, $"{decade}s"), 0);
                found[key] = (0, found.GetValueOrDefault(key).Count + 1, 0);
            }

            if (subject.Facts is not { } facts) continue;

            foreach (var genre in facts.Genres) Count(FacetKind.Genre, genre, 0, MinGenreLength);
            foreach (var person in facts.Cast) Count(FacetKind.Actor, person.Name, person.Id, MinNameLength, subject.WatchlistOnly);
            foreach (var person in facts.Directors) Count(FacetKind.Director, person.Name, person.Id, MinNameLength, subject.WatchlistOnly);
            foreach (var (kind, field) in Tags)
            {
                foreach (var value in TitleTags.Of(facts, field)) Count(kind, value, 0, MinNameLength);
            }
        }

        return found
            .OrderBy(f => f.Value.Rank).ThenByDescending(f => f.Value.Count).ThenBy(f => f.Key.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Key.Kind)
            .GroupBy(f => f.Key.Kind).SelectMany(kind => kind.Take(limit))
            .Select(f => new Facet(f.Key.Kind, f.Key.Value, f.Value.Count, f.Key.PersonId) { WatchlistCount = f.Value.Watchlist })
            .ToList();
    }

    /// <summary>The online genres whose names match the query, available even when no local title has them.</summary>
    public static IReadOnlyList<Facet> FindOnlineGenres(string query, IEnumerable<string> genres, int limit)
    {
        var typed = TitleNormalizer.Normalize(query ?? "");
        if (typed.Length < MinGenreLength || limit <= 0) return [];

        var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return genres
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => (Name: name.Trim(), Rank: Rank(typed, words, TitleNormalizer.Normalize(name))))
            .Where(match => match.Rank >= 0)
            .OrderBy(match => match.Rank)
            .ThenBy(match => match.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(match => new Facet(FacetKind.Genre, match.Name, 0))
            .ToList();
    }

    private static int Rank(string typed, string[] words, string name) =>
        SearchRank.Normalized(typed, words, name) is var rank and < SearchRank.Other ? rank : -1;

    // "1990s" and "90s". A bare year is a title search, and "1917" or "2012" are titles themselves.
    private static int? DecadeNamed(string typed)
    {
        if (typed.Length is not (3 or 5) || typed[^1] != 's') return null;
        if (!int.TryParse(typed.AsSpan(0, typed.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return null;
        if (number % 10 != 0) return null;

        if (typed.Length == 5) return number;
        return number >= 30 ? 1900 + number : 2000 + number;
    }
}

/// <summary>
/// <see cref="IFacetSearch"/> over this PC's library and watchlist. The titles are read once and kept until the library
/// changes, so a keystroke reads nothing.
/// </summary>
public sealed class LocalFacetSearch : IFacetSearch
{
    private readonly ILibrary _library;
    private readonly IWatchlist? _watchlist;
    private readonly Lock _gate = new();
    private IReadOnlyList<FilterSubject>? _subjects;
    private int _version;

    public LocalFacetSearch(ILibrary library, IWatchlist? watchlist)
    {
        _library = library;
        _watchlist = watchlist;
        library.Changed += () =>
        {
            lock (_gate)
            {
                _version++;
                _subjects = null;
            }
        };
    }

    public IReadOnlyList<Facet> Find(string query, int limit) => Facets.Find(query, Subjects(), limit);

    private IReadOnlyList<FilterSubject> Subjects()
    {
        int version;
        lock (_gate)
        {
            if (_subjects is { } kept) return kept;
            version = _version;
        }

        // A saved title that is downloaded is already counted as a library title.
        var built = _library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false)
            .Concat(_library.Titles(TitleKind.Show, TitleSort.Name, includeHidden: false))
            .Select(FilterSubject.Of)
            .Concat((_watchlist?.Entries() ?? []).Where(e => e.LibraryTitleId is null).Select(FilterSubject.Of))
            .ToList();

        lock (_gate)
        {
            if (version == _version) _subjects = built;
        }

        return built;
    }
}
