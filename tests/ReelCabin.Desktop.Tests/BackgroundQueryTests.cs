using Avalonia.Headless.XUnit;
using ReelCabin.Core.Activity;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>What an awaited <see cref="BackgroundQuery.RunAsync{T}"/> promises when a newer one replaces it.</summary>
public class BackgroundQueryTests
{
    private readonly ActivityHub _hub = new();

    /// <summary>
    /// The UI context, counting what is posted through it. A run awaits its query on the context it was started on, so
    /// for a run started under this one a post means its query's continuation has come back to the UI context.
    /// </summary>
    private sealed class PostCounter(SynchronizationContext ui) : SynchronizationContext
    {
        private int _posts;

        public int Posts => Volatile.Read(ref _posts);

        public override void Post(SendOrPostCallback d, object? state)
        {
            ui.Post(d, state);
            Interlocked.Increment(ref _posts);
        }
    }

    private static T StartCounted<T>(PostCounter counter, Func<T> start)
    {
        var outer = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(counter);
        try
        {
            return start();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(outer);
        }
    }

    // A query that is done before the run awaits it is applied at once, with nothing left to replace.
    private static T After<T>(ManualResetEventSlim gate, T result)
    {
        gate.Wait(TimeSpan.FromSeconds(10));
        return result;
    }

    [AvaloniaFact]
    public async Task SupersededRun_CompletesOnlyAfterTheNewerRunApplied()
    {
        var query = new BackgroundQuery(_hub, "the folders");
        var applied = new List<int>();
        using var release = new ManualResetEventSlim();
        using var replaced = new ManualResetEventSlim();

        var back = new PostCounter(SynchronizationContext.Current!);
        var older = StartCounted(back, () => query.RunAsync(() => After(replaced, 1), applied.Add));
        var newer = query.RunAsync(() => After(release, 2), applied.Add);
        replaced.Set();
        await Ui.WaitUntil(() => back.Posts > 0); // the older query is back, and stale
        Ui.Flush();

        try
        {
            // Awaiting the older run means "the page shows current data", so it can't finish while the newer one runs.
            Assert.False(older.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        await older.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([2], applied);
        Assert.True(newer.IsCompleted);
    }

    [AvaloniaFact]
    public async Task SupersededRun_WhoseQueryFails_StillWaitsForTheNewerRun()
    {
        var query = new BackgroundQuery(_hub, "the folders");
        var applied = new List<int>();
        using var release = new ManualResetEventSlim();
        using var replaced = new ManualResetEventSlim();

        var back = new PostCounter(SynchronizationContext.Current!);
        var older = StartCounted(back, () => query.RunAsync<int>(() => throw After(replaced, new IOException("drive asleep")), applied.Add));
        _ = query.RunAsync(() => After(release, 2), applied.Add);
        replaced.Set();
        await Ui.WaitUntil(() => back.Posts > 0);
        Ui.Flush();

        try
        {
            Assert.False(older.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        await older.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([2], applied);
        Assert.DoesNotContain(_hub.Recent, e => e.Message.Contains("drive asleep")); // a stale failure is not news
    }

    [AvaloniaFact]
    public async Task DiscardedRun_CompletesWithoutApplying()
    {
        var query = new BackgroundQuery(_hub, "search");
        var applied = new List<int>();
        using var replaced = new ManualResetEventSlim();

        var run = query.RunAsync(() => After(replaced, 1), applied.Add);
        query.Discard();
        replaced.Set();

        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(applied);
    }

    [AvaloniaFact]
    public async Task NewerRun_CancelsTheOlderRequest_AndLogsNothing()
    {
        var query = new BackgroundQuery(_hub, "the title");
        var applied = new List<int>();
        var olderToken = new TaskCompletionSource<CancellationToken>();

        var older = query.RunAsync(async ct =>
        {
            olderToken.SetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        }, applied.Add);
        var token = await olderToken.Task.WaitAsync(TimeSpan.FromSeconds(10));
        _ = query.RunAsync(_ => Task.FromResult(2), applied.Add);

        await older.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(token.IsCancellationRequested);
        Assert.Equal([2], applied);
        Assert.Empty(_hub.Recent);
    }

    [AvaloniaFact]
    public async Task Discard_CancelsTheRequestInFlight()
    {
        var query = new BackgroundQuery(_hub, "the title");
        var started = new TaskCompletionSource<CancellationToken>();

        var run = query.RunAsync(async ct =>
        {
            started.SetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        }, _ => { });
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        query.Discard();

        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(token.IsCancellationRequested);
        Assert.Empty(_hub.Recent);
    }
}
