using System.Collections.Concurrent;
using System.Globalization;
using ReelCabin.Core.Library;

namespace ReelCabin.Core.Metadata.Tmdb;

/// <summary>TMDB's lists of titles that match a filter: Discover, and for a person their credits.</summary>
public sealed partial class TmdbClient
{
    // A rating a few people gave says little, and the newest titles nobody has seen are mostly placeholders.
    private const int VotesForARating = 100;
    private const int VotesForADate = 10;

    // TMDB answers 20 titles a page.
    private const int MaxPages = 3;

    // The ids behind the names of keywords and companies, looked up once a run.
    private readonly ConcurrentDictionary<(string Path, string Name), IReadOnlyList<int>> _ids = new();

    private readonly ConcurrentDictionary<int, Lazy<Task<TmdbPersonCredits>>> _credits = new();

    /// <summary>The first titles in the order asked for, or none when TMDB has no way to list them by this filter.</summary>
    public async Task<DiscoveredTitles> DiscoverAsync(TitleKind kind, DiscoverQuery query, CancellationToken ct)
    {
        var filter = query.Filter;
        if (!query.CanAskFor(kind) || filter.Years() is null) return new([]);
        if ((filter.Actor is not null || filter.Director is not null) && query.PersonId is not > 0) return new([]);
        if (await GenreIdsAsync(kind, filter, ct).ConfigureAwait(false) is not { } genres) return new([]);

        // What these answers leave out, only Discover can tell.
        var needsDiscover = filter.Runtime is not null || filter.Tags.Any(tag => tag.Field != TitleFields.Genres);
        var told = filter.WithoutFacts() with { DownloadedOnly = false, Seen = null };
        bool Matches(TmdbSearchItem item)
        {
            var candidate = ToCandidate(item, kind);
            return genres.All(id => item.GenreIds?.Contains(id) == true)
                && (filter.Language is null || string.Equals(item.OriginalLanguage, filter.Language, StringComparison.OrdinalIgnoreCase))
                && told.Matches(new FilterSubject(candidate.Name, kind, candidate.Year, candidate.Rating, null));
        }

        if (query.PersonId is > 0 and var person)
        {
            if (needsDiscover && kind == TitleKind.Show) return new([]); // Discover finds no show by a person

            var credits = await CreditsAsync(person, ct).ConfigureAwait(false);
            var cast = query.Acting || !query.Directing ? credits.Cast ?? [] : [];
            var crew = query.Directing || !query.Acting ? (credits.Crew ?? []).Where(c => c.Job is "Director" or "Creator") : [];
            var theirs = cast.Concat(crew).Where(item => KindOf(item.MediaType) == kind && Matches(item))
                .Select(item => ToCandidate(item, kind)).DistinctBy(c => c.TmdbId).ToList();
            if (!needsDiscover || theirs.Count == 0) return new(theirs);

            var found = await ListAsync(kind, query, genres, ct).ConfigureAwait(false);
            var listed = found.Titles.Select(c => c.TmdbId).ToHashSet();
            return found with { Titles = theirs.Where(c => listed.Contains(c.TmdbId)).ToList() };
        }

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            if (needsDiscover) return new([]); // Discover takes no name

            var search = await GetAsync<TmdbSearchResponse>(kind == TitleKind.Movie ? "/3/search/movie" : "/3/search/tv",
                [new("query", filter.Text.Trim())], ct).ConfigureAwait(false);
            return new((search.Results ?? []).Where(Matches).Select(item => ToCandidate(item, kind)).ToList());
        }

