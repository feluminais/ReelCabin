using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Keeps what TMDB answered up to date for titles nobody opens, as background requests, oldest copy first. A run does two
/// things:
/// <list type="bullet">
/// <item>It checks the library shows that still run and were last read <see cref="CheckAfter"/> ago or earlier, each with
/// its newest season and any season it got since. Opening a show's page does the same, so such a show is not due.</item>
/// <item>It reads the kept titles and seasons past <see cref="RenewAfter"/> again, before they are six months old, the
/// longest TMDB's terms let an app keep them. Nothing else reads a finished title or season again by itself.</item>
/// </list>
/// Each has a share of the library a day, so one imported in an evening is spread over many. The IMDb ratings a title has
/// are kept, since each can cost an OMDb request. A title TMDB cannot answer for stays as it is. It is not checked again
/// for a week, and not renewed again while the app runs.
/// </summary>
/// <param name="hasTmdbKey">Without a key nothing is read: another source would answer in TMDB's place, with less.</param>
public sealed class MetadataRenewal(
    MetadataCache cache, MetadataCacheStore store, TitleStore titles, Func<bool> hasTmdbKey, ActivityHub hub, TimeProvider time,
    WorkPause? pause = null)
{
    /// <summary>The age a copy is read again at, a month before the limit.</summary>
    public static readonly TimeSpan RenewAfter = TimeSpan.FromDays(150);

    /// <summary>How many titles and seasons a day may read at least, however small the library is.</summary>
    public const int LeastPerDay = 40;

    // The whole library in this many days, a little less than the month there is.
    private const int DaysForAll = 25;

    /// <summary>The age a show that still runs is checked at.</summary>
    public static readonly TimeSpan CheckAfter = TimeSpan.FromDays(7);

    /// <summary>How many shows a day may check at least, however few still run.</summary>
    public const int LeastChecksPerDay = 10;

    // All of them in this many days, so an app that is open on four days of a week keeps up.
    private const int DaysForAllChecks = 4;

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // Past the moment a limit frees up, so the run that follows does not meet it again.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    // Both are read and written by the one run only.
    private readonly HashSet<(int Key, TitleKind Kind, int? Season)> _failed = [];
    private readonly Dictionary<int, DateTimeOffset> _failedChecks = [];
    private DateTimeOffset? _limitedUntil;

    /// <summary>Raised on a background thread after a run of <see cref="KeepAsync"/> that read something.</summary>
    public event Action? Renewed;

    /// <summary>
    /// Runs now and then once a day, or as soon as a request limit that stopped a run frees up, until
    /// <paramref name="ct"/> ends it. It never throws.
    /// </summary>
    public async Task KeepAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                try
                {
                    if (await RunAsync(ct).ConfigureAwait(false) > 0) Renewed?.Invoke();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    hub.Log(ActivityLevel.Warning, $"Couldn't update stored title details: {e.Message}");
                }

                var wait = _limitedUntil is { } until ? until - time.GetUtcNow() + Margin : Day;
                await Task.Delay(wait > Margin ? wait : Margin, time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
    }

    /// <returns>How many shows were checked, and how many titles and seasons were read again for their age.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        _limitedUntil = null;
        if (!hasTmdbKey()) return 0;

        using var background = ApiBudget.BackgroundScope();
        var streak = new ErrorStreak();
        var running = store.RunningShows();
        var share = Math.Min(running.Count, Math.Max(LeastChecksPerDay, running.Count / DaysForAllChecks));
        var (checkedShows, stopped) = await CheckAsync(running, share, streak, ct).ConfigureAwait(false);
        return stopped ? checkedShows : checkedShows + await RenewOldAsync(share, streak, ct).ConfigureAwait(false);
    }

    // Stopped is set when whatever is read next would meet the same problem.
    private async Task<(int Done, bool Stopped)> CheckAsync(
        IReadOnlyList<(int Key, DateTimeOffset FetchedAt)> running, int share, ErrorStreak streak, CancellationToken ct)
    {
        // A show whose page was opened today has been checked today.
        var now = time.GetUtcNow();
        var left = share - running.Count(s => s.FetchedAt >= now - Day);
        var done = 0;
        foreach (var (key, fetchedAt) in running)
        {
            if (done >= left || fetchedAt > now - CheckAfter) break;

            ct.ThrowIfCancellationRequested();
            if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);
            if (_failedChecks.TryGetValue(key, out var failedAt) && time.GetUtcNow() - failedAt < CheckAfter) continue;

            // The list can be hours old after a film, and the show's page opened since.
            if (cache.Stored(key, TitleKind.Show) is not { } stored || stored.FetchedAt > fetchedAt || !stored.AnsweredBy(TitleSource.Tmdb)) continue;

            MetadataProblem? problem = null;
            try
            {
                MetadataRefresher.StoreInLibrary(titles,
                    await cache.RefreshAsync(key, TitleKind.Show, full: false, ct, keepRatings: true).ConfigureAwait(false));
                _failedChecks.Remove(key);
                done++;
            }
            catch (MetadataUnavailableException e)
            {
                problem = e.Problem;
                if (problem.IsAboutOneEntry) _failedChecks[key] = time.GetUtcNow();
            }

            if (Stops(problem, streak)) return (done, true);
        }

        return (done, false);
    }

    private async Task<int> RenewOldAsync(int checks, ErrorStreak streak, CancellationToken ct)
    {
        var cutoff = time.GetUtcNow() - RenewAfter;
        store.DeleteUnusedBefore(cutoff);
        var old = store.FetchedBefore(cutoff);
        if (old.Count == 0) return 0;

        // What was read today for any other reason counts too: a day of adding titles has done its share. The checks
        // have a share of their own, a title and a season each.
        var (all, today) = store.CountFetchedSince(time.GetUtcNow() - Day);
        var left = Math.Max(LeastPerDay, all / DaysForAll) + 2 * checks - today;
        var done = 0;
        foreach (var item in old)
        {
            if (done >= left) break;

            ct.ThrowIfCancellationRequested();
            if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);
            if (_failed.Contains((item.Key, item.Kind, item.Season))) continue;

            MetadataProblem? problem = null;
            try
            {
                if (!await RenewAsync(item, ct).ConfigureAwait(false)) continue;

                done++;
            }
            catch (MetadataUnavailableException e)
            {
                problem = e.Problem;
                if (problem.IsAboutOneEntry) _failed.Add((item.Key, item.Kind, item.Season));
            }

            if (Stops(problem, streak)) break;
        }

        return done;
    }

    private bool Stops(MetadataProblem? problem, ErrorStreak streak)
    {
        if (!streak.Ends(problem)) return false;

        if (problem?.Reason == UnavailableReason.RateLimited) _limitedUntil = problem.RetryAt;
        return true;
    }

    // False when the copy is another source's, which has no such limit.
    private async Task<bool> RenewAsync(StoredCopy item, CancellationToken ct)
    {
        if (item.Season is not { } number)
        {
            if (cache.Stored(item.Key, item.Kind)?.AnsweredBy(TitleSource.Tmdb) != true) return false;

            titles.Upsert(await cache.RenewTitleAsync(item.Key, item.Kind, ct).ConfigureAwait(false));
            return true;
        }

        if (cache.StoredSeason(item.Key, number)?.AnsweredBy(TitleSource.Tmdb, item.Key) != true) return false;

        var season = await cache.RenewSeasonAsync(item.Key, number, ct).ConfigureAwait(false);
        if (titles.StoredSeasons(item.TitleId).Contains(number)) titles.UpsertEpisodes(item.TitleId, season);
        return true;
    }
}
