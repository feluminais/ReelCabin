using Avalonia.Threading;

namespace ReelCabin.Desktop.Player;

/// <summary>Does something on the UI thread once, after a wait. Nothing runs while it isn't started.</summary>
internal sealed class UiTimer(TimeProvider time, Action due)
{
    private ITimer? _timer;
    private int _run;

    public bool IsRunning => _timer is not null;

    /// <summary>Starts the wait, again if it already runs.</summary>
    public void Start(TimeSpan after)
    {
        Stop();
        var run = _run;
        _timer = time.CreateTimer(_ => Dispatcher.UIThread.Post(() =>
        {
            if (run != _run) return; // stopped, or started again, while this waited for the thread
            Stop();
            due();
        }), null, after > TimeSpan.Zero ? after : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    public void Stop()
    {
        _run++;
        _timer?.Dispose();
        _timer = null;
    }
}