        return await ListAsync(kind, query, genres, ct).ConfigureAwait(false);
    }

    // A page asks for a person's movies and shows at the same time, and one answer holds both. The request does not take
    // the first caller's token, so that caller leaving does not fail the other.
    private Task<TmdbPersonCredits> CreditsAsync(int personId, CancellationToken ct)
    {
        var created = new Lazy<Task<TmdbPersonCredits>>(() => GetAsync<TmdbPersonCredits>(
            $"/3/person/{personId.ToString(CultureInfo.InvariantCulture)}/combined_credits", [], CancellationToken.None));
        var entry = _credits.GetOrAdd(personId, created);
        if (ReferenceEquals(entry, created))
        {
            _ = entry.Value.ContinueWith(
                done =>
                {
                    _ = done.Exception; // everyone who asked may have left
                    _credits.TryRemove(KeyValuePair.Create(personId, entry));
                },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return entry.Value.WaitAsync(ct);
    }

    private async Task<DiscoveredTitles> ListAsync(TitleKind kind, DiscoverQuery asked, IReadOnlyList<int> genres, CancellationToken ct)
    {
        var filter = asked.Filter;
        var movies = kind == TitleKind.Movie;
        var query = new List<KeyValuePair<string, string>>();
        void Add(string name, FormattableString value) => query.Add(new(name, FormattableString.Invariant(value)));

        if (genres.Count > 0) Add("with_genres", $"{string.Join(',', genres)}");
        if (asked.PersonId is > 0 and var person) Add("with_people", $"{person}");
        if (filter.Language is { } language) Add("with_original_language", $"{language}");
        if (!await AddTagsAsync(kind, asked, Add, ct).ConfigureAwait(false)) return new([]);

        var (from, to) = filter.Years() ?? default;
        var date = movies ? "primary_release_date" : "first_air_date";
        if (from is not null) Add($"{date}.gte", $"{from:0000}-01-01");
        if (to is not null) Add($"{date}.lte", $"{to:0000}-12-31");

        // TMDB has 0 for a length it doesn't know.
        if (filter.Runtime is { } band)
        {
            var (shortest, longest) = band switch
            {
                RuntimeBand.UpTo30 => (1, 30),
                RuntimeBand.UpTo60 => (1, 60),
                RuntimeBand.UpTo90 => (1, 90),
                RuntimeBand.UpTo120 => (1, 120),
                _ => (121, (int?)null),
            };
            Add("with_runtime.gte", $"{shortest}");
            if (longest is not null) Add("with_runtime.lte", $"{longest}");
        }

        if (filter.MinRating is { } min) Add("vote_average.gte", $"{min}");
        if (query.Count == 0 && filter.Kind is null) return new([]);

        var votes = filter.MinRating is not null || asked.Order == DiscoverOrder.Rating ? VotesForARating
            : asked.Order is DiscoverOrder.Newest or DiscoverOrder.Oldest ? VotesForADate : 0;
        if (votes > 0) Add("vote_count.gte", $"{votes}");
        var order = asked.Order switch
        {
            DiscoverOrder.Newest => date + ".desc",
            DiscoverOrder.Oldest => date + ".asc",
            DiscoverOrder.Rating => "vote_average.desc",
            _ => "popularity.desc",
        };
        Add("sort_by", $"{order}");

        var found = new List<SearchCandidate>();
        MetadataProblem? problem = null;
        for (var page = 1; page <= MaxPages; page++)
        {
            List<KeyValuePair<string, string>> paged = page == 1 ? query : [.. query, new("page", page.ToString(CultureInfo.InvariantCulture))];
            try
            {
                var response = await GetAsync<TmdbSearchResponse>(movies ? "/3/discover/movie" : "/3/discover/tv", paged, ct).ConfigureAwait(false);
                found.AddRange((response.Results ?? []).Select(item => ToCandidate(item, kind)));
                if (response.TotalPages <= page) break;
            }
            catch (MetadataUnavailableException e) when (page > 1)
            {
                problem = e.Problem;
                break;
            }
        }

        return new(found.DistinctBy(c => c.TmdbId).ToList(), problem); // a title can move to the next page between two requests
    }

    // False when TMDB knows nothing by one of the names, or the filter names two countries, studios or age ratings, which
    // Discover cannot be asked to have together.
    private async Task<bool> AddTagsAsync(TitleKind kind, DiscoverQuery asked, Action<string, FormattableString> add, CancellationToken ct)
    {
        var tags = asked.Filter.Tags;
        List<string> Named(TitleFields field) => tags.Where(tag => tag.Field == field).Select(tag => tag.Value).ToList();

        var keywords = new List<int>();
        foreach (var keyword in Named(TitleFields.Keywords))
        {
            if (await IdsAsync("/3/search/keyword", keyword, ct).ConfigureAwait(false) is not [var id, ..]) return false;
            keywords.Add(id);
        }

        if (keywords.Count > 0) add("with_keywords", $"{string.Join(',', keywords)}");

        switch (Named(TitleFields.Studios))
        {
            case []: break;
            case [_] when kind == TitleKind.Show:
                if (asked.NetworkId is not > 0) return false;
                add("with_networks", $"{asked.NetworkId}");
                break;
            case [var studio]:
                // Companies share names ("Legendary Pictures" is two of them): titles of any of them count.
                if (await IdsAsync("/3/search/company", studio, ct).ConfigureAwait(false) is not { Count: > 0 } companies) return false;
                add("with_companies", $"{string.Join('|', companies)}");
                break;
            default: return false;
        }

        switch (Named(TitleFields.Countries))
        {
            case []: break;
            case [var country] when Countries.Code(country) is { } code: add("with_origin_country", $"{code}"); break;
            default: return false;
        }

        switch (Named(TitleFields.AgeRating))
        {
            case []: return true;
            case [var rating]:
                add("certification_country", $"US"); // the country the stored ratings are from
                add("certification", $"{rating}");
                return true;
            default: return false;
        }
    }

    /// <summary>The ids of what TMDB lists under exactly this name.</summary>
    private async Task<IReadOnlyList<int>> IdsAsync(string path, string name, CancellationToken ct)
    {
        if (_ids.TryGetValue((path, name), out var known)) return known;

        var found = await GetAsync<TmdbSearchResponse>(path, [new("query", name)], ct).ConfigureAwait(false);
        var ids = (found.Results ?? []).Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).Select(item => item.Id).ToList();
        return _ids[(path, name)] = ids;
    }

    // Null when TMDB has no such genre for this kind.
    private async Task<IReadOnlyList<int>?> GenreIdsAsync(TitleKind kind, TitleFilter filter, CancellationToken ct)
    {
        var names = filter.Tags.Where(tag => tag.Field == TitleFields.Genres).Select(tag => tag.Value);
        if (filter.Genre is { } first) names = names.Prepend(first);
        var asked = names.ToList();
        if (asked.Count == 0) return [];

        var genres = await GetGenresAsync(ct).ConfigureAwait(false);
        var ids = asked.Select(name => genres.FirstOrDefault(g => g.Kind == kind && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))?.Id).ToList();
        return ids.Contains(null) ? null : ids.OfType<int>().ToList();
    }
}
