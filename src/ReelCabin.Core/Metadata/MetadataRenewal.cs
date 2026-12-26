using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Reads what TMDB answered for the kept titles again before it is six months old, the longest TMDB's terms let an app
/// keep it. Nothing else reads a finished title or season again by itself. A run goes through the titles and seasons past
/// <see cref="RenewAfter"/>, oldest first and as background requests, one each. A day has a share of the library, so
/// one imported in an evening is spread over the month that is left. The IMDb ratings a title has are kept, since each can
/// cost an OMDb request. A title TMDB cannot answer for stays as it is and is tried once while the app runs.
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

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // Past the moment a limit frees up, so the run that follows does not meet it again.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    private readonly HashSet<(int Key, TitleKind Kind, int? Season)> _failed = []; // read and written by the one run only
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

    /// <returns>How many titles and seasons were read again.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        _limitedUntil = null;
        if (!hasTmdbKey()) return 0;

        using var background = ApiBudget.BackgroundScope();
        var cutoff = time.GetUtcNow() - RenewAfter;
        store.DeleteUnusedBefore(cutoff);
        var old = store.FetchedBefore(cutoff);
        if (old.Count == 0) return 0;

        // What was read today for any other reason counts too: a day of adding titles has done its share.
        var (all, today) = store.CountFetchedSince(time.GetUtcNow() - Day);
        var left = Math.Max(LeastPerDay, all / DaysForAll) - today;
        var done = 0;
        var streak = new ErrorStreak();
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

            if (!streak.Ends(problem)) continue;

            if (problem?.Reason == UnavailableReason.RateLimited) _limitedUntil = problem.RetryAt;
            break;
        }

        return done;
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
