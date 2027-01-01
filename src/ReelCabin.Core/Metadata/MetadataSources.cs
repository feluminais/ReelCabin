using System.Collections.Concurrent;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Sends each question to the source that can answer it. Searches go to TMDB while it has a key and to OMDb when only
/// OMDb has one. With both keys OMDb stands in for a search TMDB turns down (its request limit is used up, or it
/// rejects the key). TMDB is asked first every time, so it takes over again as soon as it answers.
/// With neither key Wikidata is asked while <paramref name="keylessOn"/> says so. Without it nothing is asked, and the
/// failure names no service, since a key for either would do.
/// A title or a season is read through <see cref="TitleAssembler"/>. A title one source finds that the app already
/// holds under the other source's key comes back under that key, so it is the same title everywhere.
/// </summary>
public sealed class MetadataSources(
    IMetadataProvider tmdb, IMetadataProvider omdb, Func<bool> hasTmdbKey, Func<bool> hasOmdbKey, TitleAssembler titles, TitleIdStore ids,
    IMetadataProvider? keyless = null, Func<bool>? keylessOn = null)
    : IMetadataProvider
{
    private readonly ConcurrentDictionary<(int Key, TitleKind Kind), bool> _lookedUp = [];
    private volatile MetadataProblem? _standingIn;

    /// <summary>Why OMDb answered the last search in TMDB's place. Null when TMDB answered it, or has no key.</summary>
    public MetadataProblem? StandingInFor => _standingIn;

    public async Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
        await HeldKeysAsync(await AskAsync(s => s.SearchAsync(title, year, kind, ct)).ConfigureAwait(false), ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
        await HeldKeysAsync(await AskAsync(s => s.SearchAnyAsync(query, ct)).ConfigureAwait(false), ct).ConfigureAwait(false);

    public async Task<SearchEverything> SearchEverythingAsync(string query, CancellationToken ct)
    {
        var found = await AskAsync(s => s.SearchEverythingAsync(query, ct)).ConfigureAwait(false);
        return found with { Titles = await HeldKeysAsync(found.Titles, ct).ConfigureAwait(false) };
    }

    private async Task<T> AskAsync<T>(Func<IMetadataProvider, Task<T>> ask)
    {
        if (!hasTmdbKey())
        {
            _standingIn = null;
            if (hasOmdbKey()) return await ask(omdb).ConfigureAwait(false);

            return keyless is not null && keylessOn?.Invoke() == true
                ? await ask(keyless).ConfigureAwait(false)
                : throw new MetadataUnavailableException(UnavailableReason.NoKey, "No TMDB or OMDb key is set.");
        }

        try
        {
            var answer = await ask(tmdb).ConfigureAwait(false);
            _standingIn = null;
            return answer;
        }
        catch (MetadataUnavailableException e) when (e.Reason is UnavailableReason.RateLimited or UnavailableReason.KeyRejected && hasOmdbKey())
        {
            try
            {
                var answer = await ask(omdb).ConfigureAwait(false);
                _standingIn = e.Problem;
                return answer;
            }
            catch (MetadataUnavailableException second) when (!AnswersFirst(second, e))
            {
                throw e;
            }
        }
    }

    // With both sources out, the one that can answer again first says why and when. A rejected key stays rejected.
    private static bool AnswersFirst(MetadataUnavailableException omdb, MetadataUnavailableException tmdb) =>
        tmdb.Reason == UnavailableReason.KeyRejected
            ? omdb.Reason != UnavailableReason.KeyRejected
            : omdb.Reason == UnavailableReason.RateLimited && omdb.RetryAt < tmdb.RetryAt;

    public Task<IReadOnlyList<GenreCandidate>> GetGenresAsync(CancellationToken ct) =>
        hasTmdbKey() ? tmdb.GetGenresAsync(ct) : Task.FromResult<IReadOnlyList<GenreCandidate>>([]);

    public async Task<DiscoveredTitles> DiscoverAsync(TitleKind kind, DiscoverQuery query, CancellationToken ct)
    {
        if (!hasTmdbKey())
            throw new MetadataUnavailableException(UnavailableReason.NoKey, "No TMDB key is set.", service: ApiService.Tmdb);

        var found = await tmdb.DiscoverAsync(kind, query, ct).ConfigureAwait(false);
        return found with { Titles = Keyed(found.Titles, ids.Linked()) };
    }

    /// <summary>A person OMDb named has no credits to look up: OMDb knows people only by name.</summary>
    public async Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct)
    {
        if (personId < 0) return new PersonCredits([], []);

        var credits = await tmdb.GetPersonCreditsAsync(personId, ct).ConfigureAwait(false);
        var linked = ids.Linked();
        return new PersonCredits(Keyed(credits.Acting, linked), Keyed(credits.Directing, linked));
    }

    /// <summary>Null for a person OMDb named.</summary>
    public Task<PersonDetails?> GetPersonAsync(int personId, CancellationToken ct) =>
        personId < 0 ? Task.FromResult<PersonDetails?>(null) : tmdb.GetPersonAsync(personId, ct);

    public async Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct)
    {
        if (await AskAsync(s => s.FindByImdbIdAsync(imdbId, ct)).ConfigureAwait(false) is not { } found) return null;

        if (ImdbKeys.IsImdbKey(found.TmdbId)) return (ids.TmdbKeyed([found]).GetValueOrDefault(found, found.TmdbId), found.Kind);

        if (ids.Linked().TryGetValue(found, out var linked)) return (linked, found.Kind);

        // OMDb found this title while TMDB could not be asked: the answer says which TMDB title it is.
        if (ImdbKeys.FromImdb(imdbId) is { } key && ids.Unlinked().Any(u => u.Key == key && u.Kind == found.Kind))
        {
            ids.Link(key, found.Kind, found.TmdbId);
            return (key, found.Kind);
        }

        return found;
    }

    public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => titles.GetTitleAsync(tmdbId, kind, ct);

    public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) => titles.GetSeasonAsync(showTmdbId, season, ct);

    public Task<string?> GetEpisodeOverviewAsync(string episodeImdbId, CancellationToken ct) => omdb.GetEpisodeOverviewAsync(episodeImdbId, ct);

    /// <summary>TMDB's, for a show it knows. OMDb has no alternative orders.</summary>
    public Task<ShowNumbering?> GetNumberingAsync(int showTmdbId, CancellationToken ct) =>
        ImdbKeys.IsImdbKey(showTmdbId) || !hasTmdbKey() ? Task.FromResult<ShowNumbering?>(null) : tmdb.GetNumberingAsync(showTmdbId, ct);

    /// <summary>The titles found, each under the key the app already holds it by, when it does.</summary>
    private async Task<IReadOnlyList<SearchCandidate>> HeldKeysAsync(IReadOnlyList<SearchCandidate> found, CancellationToken ct)
    {
        if (found.Count == 0) return found;

        if (found.Any(c => ImdbKeys.IsImdbKey(c.TmdbId)))
            return Keyed(found, ids.TmdbKeyed(found.Select(c => (c.TmdbId, c.Kind)).ToList()));

        await LinkSameNamesAsync(found, ct).ConfigureAwait(false);
        return Keyed(found, ids.Linked());
    }

    // A title OMDb found while TMDB could not be asked has no TMDB id yet. When TMDB now finds one of that name, the
    // two may be the same: each is looked up once while the app runs, which one request answers.
    private async Task LinkSameNamesAsync(IReadOnlyList<SearchCandidate> found, CancellationToken ct)
    {
        foreach (var (key, kind, name) in ids.Unlinked())
        {
            if (_lookedUp.ContainsKey((key, kind))) continue;

            var plain = TitleNormalizer.Normalize(name);
            if (!found.Any(c => c.Kind == kind
                                && (TitleNormalizer.Normalize(c.Name) == plain
                                    || (c.OriginalName is { } original && TitleNormalizer.Normalize(original) == plain)))) continue;

            try
            {
                await titles.LinkAsync(key, kind, ct).ConfigureAwait(false);
                _lookedUp.TryAdd((key, kind), true);
            }
            catch (MetadataUnavailableException)
            {
                return; // the next search tries again
            }
        }
    }

    private static IReadOnlyList<SearchCandidate> Keyed(
        IReadOnlyList<SearchCandidate> found, IReadOnlyDictionary<(int TmdbId, TitleKind Kind), int> held) =>
        held.Count == 0
            ? found
            : found.Select(c => held.TryGetValue((c.TmdbId, c.Kind), out var key) ? c with { TmdbId = key } : c).ToList();
}
