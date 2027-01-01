using ReelCabin.Core.Metadata;
using ReelCabin.Core.Library;

namespace ReelCabin.Core.Tests.Support;

/// <summary>
/// In-memory <see cref="IMetadataProvider"/>. Searches answer only for the exact (title, year, kind) that was
/// registered, everything else is empty. Every call is recorded.
/// </summary>
public sealed class FakeMetadataProvider : IMetadataProvider
{
    private readonly Dictionary<(string Title, int? Year, TitleKind Kind), SearchCandidate[]> _searches = [];
    private readonly Dictionary<string, SearchCandidate[]> _searchesAny = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int TmdbId, TitleKind Kind)> _imdb = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int TmdbId, TitleKind Kind), TitleDetails> _titles = [];
    private readonly Dictionary<(int Show, int Season), SeasonDetails> _seasons = [];

    public List<(string Title, int? Year, TitleKind Kind)> Searches { get; } = [];
    public List<string> AnySearches { get; } = [];
    public List<string> ImdbLookups { get; } = [];
    public List<(int TmdbId, TitleKind Kind)> TitleFetches { get; } = [];
    public List<(int Show, int Season)> SeasonFetches { get; } = [];

    /// <summary>The seasons asked for with OMDb's scores beside the pack's.</summary>
    public List<(int Show, int Season)> OmdbScoreFetches { get; } = [];

    public IReadOnlyList<GenreCandidate> Genres { get; set; } = [];

    public IReadOnlyList<PersonCandidate> People { get; set; } = [];

    public Dictionary<TitleKind, IReadOnlyList<SearchCandidate>> Discoveries { get; } = [];

    public List<(TitleKind Kind, DiscoverQuery Query)> DiscoveryRequests { get; } = [];

    /// <summary>When set, every call throws <see cref="MetadataUnavailableException"/> with this reason.</summary>
    public UnavailableReason? Unavailable { get; set; }

    /// <summary>The service and the retry time the failure of <see cref="Unavailable"/> carries.</summary>
    public ApiService? Service { get; set; }

    public DateTimeOffset? RetryAt { get; set; }

    /// <summary>Searches for these titles (lower case) fail with a server error while every other call answers.</summary>
    public HashSet<string> FailingSearches { get; } = [];

    /// <summary>Titles, and their seasons, that fail with the given exception while every other call answers.</summary>
    public Dictionary<int, MetadataUnavailableException> FailingTitles { get; } = [];

    /// <summary>Seasons that fail with a server error while every other call answers.</summary>
    public HashSet<(int Show, int Season)> FailingSeasons { get; } = [];

    /// <summary>When set, asking for a show's numbering fails with this reason while every other call answers.</summary>
    public UnavailableReason? NumberingUnavailable { get; set; }

    public FakeMetadataProvider OnSearch(string title, int? year, TitleKind kind, params SearchCandidate[] results)
    {
        _searches[(title.ToLowerInvariant(), year, kind)] = results;
        return this;
    }

    public FakeMetadataProvider OnSearchAny(string query, params SearchCandidate[] results)
    {
        _searchesAny[query] = results;
        return this;
    }

    public FakeMetadataProvider OnImdb(string imdbId, int tmdbId, TitleKind kind)
    {
        _imdb[imdbId] = (tmdbId, kind);
        return this;
    }

    public FakeMetadataProvider OnTitle(TitleDetails title)
    {
        _titles[(title.TmdbId, title.Kind)] = title;
        return this;
    }

    public FakeMetadataProvider OnSeason(int showTmdbId, SeasonDetails season)
    {
        _seasons[(showTmdbId, season.Season)] = season;
        return this;
    }

    public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        if (FailingSearches.Contains(title.ToLowerInvariant()))
            throw new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 500.", service: Service);
        Searches.Add((title, year, kind));
        IReadOnlyList<SearchCandidate> found = _searches.TryGetValue((title.ToLowerInvariant(), year, kind), out var hit) ? hit : [];
        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        AnySearches.Add(query);
        IReadOnlyList<SearchCandidate> found = _searchesAny.TryGetValue(query, out var hit) ? hit : [];
        return Task.FromResult(found);
    }

    public async Task<SearchEverything> SearchEverythingAsync(string query, CancellationToken ct) =>
        new(await SearchAnyAsync(query, ct), People);

    public Task<IReadOnlyList<GenreCandidate>> GetGenresAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        return Task.FromResult(Genres);
    }

    /// <summary>What DiscoverAsync throws for a kind.</summary>
    public Dictionary<TitleKind, MetadataUnavailableException> DiscoveryFailures { get; } = [];

    public Task<DiscoveredTitles> DiscoverAsync(TitleKind kind, DiscoverQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        DiscoveryRequests.Add((kind, query));
        if (DiscoveryFailures.TryGetValue(kind, out var failure)) throw failure;
        return Task.FromResult(new DiscoveredTitles(Discoveries.GetValueOrDefault(kind) ?? []));
    }

    public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        ImdbLookups.Add(imdbId);
        return Task.FromResult<(int TmdbId, TitleKind Kind)?>(_imdb.TryGetValue(imdbId, out var hit) ? hit : null);
    }

    /// <summary>What GetPersonCreditsAsync answers, by person.</summary>
    public Dictionary<int, PersonCredits> Credits { get; } = [];

    /// <summary>Every GetPersonCreditsAsync call, in order.</summary>
    public List<int> CreditFetches { get; } = [];

    public Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct)
    {
        ThrowIfUnavailable();
        CreditFetches.Add(personId);
        return Task.FromResult(Credits.GetValueOrDefault(personId) ?? new PersonCredits([], []));
    }

    public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        if (FailingTitles.TryGetValue(tmdbId, out var failure)) throw failure;
        TitleFetches.Add((tmdbId, kind));
        return _titles.TryGetValue((tmdbId, kind), out var hit)
            ? Task.FromResult(hit)
            : throw new MetadataUnavailableException(UnavailableReason.NotFound, "TMDB answered 404.");
    }

    public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        if (FailingTitles.TryGetValue(showTmdbId, out var failure)) throw failure;
        SeasonFetches.Add((showTmdbId, season));
        if (FailingSeasons.Contains((showTmdbId, season)))
            throw new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 503.", service: Service);
        return _seasons.TryGetValue((showTmdbId, season), out var hit)
            ? Task.FromResult(hit)
            : throw new MetadataUnavailableException(UnavailableReason.NotFound, "TMDB answered 404.");
    }

    /// <summary>The shows whose numbering was asked for, in order.</summary>
    public List<int> NumberingFetches { get; } = [];

    /// <summary>Each show's season names and alternative orders. A show without one answers null.</summary>
    public Dictionary<int, ShowNumbering> Numberings { get; } = [];

    public Task<ShowNumbering?> GetNumberingAsync(int showTmdbId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfUnavailable();
        NumberingFetches.Add(showTmdbId);
        if (NumberingUnavailable is { } reason) throw new MetadataUnavailableException(reason, retryAt: RetryAt, service: Service);
        return Task.FromResult(Numberings.GetValueOrDefault(showTmdbId));
    }

    public Task<SeasonDetails> GetSeasonWithOmdbScoresAsync(int showTmdbId, int season, CancellationToken ct)
    {
        OmdbScoreFetches.Add((showTmdbId, season));
        return GetSeasonAsync(showTmdbId, season, ct);
    }

    private void ThrowIfUnavailable()
    {
        if (Unavailable is { } reason) throw new MetadataUnavailableException(reason, retryAt: RetryAt, service: Service);
    }
}
