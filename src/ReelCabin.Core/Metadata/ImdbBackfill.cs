using System.Globalization;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Fetches the IMDb ratings library titles were stored without: the ones from before an OMDb key was set, and the ones
/// an identification run skipped because OMDb's allowance was used up. Each title and each stored season is one OMDb
/// request, made as background work, so it keeps to the request limits and leaves room for what the owner does
/// meanwhile. Over a limit it waits until the allowance frees up and goes on. When OMDb cannot be reached or keeps
/// failing it goes on after <see cref="RetryAfter"/>. A title OMDb fails on is tried once while the app runs. It ends when
/// nothing else is missing, or OMDb takes no key it has.
/// </summary>
public sealed class ImdbBackfill(
    MetadataCache cache,
    MetadataRefresher refresher,
    SettingsStore settings,
    ActivityHub hub,
    TimeProvider time,
    WorkPause? pause = null) : IDisposable
{
    /// <summary>How long a stalled job waits before it tries again, when the request limits do not say.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    // How many answers go by between copies of the ratings into the library's own rows.
    private const int SyncEvery = 25;

    // One entry for the job, which follows it from the first count to the wait or the end.
    private const string LogKey = "imdb-backfill";

    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<(int TmdbId, TitleKind Kind, int? Season)> _failed = []; // read and written by the job only
    private Task? _running;
    private bool _disposed;

    /// <summary>Raised on a background thread when ratings were copied into the library rows.</summary>
    public event Action? RatingsChanged;

    /// <summary>
    /// Starts the job unless it runs already. It does nothing without an OMDb key or with no rating missing, so it is
    /// called whenever either may have changed: after an identification run, and when a key is saved.
    /// </summary>
    public void FillMissing()
    {
        lock (_gate)
        {
            if (_disposed || _running is { IsCompleted: false }) return;

            var ct = _lifetime.Token;
            _running = Task.Run(() => RunAsync(ct));
        }
    }

    /// <summary>Ends when the job does. Done at once when it is not running. For tests.</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate) return _running ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var fetched = false;
            while (!ct.IsCancellationRequested)
            {
                if (!settings.Load().HasImdbRatings) break; // the key and the file are gone. The next call finds what is missing then

                var missing = Missing();
                if (missing.Count == 0)
                {
                    if (fetched && _failed.Count == 0) hub.Log(ActivityLevel.Info, "IMDb ratings are up to date.", key: LogKey);
                    else hub.Resolve(LogKey); // each title that failed has a line of its own
                    return;
                }

                Say("Fetching IMDb ratings.", missing.Count);
                fetched = true;

                if (await WorkThroughAsync(missing, ct).ConfigureAwait(false) is not { } stopped) continue;
                if (stopped.Reason is UnavailableReason.NoKey or UnavailableReason.KeyRejected) break; // a saved key starts the job again

                if (Missing().Count is var left and > 0) await WaitAsync(stopped, left, ct).ConfigureAwait(false);
            }

            hub.Resolve(LogKey);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing. What is still missing is found again on the next start.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, "IMDb ratings stopped on an error.", e.Message, LogKey);
        }
    }

    private List<(int TmdbId, TitleKind Kind, int? Season)> Missing() => cache.MissingImdb().Where(m => !_failed.Contains(m)).ToList();

    // OMDb stopped answering. When a limit is why, the wait ends as it frees up and the log says when. Otherwise the
    // client has logged what is wrong and the job looks again later.
    private async Task WaitAsync(MetadataProblem stopped, int left, CancellationToken ct)
    {
        var wait = RetryAfter;
        if (stopped is { Reason: UnavailableReason.RateLimited, RetryAt: { } at })
        {
            Say($"IMDb ratings paused until {ProblemText.Clock(at, time)}.", left, "OMDb request limit reached. ");
            wait = at + Margin - time.GetUtcNow();
        }

        if (wait > TimeSpan.Zero) await Task.Delay(wait, time, ct).ConfigureAwait(false);
    }

    private void Say(string message, int left, string reason = "") => hub.Log(
        ActivityLevel.Info, message, string.Create(CultureInfo.InvariantCulture, $"{reason}{left} left to fetch."), LogKey);

    // Null when every item was tried. Otherwise what the items after it would meet too.
    private async Task<MetadataProblem?> WorkThroughAsync(IReadOnlyList<(int TmdbId, TitleKind Kind, int? Season)> missing, CancellationToken ct)
    {
        var answered = 0;
        var streak = new ErrorStreak();
        try
        {
            using (ApiBudget.BackgroundScope())
            {
                foreach (var item in missing)
                {
                    ct.ThrowIfCancellationRequested();
                    if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);
                    var problem = await cache.CompleteImdbAsync(item.TmdbId, item.Kind, item.Season, ct).ConfigureAwait(false);
                    if (problem is null && ++answered % SyncEvery == 0) Sync();
                    if (problem?.IsAboutOneEntry == true) _failed.Add(item);
                    if (streak.Ends(problem)) return problem;
                }
            }

            return null;
        }
        finally
        {
            if (answered % SyncEvery != 0) Sync();
        }
    }

    private void Sync()
    {
        refresher.SyncRatings(settings.Load().LeadRating);
        RatingsChanged?.Invoke();
    }
}
