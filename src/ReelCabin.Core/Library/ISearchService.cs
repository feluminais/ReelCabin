using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

/// <summary><see cref="Failed"/>: the service answered with an error.</summary>
public enum OnlineState { Ok, Offline, NoKey, KeyRejected, TooShort, Limited, Failed }

/// <summary>What an online question came back with: the answer, or why there is none.</summary>
/// <param name="Problem">Set when the source could not answer, or not in full. Null with a null <paramref name="Value"/> when nothing says why.</param>
public sealed record OnlineAnswer<T>(T? Value, MetadataProblem? Problem = null)
    where T : class;

/// <param name="LibraryTitleId">The local title with this TMDB id and kind, hidden or not. Null when the library has none.</param>
public sealed record OnlineResult(SearchCandidate Candidate, int? LibraryTitleId);

/// <param name="Library">Titles in the library, found without the network.</param>
/// <param name="Online">TMDB hits. Empty unless <paramref name="State"/> is <see cref="OnlineState.Ok"/>.</param>
/// <param name="State">Why <paramref name="Online"/> is what it is, for the palette to explain.</param>
/// <param name="People">People TMDB found for the query.</param>
/// <param name="Problem">For a <paramref name="State"/> that is a failure: which service, and when it ends if known.</param>
public sealed record SearchResults(
    IReadOnlyList<TitleCard> Library, IReadOnlyList<OnlineResult> Online, OnlineState State,
    IReadOnlyList<PersonCandidate>? People = null, MetadataProblem? Problem = null, IReadOnlyList<string>? Genres = null)
{
    /// <summary>Why there are no online hits, when <see cref="State"/> is a failure. The reason alone when nothing more came with it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public MetadataProblem? Failure => Problem ?? State switch
    {
        OnlineState.Offline => new MetadataProblem(UnavailableReason.Offline),
        OnlineState.NoKey => new MetadataProblem(UnavailableReason.NoKey),
        OnlineState.KeyRejected => new MetadataProblem(UnavailableReason.KeyRejected),
        OnlineState.Limited => new MetadataProblem(UnavailableReason.RateLimited),
        OnlineState.Failed => new MetadataProblem(UnavailableReason.ServerError),
        _ => null,
    };
}

/// <summary>A <c>&gt;</c> command in the palette.</summary>
public sealed record PaletteCommand(string Id, string Label);

/// <summary>Behind the Ctrl+F palette. It does no debouncing: the palette view model waits 300 ms between keystrokes.</summary>
public interface ISearchService
{
    /// <summary>
    /// Library results are computed before the network is touched and are always returned. A TMDB failure
    /// shows up in <see cref="SearchResults.State"/>. Nothing is thrown for it. Cancelling throws
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<SearchResults> SearchAsync(string query, CancellationToken ct);

    /// <summary>
    /// Titles only, for picking the right one by hand: up to a page of online hits, or why there are none. A year at the
    /// end of <paramref name="query"/> is read as the title's year when the whole text finds nothing.
    /// </summary>
    /// <param name="kind">Null searches both.</param>
    Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> SearchTitlesAsync(string query, TitleKind? kind, CancellationToken ct) =>
        Task.FromResult(new OnlineAnswer<IReadOnlyList<SearchCandidate>>(null));

    /// <summary>
    /// The online titles that match a filter, movies before shows, or why there are none. Empty when TMDB has no way to
    /// list titles by it. When TMDB answered only in part, the titles it gave come with why the rest are missing.
    /// </summary>
    Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> DiscoverAsync(DiscoverQuery query, CancellationToken ct) =>
        Task.FromResult(new OnlineAnswer<IReadOnlyList<SearchCandidate>>(null));

    /// <summary>
    /// The details of an online hit, or why the source cannot give them. A title on the watchlist answers offline from
    /// what is stored.
    /// </summary>
    Task<OnlineAnswer<TitleDetails>> GetOnlineDetailsAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>
    /// One season of an online show with each episode's rating and description, or why the source cannot give it.
    /// Reopening a show asks the source nothing while the season last answered is still good.
    /// </summary>
    Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, CancellationToken ct);

    /// <summary>
    /// The same season. With <paramref name="omdbScores"/> it also carries IMDb's scores as OMDb's API has them beside
    /// the IMDb pack's (<see cref="EpisodeDetails.OmdbScore"/>), which is one OMDb request for a season the pack rates.
    /// </summary>
    Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, bool omdbScores, CancellationToken ct) =>
        GetOnlineSeasonAsync(tmdbId, season, ct);

    /// <summary>
    /// The title with every actor its source lists (<see cref="TitleDetails.Cast"/>), for the title page. Unlike
    /// <see cref="GetOnlineDetailsAsync"/> it never refreshes a library title. Offline it answers from what is stored.
    /// </summary>
    Task<OnlineAnswer<TitleDetails>> GetDetailsWithCastAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
        Task.FromResult(new OnlineAnswer<TitleDetails>(null));

    /// <summary>A person's movies and shows, or why TMDB cannot give them (nothing at all, for a viewer).</summary>
    Task<OnlineAnswer<PersonCredits>> GetPersonCreditsAsync(int personId, CancellationToken ct) =>
        Task.FromResult(new OnlineAnswer<PersonCredits>(null));

    /// <summary>Who a person is, or why TMDB cannot say. Nothing at all for a person only OMDb named.</summary>
    Task<OnlineAnswer<PersonDetails>> GetPersonAsync(int personId, CancellationToken ct) =>
        Task.FromResult(new OnlineAnswer<PersonDetails>(null));

    /// <summary>The person may refresh titles here. False for a viewer, whose refreshes would use the owner's request limits.</summary>
    bool CanRefresh { get; }

    /// <summary>Refetches the title and the cached seasons of it, whatever is stored. See <see cref="MetadataRefresher.RefreshAsync"/>.</summary>
    Task<RefreshOutcome> RefreshTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>The daily check of an ongoing show. <see cref="RefreshState.NotDue"/> when nothing is due.</summary>
    Task<RefreshOutcome> RefreshIfDueAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>
    /// The refetch made when a library title is opened from search, so a renewed show is noticed. See
    /// <see cref="MetadataRefresher.ConfirmAsync"/>. Seasons this service kept for the show are dropped when it updated.
    /// </summary>
    Task<RefreshOutcome> ConfirmTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>The last searches the person opened a result of, newest first, at most 20.</summary>
    IReadOnlyList<string> RecentSearches();

    /// <summary>Adds a search to <see cref="RecentSearches"/>. Blank text is ignored.</summary>
    void RememberSearch(string query);

    /// <summary>The commands whose label has a word starting with <paramref name="filter"/> (case-insensitive). All of them for an empty filter.</summary>
    IReadOnlyList<PaletteCommand> Commands(string filter);
}
