using System.Collections.Concurrent;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>What a refresh fetched, shaped for the source in use.</summary>
public sealed record CacheRefresh(TitleDetails Details, IReadOnlyList<SeasonDetails> Seasons);

/// <summary>
/// The provider the app talks to: it answers from the database where it can and asks <c>inner</c> (TMDB) where it
/// cannot. Titles in the library, or on the watchlist, are kept in the <see cref="CacheScope.Library"/> scope and a finished show or a movie
/// is never fetched again on its own. An ongoing show is checked once a day. Anything else is in the
/// <see cref="CacheScope.Search"/> scope and is good for one day. When <c>inner</c> cannot answer, an older copy is
/// served rather than an error.
/// </summary>
/// <remarks>
/// The cache stores the TMDB and the IMDb rating side by side and says which one leads when it hands a model out, by
/// <paramref name="source"/>, so switching needs no fetch. IMDb ratings are fetched while <paramref name="imdbWanted"/>
/// says so (an OMDb key is set). A title cached before that is completed with an IMDb-only request the next time it is
/// read. A title OMDb answered (<see cref="TitleDetails.AnsweredBy"/>) comes with its IMDb rating and needs no second request.
/// <paramref name="lacks"/> says that reading a stored title again would add to it (<see cref="TitleAssembler.Lacks"/>).
/// A stored season in which OMDb left out the score of an episode TMDB has votes for is asked for again when it is
/// read: a day after the last answer while one of those episodes is new, a week after it otherwise. That is one OMDb
/// request per such season, made as background work, and none for a while after one failed.
/// </remarks>
public sealed class MetadataCache(
    IMetadataProvider inner,
    MetadataCacheStore store,
    Func<int, TitleKind, bool> inLibrary,
    Func<RatingSource> source,
    IRatingLookup? ratings = null,
    TimeProvider? time = null,
    Func<bool>? imdbWanted = null,
    ActivityHub? hub = null,
    Func<TitleDetails, bool>? lacks = null) : IMetadataProvider
{
    /// <summary>How long a search-scope entry, and an ongoing show in the library, is good for.</summary>
    public static readonly TimeSpan Daily = TimeSpan.FromHours(24);

    /// <summary>How long a season with a missing IMDb score waits for the next look once its episodes are no longer new.</summary>
    public static readonly TimeSpan Weekly = TimeSpan.FromDays(7);

    /// <summary>How long after its air date an episode still counts as new: IMDb scores arrive in these weeks.</summary>
    public const int NewEpisodeDays = 30;

    /// <summary>
    /// How long no season is asked for again after OMDb failed to answer one, unless OMDb says when it can. A title one of
    /// its sources gave no answer for waits as long.
    /// </summary>
    public static readonly TimeSpan RecheckPause = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private long _recheckAfter; // UTC ticks. Read and written from any thread
    private readonly ConcurrentDictionary<(int TmdbId, TitleKind Kind), DateTimeOffset> _fillAfter = new(); // titles a source gave no answer for

    // ---- IMetadataProvider ----------------------------------------------------------------------

    public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
        inner.SearchAsync(title, year, kind, ct);

    public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
        inner.FindByImdbIdAsync(imdbId, ct);

    /// <summary>Never cached. Candidates the cache already knows get their IMDb rating. No request is made for the others.</summary>
    public async Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
        WithKnownRatings(await inner.SearchAnyAsync(query, ct).ConfigureAwait(false));

    /// <summary>Never cached, like <see cref="SearchAnyAsync"/>.</summary>
    public async Task<SearchEverything> SearchEverythingAsync(string query, CancellationToken ct)
    {
        var found = await inner.SearchEverythingAsync(query, ct).ConfigureAwait(false);
        return found with { Titles = WithKnownRatings(found.Titles) };
    }

    public Task<IReadOnlyList<GenreCandidate>> GetGenresAsync(CancellationToken ct) => inner.GetGenresAsync(ct);

    public async Task<DiscoveredTitles> DiscoverAsync(TitleKind kind, DiscoverQuery query, CancellationToken ct)
    {
        var found = await inner.DiscoverAsync(kind, query, ct).ConfigureAwait(false);
        return found with { Titles = WithKnownRatings(found.Titles) };
    }

    /// <summary>
    /// Kept in memory for a day, so going back to a person's page asks nothing. The ratings are worked out on each read,
    /// so a rating switch shows at once.
    /// </summary>
    public async Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct)
    {
        PersonCredits? found = null;
        lock (_people)
        {
            if (_people.TryGetValue(personId, out var kept) && _clock.GetUtcNow() - kept.At < Daily) found = kept.Credits;
        }

        if (found is null)
        {
            found = await inner.GetPersonCreditsAsync(personId, ct).ConfigureAwait(false);
            lock (_people)
            {
                if (_people.Count >= MaxPeopleKept) _people.Clear();
                _people[personId] = (found, _clock.GetUtcNow());
            }
        }

        return new PersonCredits(WithKnownRatings(found.Acting), WithKnownRatings(found.Directing));
    }

    /// <summary>How many people's credits are kept in memory before they are all let go.</summary>
    public const int MaxPeopleKept = 200;

    private readonly Dictionary<int, (PersonCredits Credits, DateTimeOffset At)> _people = [];

    /// <summary>Kept in memory for a day, like their credits.</summary>
    public async Task<PersonDetails?> GetPersonAsync(int personId, CancellationToken ct)
    {
        lock (_details)
        {
            if (_details.TryGetValue(personId, out var kept) && _clock.GetUtcNow() - kept.At < Daily) return kept.Person;
        }

        var person = await inner.GetPersonAsync(personId, ct).ConfigureAwait(false);
        lock (_details)
        {
            if (_details.Count >= MaxPeopleKept) _details.Clear();
            _details[personId] = (person, _clock.GetUtcNow());
        }

        return person;
    }

    private readonly Dictionary<int, (PersonDetails? Person, DateTimeOffset At)> _details = [];

    private List<SearchCandidate> WithKnownRatings(IReadOnlyList<SearchCandidate> found)
    {
        var chosen = source();
        return found.Select(c =>
        {
            var scope = inLibrary(c.TmdbId, c.Kind) ? CacheScope.Library : CacheScope.Search;
            var details = store.GetTitle(scope, c.TmdbId, c.Kind)?.Details;
            var rated = RatingProjection.Apply(c, details?.ImdbRating, chosen, details?.ImdbVotes ?? 0);
            return c.Kind == TitleKind.Show && details?.Facts?.EpisodeCount is > 0 and var total
                ? rated with { ShowEpisodes = total } : rated;
        }).ToList();
    }

    public async Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var scope = ScopeOf(tmdbId, kind);
        var entry = store.GetTitle(scope, tmdbId, kind);
        if (entry is not null && IsFresh(scope, entry))
        {
            (entry, _) = await CompleteImdbAsync(scope, entry, ct).ConfigureAwait(false);
            return RatingProjection.Apply(entry.Details, source());
        }

        try
        {
            var (details, imdbAt) = await PrepareTitleAsync(tmdbId, kind, entry, ct).ConfigureAwait(false);
            var now = _clock.GetUtcNow();
            store.PutTitle(scope, RatingProjection.Raw(details), now, imdbAt);
            hub?.Resolve(StoredKey(tmdbId, kind));
            return RatingProjection.Apply(details with { FetchedAt = now }, source());
        }
        catch (MetadataUnavailableException e) when (entry is not null)
        {
            LogStored(tmdbId, kind, entry.Details.Name, e);
            return RatingProjection.Apply(entry.Details, source());
        }
    }

    /// <summary>
    /// The title with everything its page shows. A title stored before some of it was collected (the whole cast, the
    /// seasons' names, the fields a source that is on now adds) is fetched once more. When that fails, the stored copy
    /// is served. A title one of its sources gave no answer for waits before it is fetched for its fields again: for
    /// <see cref="RecheckPause"/>, or until the time that source named. An OMDb title is not fetched for its cast: OMDb's
    /// answer has no more names than the stored one.
    /// </summary>
    public async Task<TitleDetails> GetTitleWithCastAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var details = await GetTitleAsync(tmdbId, kind, ct).ConfigureAwait(false);
        var older = details.AnsweredBy(TitleSource.Tmdb) && (details.Cast is null || (kind == TitleKind.Show && details.SeasonNames is null));
        var waits = _fillAfter.TryGetValue((tmdbId, kind), out var after) && _clock.GetUtcNow() < after;
        if (!older && (waits || !LacksFields(details))) return details;

        try
        {
            return await FetchTitleAsync(tmdbId, kind, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException)
        {
            return details;
        }
    }

    /// <summary>Reading this stored title again would add fields to it.</summary>
    public bool LacksFields(TitleDetails stored) => lacks?.Invoke(stored) == true;

    /// <summary>
    /// Fetches the title again, whatever the cache says, and stores it. A show's seasons stay as they are, and so does
    /// an IMDb rating that was looked up already: what is missing is other fields, and the rating can cost a request.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">The source could not answer.</exception>
    public async Task<TitleDetails> FetchTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var scope = ScopeOf(tmdbId, kind);
        var (fresh, imdbAt) = await PrepareTitleAsync(tmdbId, kind, store.GetTitle(scope, tmdbId, kind), ct, keepRating: true).ConfigureAwait(false);
        return StoreFetched(scope, fresh, imdbAt);
    }

    private TitleDetails StoreFetched(CacheScope scope, TitleDetails fresh, DateTimeOffset? imdbAt)
    {
        var now = _clock.GetUtcNow();
        store.PutTitle(scope, RatingProjection.Raw(fresh), now, imdbAt);
        return RatingProjection.Apply(fresh with { FetchedAt = now }, source());
    }

    /// <summary>
    /// Fetches a stored title again as <see cref="FetchTitleAsync"/> does, unless a source that filled it cannot answer
    /// now: then it stays as it is, since the new copy would have less.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">A source could not answer. Nothing was stored.</exception>
    public async Task<TitleDetails> RenewTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var scope = ScopeOf(tmdbId, kind);
        var (fresh, imdbAt) = await PrepareTitleAsync(tmdbId, kind, store.GetTitle(scope, tmdbId, kind), ct, keepRating: true).ConfigureAwait(false);
        if (fresh.Unfilled is { } problem) throw new MetadataUnavailableException(problem.Reason, retryAt: problem.RetryAt, service: problem.Service);

        return StoreFetched(scope, fresh, imdbAt);
    }

    /// <summary>Fetches one stored season again. The IMDb ratings it was given are kept and not looked up.</summary>
    /// <exception cref="MetadataUnavailableException">The source could not answer. Nothing was stored.</exception>
    public async Task<SeasonDetails> RenewSeasonAsync(int showTmdbId, int season, CancellationToken ct)
    {
        var scope = ScopeOf(showTmdbId, TitleKind.Show);
        var (details, imdbAt, _) = await PrepareSeasonAsync(showTmdbId, season, store.GetTitle(scope, showTmdbId, TitleKind.Show)?.Details,
            store.GetSeason(scope, showTmdbId, season), ct, keepRatings: true).ConfigureAwait(false);
        if (!details.IsUnlisted) store.PutSeason(scope, showTmdbId, details, _clock.GetUtcNow(), imdbAt);
        return details;
    }

    /// <summary>What is stored for the title, however old, without asking the source. Null if nothing is.</summary>
    public TitleDetails? Stored(int tmdbId, TitleKind kind) =>
        store.GetTitle(ScopeOf(tmdbId, kind), tmdbId, kind) is { } entry ? RatingProjection.Apply(entry.Details, source()) : null;

    public bool KeepsSeasons => true;

    /// <summary>The stored season of a show, however old, without asking the source. Null if there is none.</summary>
    public SeasonDetails? StoredSeason(int showTmdbId, int season)
    {
        var scope = ScopeOf(showTmdbId, TitleKind.Show);
        if (store.GetSeason(scope, showTmdbId, season) is not { } entry) return null;
        var id = store.GetTitle(scope, showTmdbId, TitleKind.Show)?.Details.ImdbId;
        return RatingProjection.Apply(WithPackRatings(entry.Details, id, showTmdbId), source()) with { ShowImdbId = id };
    }

    // The pack's scores for a season it can place by title, or numbers that continue across seasons. The same season
    // when it can do neither.
    private SeasonDetails WithPackRatings(SeasonDetails season, string? id, int showTmdbId)
    {
        if (!ImdbOn || id is null || season.AnsweredBy(TitleSource.Omdb, showTmdbId)
            || season.Episodes.All(e => e.ImdbFromFile)) return season;
        if (ratings!.PlaceSeason(id, season) is { } placed) return placed;
        return ratings.AbsoluteRatings(id, season) is { } found ? WithImdb(season, found) : season;
    }

    /// <summary>
    /// The title with its <see cref="TitleDetails.Facts"/>, fetched once when the stored copy was made before they were
    /// collected. Unlike <see cref="GetTitleAsync"/> it says so when the source cannot answer.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">A fetch was needed and the source could not answer.</exception>
    public async Task<TitleDetails> GetFactsAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var scope = ScopeOf(tmdbId, kind);
        return store.GetTitle(scope, tmdbId, kind)?.Details is { Facts: not null } stored
            ? RatingProjection.Apply(stored, source())
            : await FetchTitleAsync(tmdbId, kind, ct).ConfigureAwait(false);
    }

    public async Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct)
    {
        var scope = ScopeOf(showTmdbId, TitleKind.Show);
        var title = store.GetTitle(scope, showTmdbId, TitleKind.Show);
        var entry = store.GetSeason(scope, showTmdbId, season);
        if (entry is not null && SeasonIsFresh(scope, entry, title))
        {
            (entry, _) = await CompleteImdbAsync(scope, showTmdbId, entry, title, ct).ConfigureAwait(false);
            return RatingProjection.Apply(entry.Details, source()) with { ShowImdbId = title?.Details.ImdbId };
        }

        try
        {
            var (details, imdbAt, _) = await PrepareSeasonAsync(showTmdbId, season, title?.Details, entry, ct).ConfigureAwait(false);
            if (details.IsUnlisted) return entry is null ? details : RatingProjection.Apply(entry.Details, source()); // keeps a list that is stored

            store.PutSeason(scope, showTmdbId, details, _clock.GetUtcNow(), imdbAt);
            hub?.Resolve(StoredKey(showTmdbId, TitleKind.Show));
            return RatingProjection.Apply(details, source()) with { ShowImdbId = title?.Details.ImdbId };
        }
        catch (MetadataUnavailableException e) when (entry is not null)
        {
            LogStored(showTmdbId, TitleKind.Show, title?.Details.Name, e);
            return RatingProjection.Apply(WithPackRatings(entry.Details, title?.Details.ImdbId, showTmdbId), source()) with
            {
                RatingsIssue = SeasonRatingsIssue.RefreshFailed,
                ShowImdbId = title?.Details.ImdbId,
            };
        }
    }

    /// <summary>
    /// The season with each episode's description. A season OMDb answered lists its episodes without one, so each
    /// missing description costs a request, made once until the season comes from its source again. When OMDb stops
    /// answering, the season comes back with the descriptions it has.
    /// </summary>
    public async Task<SeasonDetails> GetSeasonWithOverviewsAsync(int showTmdbId, int season, CancellationToken ct)
    {
        var details = await GetSeasonAsync(showTmdbId, season, ct).ConfigureAwait(false);
        if (details.RatingsIssue is not null
            || details.Episodes.All(e => e.Overview is not null || e.OverviewAsked || e.ImdbId is null)) return details;

        var scope = ScopeOf(showTmdbId, TitleKind.Show);
        if (store.GetSeason(scope, showTmdbId, season) is not { } entry) return details;

        var episodes = entry.Details.Episodes.ToList();
        for (var i = 0; i < episodes.Count; i++)
        {
            if (episodes[i] is not { Overview: null, OverviewAsked: false, ImdbId: { } imdbId }) continue;

            try
            {
                episodes[i] = episodes[i] with
                {
                    Overview = await inner.GetEpisodeOverviewAsync(imdbId, ct).ConfigureAwait(false),
                    OverviewAsked = true,
                };
            }
            catch (MetadataUnavailableException)
            {
                break;
            }
        }

        var filled = entry.Details with { Episodes = episodes };
        store.PutSeason(scope, showTmdbId, filled, entry.FetchedAt, entry.ImdbFetchedAt);
        return RatingProjection.Apply(filled, source()) with { ShowImdbId = details.ShowImdbId };
    }

    /// <summary>
    /// <see cref="GetSeasonWithOverviewsAsync"/>, with IMDb's scores as OMDb's API has them beside the IMDb pack's
    /// (<see cref="EpisodeDetails.OmdbScore"/>). The pack answers a season it rates without OMDb, so this is one OMDb
    /// request for such a season, made once until the season comes from its source again. When OMDb cannot answer,
    /// the season comes back as it is, with <see cref="SeasonRatingsIssue.ImdbUnavailable"/>.
    /// </summary>
    public async Task<SeasonDetails> GetSeasonWithOmdbScoresAsync(int showTmdbId, int season, CancellationToken ct)
    {
        var details = await GetSeasonWithOverviewsAsync(showTmdbId, season, ct).ConfigureAwait(false);
        var scope = ScopeOf(showTmdbId, TitleKind.Show);
        if (!ImdbOn || details.ShowImdbId is not { } imdbId || store.GetSeason(scope, showTmdbId, season) is not { } entry
            || entry.Details.OmdbAsked || !entry.Details.Episodes.Any(e => e.ImdbFromFile)) return details;

        IReadOnlyDictionary<int, ImdbRating>? found;
        try
        {
            found = await ratings!.GetOmdbSeasonAsync(imdbId, season, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException e)
        {
            LogImdb(imdbId, store.GetTitle(scope, showTmdbId, TitleKind.Show)?.Details.Name, e);
            return details with { RatingsIssue = SeasonRatingsIssue.ImdbUnavailable };
        }

        if (found is null) return details; // OMDb has no key

        hub?.Resolve(ImdbKey(imdbId));
        var filled = WithOmdb(await PlaceAsync(entry.Details, imdbId, found, ct).ConfigureAwait(false), found);
        store.PutSeason(scope, showTmdbId, filled, entry.FetchedAt, entry.ImdbFetchedAt);
        return RatingProjection.Apply(filled, source()) with { ShowImdbId = imdbId, RatingsIssue = details.RatingsIssue };
    }

    public Task<string?> GetEpisodeOverviewAsync(string episodeImdbId, CancellationToken ct) => inner.GetEpisodeOverviewAsync(episodeImdbId, ct);

    /// <summary>How long a show's stored numbering is used before it is asked for again.</summary>
    public static readonly TimeSpan NumberingLifetime = TimeSpan.FromDays(30);

    /// <summary>
    /// The stored numbering while it is younger than <see cref="NumberingLifetime"/>, else the source's. When the source
    /// cannot answer, an older copy is served.
    /// </summary>
    public async Task<ShowNumbering?> GetNumberingAsync(int showTmdbId, CancellationToken ct)
    {
        var stored = store.GetNumbering(showTmdbId);
        var now = _clock.GetUtcNow();
        if (stored is { } fresh && now - fresh.FetchedAt < NumberingLifetime) return fresh.Numbering;

        try
        {
            var numbering = await inner.GetNumberingAsync(showTmdbId, ct).ConfigureAwait(false);
            if (numbering is not null) store.PutNumbering(showTmdbId, numbering, now);
            return numbering ?? stored?.Numbering;
        }
        catch (MetadataUnavailableException) when (stored is not null)
        {
            return stored.Value.Numbering;
        }
    }

    /// <summary>
    /// Fetches one season again whatever the cache says and returns what the sources answered now. The cache keeps the
    /// IMDb score it had for an episode this answer leaves out, so the stored season can hold a score the result lacks.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">The source could not answer.</exception>
    public async Task<SeasonDetails> RefreshEpisodeRatingsAsync(int showId, int season, CancellationToken ct)
    {
        var scope = ScopeOf(showId, TitleKind.Show);
        var title = store.GetTitle(scope, showId, TitleKind.Show)?.Details
            ?? await GetTitleAsync(showId, TitleKind.Show, ct).ConfigureAwait(false);
        var entry = store.GetSeason(scope, showId, season);
        var (details, imdbAt, observed) = await PrepareSeasonAsync(showId, season, title, entry, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        store.PutSeason(scope, showId, details, _clock.GetUtcNow(), imdbAt);
        return observed;
    }

    // ---- refresh --------------------------------------------------------------------------------

    /// <summary>
    /// Fetches the title again whatever the cache says, which also re-reads whether a show is still running. A full
    /// refresh also fetches every cached season. Otherwise only the newest cached one, and the one before it while the
    /// newest has not started. A library show also gets every regular season the cache does not hold yet. Everything is
    /// fetched before anything is written, so a failure leaves the cache, and the updated time, as it was.
    /// </summary>
    /// <param name="keepRatings">
    /// For a refresh nobody asked for: the IMDb ratings that are stored are kept and not looked up, and so is what a
    /// second source gave when it cannot answer now.
    /// </param>
    /// <exception cref="MetadataUnavailableException">The source could not answer.</exception>
    public async Task<CacheRefresh> RefreshAsync(int tmdbId, TitleKind kind, bool full, CancellationToken ct, bool keepRatings = false)
    {
        var scope = ScopeOf(tmdbId, kind);
        var stored = store.GetTitle(scope, tmdbId, kind);
        var (title, titleImdbAt) = await PrepareTitleAsync(tmdbId, kind, stored, ct, keepRatings).ConfigureAwait(false);
        if (keepRatings && title.Unfilled is not null && stored is not null) title = TitleMerge.Fill(title, stored.Details);

        var seasons = new List<(SeasonDetails Details, DateTimeOffset? ImdbAt)>();
        if (kind == TitleKind.Show)
        {
            var cached = store.CachedSeasonNumbers(scope, tmdbId);
            var numbers = full ? cached : cached.TakeLast(cached.Count > 1 && !HasStarted(scope, tmdbId, cached[^1]) ? 2 : 1);
            foreach (var number in numbers)
            {
                var (details, imdbAt, _) = await PrepareSeasonAsync(tmdbId, number, title, store.GetSeason(scope, tmdbId, number), ct, keepRatings)
                    .ConfigureAwait(false);
                seasons.Add((details, imdbAt));
            }

            // A library show also gets the regular seasons it never fetched: a new one, or one with no files.
            var unseen = scope == CacheScope.Library ? title.SeasonNumbers.Where(n => n > 0 && !cached.Contains(n)) : [];
            foreach (var number in unseen)
            {
                try
                {
                    var (details, imdbAt, _) = await PrepareSeasonAsync(tmdbId, number, title, null, ct).ConfigureAwait(false);
                    seasons.Add((details, imdbAt));
                }
                catch (MetadataUnavailableException e) when (e.IsAboutOneEntry)
                {
                    // Left for a later refresh, so one season the source rejects does not fail the title.
                }
            }
        }

        var now = _clock.GetUtcNow();
        store.PutTitle(scope, RatingProjection.Raw(title), now, titleImdbAt);
        seasons.RemoveAll(s => s.Details.IsUnlisted);
        foreach (var (details, imdbAt) in seasons) store.PutSeason(scope, tmdbId, details, now, imdbAt);
        hub?.Resolve(StoredKey(tmdbId, kind));

        var chosen = source();
        return new CacheRefresh(
            RatingProjection.Apply(title with { FetchedAt = now }, chosen),
            seasons.Select(s => RatingProjection.Apply(s.Details, chosen)).ToList());
    }

    // A season is listed as soon as it is announced, often while the one before it still airs.
    private bool HasStarted(CacheScope scope, int showTmdbId, int season)
    {
        var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        return store.GetSeason(scope, showTmdbId, season)?.Details.Episodes.Any(e => e.AirDate <= today) == true;
    }

    /// <summary>The daily check: null when the title is not cached or is not due, otherwise a partial refresh.</summary>
    public async Task<CacheRefresh?> RefreshIfDueAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var scope = ScopeOf(tmdbId, kind);
        if (store.GetTitle(scope, tmdbId, kind) is not { } entry || IsFresh(scope, entry)) return null;

        return await RefreshAsync(tmdbId, kind, full: false, ct).ConfigureAwait(false);
    }

    /// <summary>When the title's details last came from the source, or null if they never did.</summary>
    public DateTimeOffset? UpdatedAt(int tmdbId, TitleKind kind) =>
        store.GetTitle(ScopeOf(tmdbId, kind), tmdbId, kind)?.FetchedAt;

    /// <summary>Both ratings of every library title, for keeping the library's own rows in step.</summary>
    public IReadOnlyList<(int TmdbId, TitleKind Kind, double? Tmdb, double? Imdb)> StoredRatings() =>
        store.AllTitles(CacheScope.Library)
            .Select(t => (t.Details.TmdbId, t.Details.Kind, t.Details.TmdbValue, t.Details.ImdbRating))
            .ToList();

    /// <summary>
    /// Gives every stored library title and season the ratings <paramref name="data"/> has for it, without the network.
    /// A rating the data lacks stays as it was, so a score from OMDb or an earlier file is not lost.
    /// </summary>
    /// <returns>How many titles and seasons changed.</returns>
    public int ApplyImdb(ImdbDataset data)
    {
        var now = _clock.GetUtcNow();
        var changed = 0;
        foreach (var title in store.AllTitles(CacheScope.Library))
        {
            var details = title.Details;
            if (details.ImdbId is not { } imdbId || details.IsOmdbs) continue;

            if (data.Title(imdbId) is { } rating && (details.ImdbRating != rating.Value || details.ImdbVotes != rating.Votes))
            {
                store.PutTitle(CacheScope.Library, details with { ImdbRating = rating.Value, ImdbVotes = rating.Votes }, title.FetchedAt, now);
                changed++;
            }

            if (details.Kind != TitleKind.Show) continue;

            foreach (var season in store.CachedSeasonNumbers(CacheScope.Library, details.TmdbId))
            {
                if (store.GetSeason(CacheScope.Library, details.TmdbId, season) is not { } entry) continue;

                SeasonDetails merged;
                if (data.Rate(imdbId, entry.Details) is { } placed)
                {
                    merged = placed;
                }
                else
                {
                    var found = data.AbsoluteRatings(imdbId, entry.Details) ?? data.Season(imdbId, season);
                    if (found.Count == 0) continue;

                    merged = WithImdb(entry.Details, found);
                }

                if (merged.Episodes.SequenceEqual(entry.Details.Episodes)) continue;

                store.PutSeason(CacheScope.Library, details.TmdbId, merged, entry.FetchedAt, now);
                changed++;
            }
        }

        return changed;
    }

    /// <summary>
    /// Library titles and seasons whose IMDb rating was never looked up, though the title has an IMDb id. Each one is
    /// one request to OMDb, or none when IMDb's file is loaded.
    /// </summary>
    public IReadOnlyList<(int TmdbId, TitleKind Kind, int? Season)> MissingImdb()
    {
        var missing = new List<(int, TitleKind, int?)>();
        foreach (var title in store.AllTitles(CacheScope.Library))
        {
            if (title.Details.ImdbId is null || title.Details.IsOmdbs) continue;

            if (title.ImdbFetchedAt is null) missing.Add((title.Details.TmdbId, title.Details.Kind, null));
            if (title.Details.Kind != TitleKind.Show) continue;

            foreach (var season in store.CachedSeasonNumbers(CacheScope.Library, title.Details.TmdbId))
            {
                if (store.GetSeason(CacheScope.Library, title.Details.TmdbId, season) is { ImdbFetchedAt: null })
                    missing.Add((title.Details.TmdbId, TitleKind.Show, season));
            }
        }

        return missing;
    }

    /// <summary>
    /// Looks up the IMDb rating of one stored library title, or of one of its seasons (see <see cref="MissingImdb"/>),
    /// without asking TMDB.
    /// </summary>
    /// <returns>Null when it is done, or there was nothing to do. Otherwise why its rating is still missing.</returns>
    public async Task<MetadataProblem?> CompleteImdbAsync(int tmdbId, TitleKind kind, int? season, CancellationToken ct)
    {
        if (store.GetTitle(CacheScope.Library, tmdbId, kind) is not { } title || title.Details.ImdbId is null) return null;

        DateTimeOffset? done;
        MetadataProblem? problem;
        if (season is not { } number)
        {
            (title, problem) = await CompleteImdbAsync(CacheScope.Library, title, ct).ConfigureAwait(false);
            done = title.ImdbFetchedAt;
        }
        else
        {
            if (store.GetSeason(CacheScope.Library, tmdbId, number) is not { } entry) return null;

            (entry, problem) = await CompleteImdbAsync(CacheScope.Library, tmdbId, entry, title, ct).ConfigureAwait(false);
            done = entry.ImdbFetchedAt;
        }

        if (done is not null) return null;

        // Without a request there is no problem to pass on: ratings are off, or this entry is one OMDb is not asked about.
        return problem ?? new MetadataProblem(ImdbOn ? UnavailableReason.NotFound : UnavailableReason.NoKey, ApiService.Omdb);
    }

    // ---- scope and freshness --------------------------------------------------------------------

    // The scope a title is read from and written to. A title that joined the library brings its search entry along.
    private CacheScope ScopeOf(int tmdbId, TitleKind kind)
    {
        if (!inLibrary(tmdbId, kind)) return CacheScope.Search;

        if (store.GetTitle(CacheScope.Library, tmdbId, kind) is null && store.GetTitle(CacheScope.Search, tmdbId, kind) is not null)
            store.Promote(tmdbId, kind);

        return CacheScope.Library;
    }

    private bool IsFresh(CacheScope scope, CachedTitle entry) =>
        (scope == CacheScope.Library && !entry.Details.Ongoing) || _clock.GetUtcNow() - entry.FetchedAt < Daily;

    // In the library only the newest season of an ongoing show goes stale. The others change only when refreshed by hand.
    private bool SeasonIsFresh(CacheScope scope, CachedSeason entry, CachedTitle? title)
    {
        if (_clock.GetUtcNow() - entry.FetchedAt < Daily) return true;
        if (scope == CacheScope.Search) return false;

        return title is null
               || !title.Details.Ongoing
               || title.Details.SeasonNumbers.Count == 0
               || entry.Details.Season != title.Details.SeasonNumbers.Max();
    }

    // ---- fetching -------------------------------------------------------------------------------

    private bool ImdbOn => (imdbWanted?.Invoke() ?? source() == RatingSource.Imdb) && ratings is not null;

    // One line per title however many of its requests fail, gone once one of them is answered.
    private static string StoredKey(int tmdbId, TitleKind kind) => $"metadata-stored:{kind}:{tmdbId}";

    private static string ImdbKey(string imdbId) => $"imdb-ratings:{imdbId}";

    // A title gets a line of its own only when the source answered with an error for it. A used-up allowance, a
    // rejected or missing key and a dead connection hold for every title: the client, or the job that waits, reports
    // each of those once.
    private void LogStored(int tmdbId, TitleKind kind, string? name, MetadataUnavailableException e)
    {
        if (e.IsAboutOneEntry)
            hub?.Log(ActivityLevel.Warning, $"Showing stored details for {name ?? "a title"}.", e.Message, StoredKey(tmdbId, kind));
    }

    private void LogImdb(string imdbId, string? name, MetadataUnavailableException e)
    {
        if (e.IsAboutOneEntry)
            hub?.Log(ActivityLevel.Warning, $"Couldn't load IMDb ratings for {name ?? imdbId}.", e.Message, ImdbKey(imdbId));
    }

    // A lookup that failed is "not looked up" (null), so it is tried again. One IMDb answered, even with nothing, is looked up.
    private async Task<(ImdbRating? Rating, bool Looked, MetadataProblem? Problem)> LookUpAsync(string? imdbId, string? name, CancellationToken ct)
    {
        if (!ImdbOn || imdbId is null) return (null, false, null);

        try
        {
            var rating = await ratings!.GetTitleAsync(imdbId, ct).ConfigureAwait(false);
            hub?.Resolve(ImdbKey(imdbId));
            return (rating, true, null);
        }
        catch (MetadataUnavailableException e)
        {
            LogImdb(imdbId, name, e);
            return (null, false, e.Problem);
        }
    }

    private async Task<(IReadOnlyDictionary<int, ImdbRating>? Ratings, MetadataProblem? Problem)> LookUpSeasonAsync(
        TitleDetails? show, int season, CancellationToken ct)
    {
        if (!ImdbOn || show?.ImdbId is not { } imdbId) return (null, null);

        try
        {
            var found = await ratings!.GetSeasonAsync(imdbId, season, ct).ConfigureAwait(false);
            hub?.Resolve(ImdbKey(imdbId));
            return (found, null);
        }
        catch (MetadataUnavailableException e)
        {
            LogImdb(imdbId, show.Name, e);
            return (null, e.Problem);
        }
    }

    private async Task<(TitleDetails Details, DateTimeOffset? ImdbAt)> PrepareTitleAsync(
        int tmdbId, TitleKind kind, CachedTitle? old, CancellationToken ct, bool keepRating = false)
    {
        var details = await inner.GetTitleAsync(tmdbId, kind, ct).ConfigureAwait(false);
        if (details.Unfilled is { } missing) _fillAfter[(tmdbId, kind)] = missing.RetryAt ?? _clock.GetUtcNow() + RecheckPause;
        else _fillAfter.TryRemove((tmdbId, kind), out _);

        if (details.AnsweredBy(TitleSource.Omdb))
        {
            // OMDb sent the IMDb rating with the title. For a title it only filled, the file's goes first, as for any other.
            var local = ImdbOn && !details.IsOmdbs && details.ImdbId is { } id ? ratings!.LocalTitle(id) : null;
            return (local is null ? details : details with { ImdbRating = local.Value, ImdbVotes = local.Votes }, _clock.GetUtcNow());
        }

        if (!keepRating || old?.ImdbFetchedAt is null)
        {
            var (rating, looked, _) = await LookUpAsync(details.ImdbId, details.Name, ct).ConfigureAwait(false);
            if (looked) return (details with { ImdbRating = rating?.Value, ImdbVotes = rating?.Votes ?? 0 }, _clock.GetUtcNow());
        }

        // Not looked up now: keep what an earlier lookup found, so a refresh made in TMDB mode does not lose it.
        return old is null
            ? (details, null)
            : (details with { ImdbRating = old.Details.ImdbRating, ImdbVotes = old.Details.ImdbVotes }, old.ImdbFetchedAt);
    }

    private async Task<(SeasonDetails Details, DateTimeOffset? ImdbAt, SeasonDetails Observed)> PrepareSeasonAsync(
        int showTmdbId, int season, TitleDetails? show, CachedSeason? old, CancellationToken ct, bool keepRatings = false)
    {
        var details = await inner.GetSeasonAsync(showTmdbId, season, ct).ConfigureAwait(false);
        if (details.AnsweredBy(TitleSource.Omdb, showTmdbId))
            return (WithImdb(details, found: null, old?.Details), _clock.GetUtcNow(), details);

        details = ImdbNumbering.Carry(details, old?.Details);
        var rated = WithPackRatings(details, show?.ImdbId, showTmdbId);
        if (!ReferenceEquals(rated, details)) return (WithImdb(rated, null, old?.Details), _clock.GetUtcNow(), rated);

        var (found, problem) = keepRatings && old?.ImdbFetchedAt is not null
            ? (null, null)
            : await LookUpSeasonAsync(show, season, ct).ConfigureAwait(false);
        if (found is not null) details = await PlaceAsync(details, show!.ImdbId!, found, ct).ConfigureAwait(false);
        var observed = (found is null ? details : WithImdb(details, found)) with { RatingsIssue = IssueOf(problem) };
        var merged = old is null ? observed : WithImdb(observed, found: null, old.Details);
        return (merged, found is not null ? _clock.GetUtcNow() : old?.ImdbFetchedAt, observed);
    }

    // OMDb can omit individual scores from a successful reply. Keep the last score for the same episode. The score
    // OMDb gave stays beside the pack's when the pack's takes its place.
    private static SeasonDetails WithImdb(SeasonDetails season, IReadOnlyDictionary<int, ImdbRating>? found, SeasonDetails? previous = null)
    {
        var before = previous?.Episodes.GroupBy(e => e.Number).ToDictionary(g => g.Key, g => g.First());
        return season with
        {
            Episodes = season.Episodes.Select(e =>
            {
                // An episode IMDb has no place for keeps no score from before.
                var old = e.ImdbEpisode != 0 && before?.GetValueOrDefault(e.Number) is { } earlier && SameEpisode(e, earlier)
                    && earlier.ImdbNumber == e.ImdbNumber && earlier.ImdbSeason == e.ImdbSeason
                    ? earlier
                    : null;
                var rated = e;
                // A season's scores are IMDb's season of the same number, which an episode IMDb files elsewhere is not in.
                if (e.ImdbSeason is null && found?.TryGetValue(e.ImdbNumber, out var rating) == true)
                    rated = WithOmdbBeside(e with { ImdbRating = rating.Value, ImdbVotes = rating.Votes, ImdbFrom = rating.From }, e.OmdbScore);
                else if (e.ImdbRating is null && old is { ImdbRating: not null })
                    rated = e with { ImdbRating = old.ImdbRating, ImdbVotes = old.ImdbVotes, ImdbFrom = old.ImdbFrom };

                return rated.OmdbRating is null ? WithOmdbBeside(rated, old?.OmdbScore) : rated;
            }).ToList(),
        };
    }

    // OMDb's score has a place of its own only beside the pack's. Otherwise the IMDb rating is OMDb's already.
    private static EpisodeDetails WithOmdbBeside(EpisodeDetails episode, ImdbRating? omdb) => episode.ImdbFromFile
        ? episode with { OmdbRating = omdb?.Value, OmdbVotes = omdb?.Votes ?? 0 }
        : episode with { OmdbRating = null, OmdbVotes = 0 };

    // What OMDb answered for a season the pack rates: beside the pack's scores, and as the rating of an episode the pack lacks.
    private static SeasonDetails WithOmdb(SeasonDetails season, IReadOnlyDictionary<int, ImdbRating> found) => season with
    {
        OmdbAsked = true,
        Episodes = season.Episodes.Select(e =>
        {
            if (e.ImdbSeason is not null || !found.TryGetValue(e.ImdbNumber, out var rating)) return e;

            return e.ImdbFromFile
                ? e with { OmdbRating = rating.Value, OmdbVotes = rating.Votes }
                : e with { ImdbRating = rating.Value, ImdbVotes = rating.Votes, ImdbFrom = ImdbOrigin.Omdb };
        }).ToList(),
    };

    private static bool SameEpisode(EpisodeDetails current, EpisodeDetails previous) =>
        current.ImdbId is { } currentId && previous.ImdbId is { } previousId
            ? currentId == previousId
            : current.AirDate is null || previous.AirDate is null || current.AirDate == previous.AirDate;

    // A fresh title cached before the source became IMDb gets its IMDb rating without asking TMDB again.
    private async Task<(CachedTitle Entry, MetadataProblem? Problem)> CompleteImdbAsync(CacheScope scope, CachedTitle entry, CancellationToken ct)
    {
        if (!ImdbOn || entry.ImdbFetchedAt is not null || entry.Details.ImdbId is null || entry.Details.IsOmdbs) return (entry, null);

        var (rating, looked, problem) = await LookUpAsync(entry.Details.ImdbId, entry.Details.Name, ct).ConfigureAwait(false);
        if (!looked) return (entry, problem);

        var now = _clock.GetUtcNow();
        var details = entry.Details with { ImdbRating = rating?.Value, ImdbVotes = rating?.Votes ?? 0 };
        store.PutTitle(scope, details, entry.FetchedAt, now);
        return (entry with { Details = details, ImdbFetchedAt = now }, null);
    }

    // A fresh season gets the IMDb scores it was stored without: all of them when IMDb was never asked, and the
    // ones OMDb left out last time when that look is old enough.
    private async Task<(CachedSeason Entry, MetadataProblem? Problem)> CompleteImdbAsync(CacheScope scope, int showTmdbId, CachedSeason entry,
        CachedTitle? title, CancellationToken ct)
    {
        if (!ImdbOn || entry.Details.AnsweredBy(TitleSource.Omdb, showTmdbId) || title?.Details.ImdbId is not { } imdbId) return (entry, null);

        IReadOnlyDictionary<int, ImdbRating>? found;
        SeasonDetails placed;
        // Repair cached misses immediately, even if the normal retry is days away.
        var rated = WithPackRatings(entry.Details, imdbId, showTmdbId);
        if (!ReferenceEquals(rated, entry.Details))
        {
            if (rated.Episodes.SequenceEqual(entry.Details.Episodes)) return (entry, null);
            var repairedAt = _clock.GetUtcNow();
            store.PutSeason(scope, showTmdbId, rated, entry.FetchedAt, repairedAt);
            return (entry with { Details = rated, ImdbFetchedAt = repairedAt }, null);
        }

        if (entry.ImdbFetchedAt is { } checkedAt)
        {
            if (!RecheckDue(entry.Details, checkedAt)) return (entry, null);

            found = await RecheckSeasonAsync(imdbId, entry.Details.Season, ct).ConfigureAwait(false);
            if (found is null) return (entry, null); // what is stored is still the last answer

            using (ApiBudget.BackgroundScope())
                placed = await PlaceAsync(entry.Details, imdbId, found, ct).ConfigureAwait(false);
        }
        else
        {
            (found, var problem) = await LookUpSeasonAsync(title.Details, entry.Details.Season, ct).ConfigureAwait(false);
            if (found is null) return (entry with { Details = entry.Details with { RatingsIssue = IssueOf(problem) } }, problem);

            placed = await PlaceAsync(entry.Details, imdbId, found, ct).ConfigureAwait(false);
        }

        var now = _clock.GetUtcNow();
        var details = WithImdb(placed, found);
        store.PutSeason(scope, showTmdbId, details, entry.FetchedAt, now);
        return (entry with { Details = details, ImdbFetchedAt = now }, null);
    }

    private static SeasonRatingsIssue? IssueOf(MetadataProblem? problem) => problem is null ? null : SeasonRatingsIssue.ImdbUnavailable;

    // TMDB and IMDb number some seasons differently (see ImdbNumbering). Until OMDb lists such a season, IMDb's numbers
    // are taken as TMDB's, as before. A failed request has been logged by the client and is tried at the next lookup.
    private async Task<SeasonDetails> PlaceAsync(SeasonDetails season, string showImdbId, IReadOnlyDictionary<int, ImdbRating> found,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        if (!ImdbNumbering.Needed(season, found, today)) return season;

        try
        {
            var listed = await ratings!.GetEpisodeListAsync(showImdbId, season.Season, ct).ConfigureAwait(false);
            return listed is { Count: > 0 } ? ImdbNumbering.Number(season, listed, today) : season;
        }
        catch (MetadataUnavailableException)
        {
            return season;
        }
    }

    private bool RecheckDue(SeasonDetails season, DateTimeOffset checkedAt)
    {
        var now = _clock.GetUtcNow();
        if (season.Season <= 0 || now.UtcTicks < Volatile.Read(ref _recheckAfter)) return false;

        var missing = season.Episodes.Where(e => e.ImdbRating is null && e.TmdbValue is > 0).ToList();
        if (missing.Count == 0) return false;

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var isNew = missing.Any(e => e.AirDate is not { } aired || aired.AddDays(NewEpisodeDays) >= today);
        return now - checkedAt >= (isNew ? Daily : Weekly);
    }

    // Nobody asked for this request, so it keeps to the background share of the allowance. When it fails, the client
    // has logged why, the stored scores stay on screen, and the other seasons wait instead of failing one by one.
    private async Task<IReadOnlyDictionary<int, ImdbRating>?> RecheckSeasonAsync(string showImdbId, int season, CancellationToken ct)
    {
        try
        {
            using (ApiBudget.BackgroundScope())
                return await ratings!.GetSeasonAsync(showImdbId, season, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException e)
        {
            var until = e.RetryAt ?? _clock.GetUtcNow() + RecheckPause;
            Volatile.Write(ref _recheckAfter, until.UtcTicks);
            return null;
        }
    }
}
