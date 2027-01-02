using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>How a refresh ended. Everything but <see cref="Updated"/> leaves the stored data as it was.</summary>
public enum RefreshState
{
    Updated,

    /// <summary>The title did not need a refresh (a finished show, or one checked today), or is not in the library for a confirm.</summary>
    NotDue,

    /// <summary>The title was refreshed less than a minute ago.</summary>
    Cooldown,

    Offline,
    NoKey,
    KeyRejected,

    /// <summary>The request limit is used up. <see cref="RefreshOutcome.RetryAt"/> says when it frees up, if known.</summary>
    Limited,

    /// <summary>The source answered with an error, for instance because it no longer has the title.</summary>
    Failed,

    /// <summary>This person's app does not refresh (a viewer's).</summary>
    NotAllowed,
}

/// <param name="RetryAt">For <see cref="RefreshState.Cooldown"/> and <see cref="RefreshState.Limited"/>: when a refresh would work.</param>
/// <param name="Details">For <see cref="RefreshState.Updated"/>: the title as it is now, for the rating source in use.</param>
/// <param name="Problem">When the source could not answer: why, with the service that said so.</param>
public sealed record RefreshOutcome(
    RefreshState State, DateTimeOffset? RetryAt = null, TitleDetails? Details = null, MetadataProblem? Problem = null);

/// <summary>
/// Brings a title's stored data up to date on request: the Refresh button, the daily check of an ongoing show, and the
/// check made when a library show is opened from search. It asks the <see cref="MetadataCache"/>, which fetches and
/// stores, then copies the result into the library's own rows. A title is refreshed on request at most once a minute.
/// </summary>
public sealed class MetadataRefresher(
    MetadataCache cache,
    TitleStore titles,
    Connectivity connectivity,
    ActivityHub hub,
    TimeProvider time)
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly Dictionary<(int TmdbId, TitleKind Kind), DateTimeOffset> _lastUpdated = [];

    /// <summary>Fetches the title and every season of it the cache holds, whatever the cache says. Subject to the cooldown.</summary>
    public Task<RefreshOutcome> RefreshAsync(int tmdbId, TitleKind kind, CancellationToken ct = default) =>
        RunAsync(tmdbId, kind, useCooldown: true, async (cache, ct2) => await cache.RefreshAsync(tmdbId, kind, full: true, ct2).ConfigureAwait(false), ct,
            asked: true);

    /// <summary>
    /// The refetch made when a library title is opened from search: the title and its newest cached season, so a show that
    /// was renewed is noticed. A title that is not in the library is <see cref="RefreshState.NotDue"/>. Subject to the cooldown.
    /// </summary>
    public Task<RefreshOutcome> ConfirmAsync(int tmdbId, TitleKind kind, CancellationToken ct = default) =>
        titles.ByTmdb(tmdbId, kind) is null
            ? Task.FromResult(new RefreshOutcome(RefreshState.NotDue))
            : RunAsync(tmdbId, kind, useCooldown: true, async (cache, ct2) => await cache.RefreshAsync(tmdbId, kind, full: false, ct2).ConfigureAwait(false), ct);

    /// <summary>The daily check of an ongoing show: <see cref="RefreshState.NotDue"/> unless the cache says it is due.</summary>
    public Task<RefreshOutcome> RefreshIfDueAsync(int tmdbId, TitleKind kind, CancellationToken ct = default) =>
        RunAsync(tmdbId, kind, useCooldown: false, (cache, ct2) => cache.RefreshIfDueAsync(tmdbId, kind, ct2), ct);

    /// <summary>
    /// Copies both ratings of every title from the cache into the library's own rows, and shows <paramref name="source"/>'s
    /// first where it has one, without the network. A title the cache has nothing for keeps its ratings.
    /// </summary>
    public void SyncRatings(RatingSource source) => titles.SetRatings(cache.StoredRatings(), source);

    private async Task<RefreshOutcome> RunAsync(int tmdbId, TitleKind kind, bool useCooldown,
        Func<MetadataCache, CancellationToken, Task<CacheRefresh?>> fetch, CancellationToken ct, bool asked = false)
    {
        var now = time.GetUtcNow();
        if (useCooldown && CooldownEnds(tmdbId, kind, now) is { } ends)
            return new RefreshOutcome(RefreshState.Cooldown, ends);

        if (!connectivity.IsOnline)
        {
            // Only for the Refresh button: a title that is merely opened while offline has nothing to report.
            if (asked) LogFailure(tmdbId, kind, "The app is offline.");
            return new RefreshOutcome(RefreshState.Offline);
        }

        try
        {
            if (await fetch(cache, ct).ConfigureAwait(false) is not { } result) return new RefreshOutcome(RefreshState.NotDue);

            if (titles.ByTmdb(tmdbId, kind) is not null) StoreInLibrary(titles, result);
            lock (_gate) _lastUpdated[(tmdbId, kind)] = now;
            hub.Resolve(FailureKey(tmdbId, kind));
            return new RefreshOutcome(RefreshState.Updated, null, result.Details);
        }
        catch (MetadataUnavailableException e)
        {
            LogFailure(tmdbId, kind, e.Message);
            return OutcomeOf(e);
        }
    }

    private static string FailureKey(int tmdbId, TitleKind kind) => $"refresh:{kind}:{tmdbId}";

    // One line per title, replaced by the next failure and gone after a refresh that worked.
    private void LogFailure(int tmdbId, TitleKind kind, string reason) =>
        hub.Log(ActivityLevel.Warning, $"Couldn't refresh {titles.ByTmdb(tmdbId, kind)?.Name ?? cache.Stored(tmdbId, kind)?.Name ?? "a title"}.", reason, FailureKey(tmdbId, kind));

    private DateTimeOffset? CooldownEnds(int tmdbId, TitleKind kind, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _lastUpdated.TryGetValue((tmdbId, kind), out var last) && now - last < Cooldown ? last + Cooldown : null;
        }
    }

    /// <summary>
    /// Copies what was fetched for a kept title into the library's own rows, as the fetch did into the cache: every regular
    /// season, so the episodes with no file are listed too, and the specials only when the library holds them.
    /// </summary>
    internal static void StoreInLibrary(TitleStore titles, CacheRefresh result)
    {
        var titleId = titles.Upsert(result.Details);
        var held = titles.StoredSeasons(titleId);
        foreach (var season in result.Seasons.Where(s => s.Season > 0 || held.Contains(s.Season))) titles.UpsertEpisodes(titleId, season);
    }

    private RefreshOutcome OutcomeOf(MetadataUnavailableException e)
    {
        if (e.Reason == UnavailableReason.Offline) connectivity.ReportOffline();

        var state = e.Reason switch
        {
            UnavailableReason.Offline => RefreshState.Offline,
            UnavailableReason.NoKey => RefreshState.NoKey,
            UnavailableReason.KeyRejected => RefreshState.KeyRejected,
            UnavailableReason.RateLimited => RefreshState.Limited,
            _ => RefreshState.Failed,
        };
        return new RefreshOutcome(state, e.RetryAt, Problem: e.Problem);
    }
}
