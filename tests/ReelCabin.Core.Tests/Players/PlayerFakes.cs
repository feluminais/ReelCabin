using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MpcHc;

namespace ReelCabin.Core.Tests.Players;

/// <summary>An <see cref="IPlayerProcess"/> that exits when a test says so.</summary>
internal sealed class FakePlayerProcess : IPlayerProcess
{
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Id => 4242;
    public bool ExitOnClose { get; set; } = true;
    public bool CloseRequested { get; private set; }
    public bool Killed { get; private set; }
    public bool Disposed { get; private set; }
    public Task Exited => _exited.Task;
    public bool HasExited => _exited.Task.IsCompleted;
    public int ExitCode { get; private set; }

    public void Exit(int exitCode = 0)
    {
        if (HasExited) return;
        ExitCode = exitCode;
        _exited.TrySetResult();
    }

    public void CloseMainWindow()
    {
        CloseRequested = true;
        if (ExitOnClose) Exit();
    }

    public void Kill()
    {
        Killed = true;
        Exit();
    }

    public void Dispose() => Disposed = true;
}

/// <summary>Collects what a session raises.</summary>
internal sealed class PlaybackLog
{
    private readonly List<PlaybackEvent> _events = [];

    public List<PlaybackEvent> All
    {
        get { lock (_events) return [.. _events]; }
    }

    public void Add(PlaybackEvent e)
    {
        lock (_events) _events.Add(e);
    }

    public List<T> OfType<T>() => All.OfType<T>().ToList();

    public Task<T> WaitFor<T>() where T : PlaybackEvent => WaitForAsync<T>(Waiting.Timeout);

    private async Task<T> WaitForAsync<T>(TimeSpan timeout) where T : PlaybackEvent
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var found = OfType<T>().FirstOrDefault();
            if (found is not null) return found;
            if (DateTime.UtcNow > deadline) Assert.Fail($"No {typeof(T).Name} event in time; got: {string.Join(", ", All)}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}

internal static class Waiting
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
}

/// <summary>
/// A clock that moves only when a test moves it. Its timers fire on the thread that calls <see cref="Advance"/> once
/// the clock reaches their due time, so a bound measured on it never runs out because the machine is slow.
/// </summary>
internal sealed class ManualClock : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    /// <summary>Timers that are armed and not yet due.</summary>
    public int PendingTimers
    {
        get
        {
            lock (_timers) return _timers.Count(t => t.Due is not null);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        RejectPeriod(period);
        var timer = new ManualTimer(this, callback, state);
        lock (_timers)
        {
            timer.Change(dueTime, period);
            _timers.Add(timer);
        }

        return timer;
    }

    public void Advance(TimeSpan by)
    {
        List<ManualTimer> due;
        lock (_timers)
        {
            var now = Interlocked.Add(ref _ticks, by.Ticks);
            due = _timers.Where(t => t.Due <= now).ToList();
            foreach (var timer in due) timer.Due = null;
        }

        foreach (var timer in due) timer.Fire();
    }

    // Timers here fire once. A periodic one would go quiet after its first tick with nothing to say why.
    private static void RejectPeriod(TimeSpan period)
    {
        if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("ManualClock has no periodic timers.");
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        public long? Due { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            RejectPeriod(period);
            lock (clock._timers) Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.GetTimestamp() + dueTime.Ticks;
            return true;
        }

        public void Fire() => callback(state);

        // A disposed system timer is let go, and so is what its callback holds.
        public void Dispose()
        {
            lock (clock._timers)
            {
                Due = null;
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>An <see cref="IMpcTransport"/> that records what is sent. A test plays MPC-HC by calling <see cref="Receive"/> or setting <see cref="Reply"/>.</summary>
internal sealed class FakeTransport : IMpcTransport
{
    private readonly List<(nint Target, uint Cmd, string Payload)> _sent = [];

    public nint HostHandle => 4096;
    public event Action<uint, string>? Received;
    public Func<uint, string, (uint Cmd, string Payload)?>? Reply { get; set; }
    public bool Disposed { get; private set; }

    public List<(nint Target, uint Cmd, string Payload)> Sent
    {
        get { lock (_sent) return [.. _sent]; }
    }

    public List<string> SentTo(nint target, uint cmd) =>
        Sent.Where(s => s.Target == target && s.Cmd == cmd).Select(s => s.Payload).ToList();

    public void Receive(uint cmd, string payload) => Received?.Invoke(cmd, payload);

    public void Send(nint target, uint cmd, string payload)
    {
        lock (_sent) _sent.Add((target, cmd, payload));
        if (Reply?.Invoke(cmd, payload) is { } reply) Receive(reply.Cmd, reply.Payload);
    }

    public void Dispose() => Disposed = true;
}
