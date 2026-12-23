using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// The runs of a background job that spends requests: one at a time, and when a request limit stops one, another starts
/// by itself once the limit frees up. A run stopped for any other reason waits for whoever starts the next.
/// </summary>
/// <param name="work">Does what is left to do. Says how many entries it changed, and what stopped it, if anything did.</param>
/// <param name="failure">What the activity log says when a run that started by itself fails.</param>
internal sealed class LimitedRun(
    Func<CancellationToken, Task<(int Done, MetadataProblem? Stopped)>> work, string failure, ActivityHub hub, TimeProvider time) : IDisposable
{
    /// <summary>How long a run stopped by the request limit waits when the limit does not say when it frees up.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    // Past the moment the limit frees up, so the run that follows does not meet it again.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private Task<int>? _running;
    private ITimer? _retry;
    private bool _disposed;

    /// <summary>Raised on a background thread when a run that started by itself changed something.</summary>
    public event Action? Changed;

    /// <summary>A call made while a run is going gets that run.</summary>
    /// <returns>How many entries changed.</returns>
    public Task<int> RunAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;

            return _running = Task.Run(() => WorkAsync(ct), ct);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _retry?.Dispose();
            _retry = null;
        }
    }

    private async Task<int> WorkAsync(CancellationToken ct)
    {
        using var background = ApiBudget.BackgroundScope();
        var (done, stopped) = await work(ct).ConfigureAwait(false);
        if (stopped?.Reason == UnavailableReason.RateLimited) RetryLater(stopped.RetryAt, ct);
        return done;
    }

    // One retry is armed at a time: a later stop moves it. The run it starts may stop and arm the next.
    private void RetryLater(DateTimeOffset? frees, CancellationToken ct)
    {
        var wait = (frees ?? time.GetUtcNow() + RetryAfter) - time.GetUtcNow() + Margin;
        lock (_gate)
        {
            if (_disposed) return;

            _retry?.Dispose();
            _retry = time.CreateTimer(_ => _ = RetryAsync(ct), null, wait < Margin ? Margin : wait, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task RetryAsync(CancellationToken ct)
    {
        try
        {
            if (await RunAsync(ct).ConfigureAwait(false) > 0) Changed?.Invoke();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Warning, $"{failure}: {e.Message}");
        }
    }
}
