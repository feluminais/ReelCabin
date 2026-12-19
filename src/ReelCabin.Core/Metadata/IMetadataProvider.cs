using ReelCabin.Core.Library;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Source of titles, posters, ratings and episode lists. Ids are TMDB's, or below zero for an IMDb title read from
/// OMDb (see <see cref="ImdbKeys"/>). Every method throws
/// <see cref="MetadataUnavailableException"/> when the source cannot answer.
/// </summary>
public interface IMetadataProvider
{
    Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct);

    /// <summary>Movies and shows matching a free-text query, for the search palette.</summary>
    Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct);

    /// <summary><see cref="SearchAnyAsync"/> with the people the same search found.</summary>
    async Task<SearchEverything> SearchEverythingAsync(string query, CancellationToken ct) =>
        new(await SearchAnyAsync(query, ct).ConfigureAwait(false), []);

    /// <summary>Genres available for online discovery. Empty from a source that does not expose them.</summary>
    Task<IReadOnlyList<GenreCandidate>> GetGenresAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<GenreCandidate>>([]);

    /// <summary>Titles matching a genre, person and/or year filter. Empty from a source without discovery.</summary>
    Task<IReadOnlyList<SearchCandidate>> DiscoverAsync(
        TitleKind kind, TitleFilter filter, int? personId, bool acting, bool directing, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SearchCandidate>>([]);

    /// <summary>What a person acted in and directed. Empty from a source that knows no people.</summary>
    Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct) => Task.FromResult(new PersonCredits([], []));

    /// <summary>Who a person is. Null from a source that knows no people.</summary>
    Task<PersonDetails?> GetPersonAsync(int personId, CancellationToken ct) => Task.FromResult<PersonDetails?>(null);

    Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct);

    Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>The title with its whole <see cref="TitleDetails.Cast"/>, for a page that lists it.</summary>
    Task<TitleDetails> GetTitleWithCastAsync(int tmdbId, TitleKind kind, CancellationToken ct) => GetTitleAsync(tmdbId, kind, ct);

    Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct);

    /// <summary>
    /// The season with every episode's description. A source that lists a season without them (OMDb) asks once per
    /// episode, so this is for a person looking at the show, not for identification.
    /// </summary>
    Task<SeasonDetails> GetSeasonWithOverviewsAsync(int showTmdbId, int season, CancellationToken ct) => GetSeasonAsync(showTmdbId, season, ct);

    /// <summary>
    /// <see cref="GetSeasonWithOverviewsAsync"/>, with IMDb's scores as OMDb's API has them beside the IMDb pack's,
    /// from a provider that keeps both.
    /// </summary>
    Task<SeasonDetails> GetSeasonWithOmdbScoresAsync(int showTmdbId, int season, CancellationToken ct) =>
        GetSeasonWithOverviewsAsync(showTmdbId, season, ct);

    /// <summary>
    /// The show's season names in every language and its alternative episode orders, for a file numbered differently
    /// from the show's seasons. Null from a source that has none.
    /// </summary>
    Task<ShowNumbering?> GetNumberingAsync(int showTmdbId, CancellationToken ct) => Task.FromResult<ShowNumbering?>(null);

    /// <summary>An episode's description by the episode's own IMDb id. Null from a source that has none.</summary>
    Task<string?> GetEpisodeOverviewAsync(string episodeImdbId, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>
    /// The provider stores the seasons it hands out and decides itself when one is fetched again, so asking it twice
    /// costs no second request and a caller keeps no copy of its own.
    /// </summary>
    bool KeepsSeasons => false;

    /// <summary>The season as the provider last stored it, without asking the source. Null when it stores none.</summary>
    SeasonDetails? StoredSeason(int showTmdbId, int season) => null;

    /// <summary>The stored title, however old, without asking the source. Null from a source that keeps none.</summary>
    TitleDetails? Stored(int tmdbId, TitleKind kind) => null;
}
