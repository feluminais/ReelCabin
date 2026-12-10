namespace ReelCabin.Tests;

/// <summary>
/// A <see cref="TimeProvider"/> that moves only when a test moves it. <see cref="Advance"/> fires every timer that comes
/// due on the way, in order, on the test's thread. The wall clock can also be set apart from the timestamps, as when a
/// PC's clock is changed by hand. <see cref="Armed"/> shows what is waiting on it, so a test can wait until the code
/// under test waits, then move it by exactly that wait.
/// </summary>
internal sealed class SteppedClock : TimeProvider
{
    private readonly List<SteppedTimer> _timers = [];
    private DateTimeOffset _wall = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>The time left on each armed timer, soonest first.</summary>
    public IReadOnlyList<TimeSpan> Armed
    {
        get
        {
            lock (_timers)
            {
                var now = GetTimestamp();
                return [.. _timers.Select(timer => TimeSpan.FromTicks(timer.DueTicks - now)).Order()];
            }
        }
    }

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_timers) return _wall;
    }

    /// <summary>Moves the wall clock only. Timestamps and timers stay where they are.</summary>
    public void SetWallClock(DateTimeOffset to)
    {
        lock (_timers) _wall = to;
    }

    public void Advance(TimeSpan by)
    {
        var end = GetTimestamp() + by.Ticks;
        while (true)
        {
            SteppedTimer? next;
            lock (_timers)
                next = _timers.Where(t => t.DueTicks <= end).MinBy(t => t.DueTicks);
            if (next is null) break;

            MoveTo(next.DueTicks);
            next.Fire();
        }

        MoveTo(end);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new SteppedTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    private void MoveTo(long ticks)
    {
        var by = ticks - GetTimestamp();
        if (by <= 0) return;

        Interlocked.Add(ref _ticks, by);
        lock (_timers) _wall += TimeSpan.FromTicks(by);
    }

    private sealed class SteppedTimer(SteppedClock clock, TimerCallback callback, object? state) : ITimer
    {
        private long _periodTicks;

        public long DueTicks { get; private set; } = long.MaxValue;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._timers)
            {
                clock._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;

                DueTicks = clock.GetTimestamp() + dueTime.Ticks;
                _periodTicks = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                clock._timers.Add(this);
            }

            return true;
        }

        public void Fire()
        {
            lock (clock._timers)
            {
                if (_periodTicks > 0)
                    DueTicks += _periodTicks;
                else
                    clock._timers.Remove(this);
            }

            callback(state);
        }

        public void Dispose()
        {
            lock (clock._timers) clock._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
