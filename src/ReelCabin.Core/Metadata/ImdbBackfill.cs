using System.Globalization;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Fetches the IMDb ratings library titles were stored without: the ones from before an OMDb key was set, and the ones
/// an identification run skipped because OMDb's allowance was used up. Each title and each stored season is one OMDb
/// request, made as background work, so it keeps to the request limits and leaves room for what the owner does
/// meanwhile. Over a limit it waits until the allowance frees up and goes on; when OMDb cannot be asked for another
/// reason it tries again after <see cref="RetryAfter"/>. It ends when nothing is missing or the OMDb key is gone.
/// </summary>
public sealed class ImdbBackfill(
    MetadataCache cache,
    MetadataRefresher refresher,
    SettingsStore settings,
    ActivityHub hub,
    TimeProvider time,
    ApiBudget? budget = null) : IDisposable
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

    /// <summary>Ends when the job does; done at once when it is not running. For tests.</summary>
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
                if (!settings.Load().HasImdbRatings) break; // the key and the file are gone; the next call finds what is missing then

                var missing = cache.MissingImdb();
                if (missing.Count == 0)
                {
                    if (fetched) hub.Log(ActivityLevel.Info, "IMDb ratings are up to date.", key: LogKey);
                    return;
                }

                Say("Fetching IMDb ratings.", missing.Count);
                fetched = true;

                if (await WorkThroughAsync(missing, ct).ConfigureAwait(false)) continue;

                await WaitAsync(cache.MissingImdb().Count, ct).ConfigureAwait(false);
            }

            hub.Resolve(LogKey);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing; what is still missing is found again on the next start.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, "IMDb ratings stopped on an error.", e.Message, LogKey);
        }
    }

    // OMDb stopped answering. When the allowance is why, the wait ends as it frees up and the log says when;
    // otherwise the client has logged what is wrong and the job looks again later.
    private async Task WaitAsync(int left, CancellationToken ct)
    {
        DateTimeOffset? free;
        using (ApiBudget.BackgroundScope()) free = budget?.NextAvailable(ApiService.Omdb);

        var wait = RetryAfter;
        if (free is { } at)
        {
            Say($"IMDb ratings paused until {ProblemText.Clock(at, time)}.", left, "OMDb request limit reached. ");
            wait = at + Margin - time.GetUtcNow();
        }

        if (wait > TimeSpan.Zero) await Task.Delay(wait, time, ct).ConfigureAwait(false);
    }

    private void Say(string message, int left, string reason = "") => hub.Log(
        ActivityLevel.Info, message, string.Create(CultureInfo.InvariantCulture, $"{reason}{left} left to fetch."), LogKey);

    // True when every item was answered; false when OMDb stopped answering and the job should wait.
    private async Task<bool> WorkThroughAsync(IReadOnlyList<(int TmdbId, TitleKind Kind, int? Season)> missing, CancellationToken ct)
    {
        var answered = 0;
        try
        {
            using (ApiBudget.BackgroundScope())
            {
                foreach (var (tmdbId, kind, season) in missing)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!await cache.CompleteImdbAsync(tmdbId, kind, season, ct).ConfigureAwait(false)) return false;

                    if (++answered % SyncEvery == 0) Sync();
                }
            }

            return true;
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
