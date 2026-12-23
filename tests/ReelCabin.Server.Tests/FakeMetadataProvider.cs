using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Server.Tests;

/// <summary>Answers search, title and season from what a test put in. Nothing else is used by the server.</summary>
public sealed class FakeMetadataProvider : IMetadataProvider
{
    public List<SearchCandidate> Hits { get; } = [];

    public List<(TitleKind Kind, TitleFilter Filter, int? PersonId, bool Acting, bool Directing)> Discoveries { get; } = [];

    public PersonCredits Credits { get; set; } = new([], []);

    public PersonDetails? Person { get; set; }

    public Task<PersonDetails?> GetPersonAsync(int personId, CancellationToken ct) =>
        Failure is null ? Task.FromResult(Person) : throw Failure;

    public Dictionary<(int TmdbId, TitleKind Kind), TitleDetails> Titles { get; } = [];

    public Dictionary<(int TmdbId, int Season), SeasonDetails> Seasons { get; } = [];

    /// <summary>What every question fails with while it is set.</summary>
    public MetadataUnavailableException? Failure { get; set; }

    public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
        Failure is null ? Task.FromResult<IReadOnlyList<SearchCandidate>>(Hits) : throw Failure;

    public Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct) =>
        Failure is null ? Task.FromResult(Credits) : throw Failure;

    public Task<IReadOnlyList<SearchCandidate>> DiscoverAsync(
        TitleKind kind, TitleFilter filter, int? personId, bool acting, bool directing, CancellationToken ct)
    {
        if (Failure is not null) throw Failure;
        Discoveries.Add((kind, filter, personId, acting, directing));
        return Task.FromResult<IReadOnlyList<SearchCandidate>>(Hits.Where(hit => hit.Kind == kind).ToList());
    }

    public List<(int TmdbId, TitleKind Kind)> TitleFetches { get; } = [];

    public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        TitleFetches.Add((tmdbId, kind));
        return Failure is not null ? throw Failure
            : Titles.TryGetValue((tmdbId, kind), out var title) ? Task.FromResult(title) : throw new MetadataUnavailableException(UnavailableReason.Offline);
    }

    public List<(int TmdbId, int Season)> SeasonFetches { get; } = [];

    public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct)
    {
        SeasonFetches.Add((showTmdbId, season));
        return Failure is not null ? throw Failure
            : Seasons.TryGetValue((showTmdbId, season), out var details) ? Task.FromResult(details) : throw new MetadataUnavailableException(UnavailableReason.Offline);
    }

    /// <summary>The seasons asked for with OMDb's scores beside the pack's.</summary>
    public List<(int TmdbId, int Season)> OmdbScoreFetches { get; } = [];

    public Task<SeasonDetails> GetSeasonWithOmdbScoresAsync(int showTmdbId, int season, CancellationToken ct)
    {
        OmdbScoreFetches.Add((showTmdbId, season));
        return GetSeasonAsync(showTmdbId, season, ct);
    }

    public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
        throw new NotSupportedException();
}
