using System.Globalization;
using System.Text.RegularExpressions;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

public sealed partial class SearchService(
    ILibrary library,
    IMetadataProvider provider,
    Connectivity connectivity,
    TitleStore titles,
    ViewerAccess? access = null,
    Viewer? viewer = null,
    RecentSearchStore? recents = null,
    MetadataRefresher? refresher = null,
    IWatchlist? watchlist = null,
    Func<RatingSource>? lead = null) : ISearchService
{
    public const int MaxLibraryResults = 10;
    public const int MaxOnlineResults = 10;
    public const int MaxPeopleResults = 3;
    public const int MinOnlineQueryLength = 2;
    private const int MaxKeptSeasons = 300;

    // Seasons answered this run, for a provider that stores none itself.
    private readonly Dictionary<(int TmdbId, int Season, bool OmdbScores), SeasonDetails> _seasons = [];

    private static readonly IReadOnlyList<PaletteCommand> AllCommands =
    [
        new("rescan", "Rescan library"),
        new("settings", "Open settings"),
        new("hidden", "Show hidden items"),
    ];

    public async Task<SearchResults> SearchAsync(string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var text = query.Trim();

        // Local first: the palette shows these while TMDB is still thinking.
        IReadOnlyList<TitleCard> local = text.Length == 0 ? [] : library.SearchLocal(text, MaxLibraryResults);

        if (text.Length < MinOnlineQueryLength) return new SearchResults(local, [], OnlineState.TooShort);
        if (!connectivity.IsOnline) return new SearchResults(local, [], OnlineState.Offline, Problem: Offline);

        try
        {
            var found = await provider.SearchEverythingAsync(text, ct).ConfigureAwait(false);
            IReadOnlyList<string> genres = [];
            try
            {
                genres = (await provider.GetGenresAsync(ct).ConfigureAwait(false))
                    .Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (MetadataUnavailableException e)
            {
                Failure(e); // genre discovery is optional. A title/person answer remains useful
            }

            var online = SearchRank.TopTitles(text, found.Titles, MaxOnlineResults)
                .Select(c => new OnlineResult(c, ReachableTitleId(c)))
                .ToList();
            return new SearchResults(local, online, OnlineState.Ok, found.People.Take(MaxPeopleResults).ToList(), Genres: genres);
        }
        catch (MetadataUnavailableException e)
        {
            return new SearchResults(local, [], StateOf(Failure(e).Reason), Problem: e.Problem);
        }
    }

    public async Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> SearchTitlesAsync(string query, TitleKind? kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var text = query.Trim();
        if (text.Length == 0) return new([]);
        if (!connectivity.IsOnline) return new(null, Offline);

        try
        {
            var found = await FindAsync(text, null).ConfigureAwait(false);
            // "Heat 1995". The whole text goes first, since a title can end in a year ("Wonder Woman 1984").
            if (found.Count == 0 && TrailingYear().Match(text) is { Success: true } match)
                found = await FindAsync(match.Groups["title"].Value, int.Parse(match.Groups["year"].ValueSpan, CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return new(found);
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }

        async Task<IReadOnlyList<SearchCandidate>> FindAsync(string title, int? year)
        {
            if (kind is { } one) return await provider.SearchAsync(title, year, one, ct).ConfigureAwait(false);

            var all = await provider.SearchAnyAsync(title, ct).ConfigureAwait(false);
            return year is null ? all : all.Where(c => c.Year == year).ToList(); // a search of both kinds takes no year
        }
    }

    [GeneratedRegex(@"^(?<title>.*\S)\s+\(?(?<year>(19|20)\d\d)\)?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex TrailingYear();

    public async Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> DiscoverAsync(DiscoverQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        if (!connectivity.IsOnline) return new(null, Offline);

        try
        {
            if (query.PersonId is not > 0 && (query.Filter.Actor ?? query.Filter.Director) is { } name)
            {
                var people = (await provider.SearchEverythingAsync(name, ct).ConfigureAwait(false)).People;
                var personId = people.FirstOrDefault(person => TitleNormalizer.Normalize(person.Name) == TitleNormalizer.Normalize(name))?.Id;
                // TMDB lists a person's titles by their id only.
                if (personId is not > 0) return new([]);
                query = query with
                {
                    PersonId = personId, Acting = query.Acting || query.Filter.Actor is not null, Directing = query.Directing || query.Filter.Director is not null,
                };
            }

            if (query.NetworkId is null && query.Filter.Tags.FirstOrDefault(tag => tag.Field == TitleFields.Studios) is { } studio)
                query = query with { NetworkId = NetworkId(studio.Value) };

            var byKind = await Task.WhenAll(Enum.GetValues<TitleKind>().Select(kind => DiscoverKindAsync(kind, query, ct))).ConfigureAwait(false);
            var listed = byKind.SelectMany(found => found.Titles).DistinctBy(c => (c.TmdbId, c.Kind)).ToList();
            if (byKind.Select(found => found.Problem).FirstOrDefault(p => p is not null) is not { } problem) return new(listed);

            return new(listed.Count > 0 ? listed : null, Failure(problem));
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }
    }

    private async Task<DiscoveredTitles> DiscoverKindAsync(TitleKind kind, DiscoverQuery query, CancellationToken ct)
    {
        try
        {
            return await provider.DiscoverAsync(kind, query, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException e)
        {
            return new([], e.Problem);
        }
    }

    private int? NetworkId(string name) => library.Titles(TitleKind.Show, TitleSort.Name, includeHidden: false)
        .SelectMany(show => show.Facts?.Studios ?? []).FirstOrDefault(network => string.Equals(network.Name, name, StringComparison.OrdinalIgnoreCase))?.Id;

    /// <summary>The local title of an online hit, left out when the viewer can't reach it so a search doesn't reveal it.</summary>
    private int? ReachableTitleId(SearchCandidate candidate)
    {
        var id = titles.LibraryId(candidate.TmdbId, candidate.Kind);
        if (id is null || viewer is not { SeesHidden: false }) return id;

        ArgumentNullException.ThrowIfNull(access);
        return access.CanReachTitle(viewer, id.Value) ? id : null;
    }

    public bool CanRefresh => refresher is not null && viewer is null;

    public Task<RefreshOutcome> RefreshTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
        RunRefreshAsync(tmdbId, kind, () => refresher!.RefreshAsync(tmdbId, kind, ct));

    public Task<RefreshOutcome> RefreshIfDueAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
        RunRefreshAsync(tmdbId, kind, () => refresher!.RefreshIfDueAsync(tmdbId, kind, ct));

    public Task<RefreshOutcome> ConfirmTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
        RunRefreshAsync(tmdbId, kind, () => refresher!.ConfirmAsync(tmdbId, kind, ct));

    private async Task<RefreshOutcome> RunRefreshAsync(int tmdbId, TitleKind kind, Func<Task<RefreshOutcome>> refresh)
    {
        if (!CanRefresh) return new RefreshOutcome(RefreshState.NotAllowed);

        var outcome = await refresh().ConfigureAwait(false);
        if (outcome.State == RefreshState.Updated && kind == TitleKind.Show) ForgetSeasons(tmdbId);

        return outcome;
    }

    // What was kept for a show is from before the refresh.
    private void ForgetSeasons(int tmdbId)
    {
        lock (_seasons)
        {
            foreach (var key in _seasons.Keys.Where(k => k.TmdbId == tmdbId).ToList()) _seasons.Remove(key);
        }
    }

    public async Task<OnlineAnswer<TitleDetails>> GetOnlineDetailsAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        if (!connectivity.IsOnline) return StoredOrOffline(watchlist?.Saved(tmdbId, kind));

        // A title the person already has might have been renewed, and searching for it may be how they check.
        if (CanRefresh && titles.ByTmdb(tmdbId, kind) is not null) await ConfirmTitleAsync(tmdbId, kind, ct).ConfigureAwait(false);

        try
        {
            return new(await provider.GetTitleAsync(tmdbId, kind, ct).ConfigureAwait(false));
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }
    }

    public async Task<OnlineAnswer<TitleDetails>> GetDetailsWithCastAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        if (!connectivity.IsOnline) return StoredOrOffline(provider.Stored(tmdbId, kind) ?? watchlist?.Saved(tmdbId, kind));

        try
        {
            return new(await provider.GetTitleWithCastAsync(tmdbId, kind, ct).ConfigureAwait(false));
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }
    }

    public async Task<OnlineAnswer<PersonCredits>> GetPersonCreditsAsync(int personId, CancellationToken ct)
    {
        if (!connectivity.IsOnline) return new(null, Offline);

        try
        {
            return new(await provider.GetPersonCreditsAsync(personId, ct).ConfigureAwait(false));
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }
    }

    public async Task<OnlineAnswer<PersonDetails>> GetPersonAsync(int personId, CancellationToken ct)
    {
        if (!connectivity.IsOnline) return new(null, Offline);

        try
        {
            return new(await provider.GetPersonAsync(personId, ct).ConfigureAwait(false));
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }
    }

    public Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, CancellationToken ct) =>
        GetOnlineSeasonAsync(tmdbId, season, omdbScores: false, ct);

    public async Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, bool omdbScores, CancellationToken ct)
    {
        var key = (tmdbId, season, omdbScores);
        lock (_seasons)
        {
            // Kept with both ratings, so a season kept before the shown rating changed shows the new one.
            if (!provider.KeepsSeasons && _seasons.TryGetValue(key, out var kept))
                return new(lead is null ? kept : RatingProjection.Apply(kept, lead()));
        }

        // Not kept for the run: the next ask, online again, may have a newer one.
        if (!connectivity.IsOnline)
        {
            return StoredOrOffline(watchlist?.SavedSeason(tmdbId, season) ?? provider.StoredSeason(tmdbId, season));
        }

        try
        {
            var details = omdbScores
                ? await provider.GetSeasonWithOmdbScoresAsync(tmdbId, season, ct).ConfigureAwait(false)
                : await provider.GetSeasonWithOverviewsAsync(tmdbId, season, ct).ConfigureAwait(false);
            // A copy kept here would outlive the provider's own, which it refreshes and completes when it is asked.
            if (provider.KeepsSeasons) return new(details);

            lock (_seasons)
            {
                if (_seasons.Count >= MaxKeptSeasons) _seasons.Clear(); // a few hundred seasons is a long session
                _seasons[key] = details;
            }

            return new(details);
        }
        catch (MetadataUnavailableException e)
        {
            return new(null, Failure(e));
        }
    }

    public IReadOnlyList<string> RecentSearches() => recents?.Recent() ?? [];

    public void RememberSearch(string query) => recents?.Add(query);

    public IReadOnlyList<PaletteCommand> Commands(string filter) => PaletteCommands.Filter(AllCommands, filter);

    private static MetadataProblem Offline => new(UnavailableReason.Offline);

    private static OnlineAnswer<T> StoredOrOffline<T>(T? stored)
        where T : class => new(stored, stored is null ? Offline : null);

    // Why the source could not answer, for the caller. A source that could not be reached is reported, so the next
    // question waits for the connection instead of failing the same way.
    private MetadataProblem Failure(MetadataProblem problem)
    {
        if (problem.Reason == UnavailableReason.Offline) connectivity.ReportOffline();
        return problem;
    }

    private MetadataProblem Failure(MetadataUnavailableException e) => Failure(e.Problem);

    private static OnlineState StateOf(UnavailableReason reason) => reason switch
    {
        UnavailableReason.NoKey => OnlineState.NoKey,
        UnavailableReason.KeyRejected => OnlineState.KeyRejected,
        UnavailableReason.RateLimited => OnlineState.Limited,
        UnavailableReason.Offline => OnlineState.Offline,
        _ => OnlineState.Failed,
    };
}
