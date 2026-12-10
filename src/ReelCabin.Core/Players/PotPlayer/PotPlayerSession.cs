using System.Diagnostics;

namespace ReelCabin.Core.Players.PotPlayer;

/// <summary>
/// Plays one file in PotPlayer and follows it through the player's remote-control window messages: the session
/// finds the player's main window and asks it for the play status, the position and the length twice a second.
/// PotPlayer needs no setup for this.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is raised on a thread-pool thread, one at a time and in order, with no lock held. Handlers
/// must return quickly, must not block on this session, and must marshal to the UI thread with
/// <c>InvokeAsync</c>/<c>Post</c>, never a synchronous <c>Invoke</c>. <see cref="PlaybackEvent.Closed"/> and
/// <see cref="PlaybackEvent.Failed"/> are final: nothing is raised after them. Disposal stops new events, but one
/// already being delivered may still arrive while, or just after, the session is disposed. A handler that throws is
/// traced and does not stop delivery of the events after it.
/// <para>
/// When PotPlayer opens another file, the session raises <see cref="PlaybackEvent.FileChanged"/> and what follows
/// belongs to that file. <see cref="PlaybackEvent.Position"/> is raised at most once a second.
/// </para>
/// <para>
/// PotPlayer has no switch to open a file paused, so a paused start pauses it the moment it starts playing;
/// <see cref="PlaybackEvent.Loaded"/> comes once it is paused. It seeks to the keyframe before the position asked for.
/// </para>
/// </remarks>
public sealed class PotPlayerSession : IPlayerSession, IAttachableSession, IControllablePlayer
{
    private const string Name = "PotPlayer";
    private const int MissesBeforeClosed = 3;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);

    private readonly PlayerInfo _player;
    private readonly Func<int?, IPotWindow?> _find;
    private readonly Func<ProcessStartInfo, IPlayerProcess> _start;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _startupInterval;
    private readonly TimeSpan _closeTimeout;
    private readonly bool _attached;

    private readonly Lock _gate = new();
    private readonly EventPump _pump;
    private readonly CancellationTokenSource _stop = new();

    private IPlayerProcess? _process;
    private IPotWindow? _window;
    private long _startStamp;
    private bool _started;
    private bool _disposed;
    private volatile bool _detached;
    private bool _answered;

    // Written only by the poll loop, under the lock, and read by SnapshotAsync.
    private bool _loadedRaised;

    // Touched only by the poll loop.
    private bool _open;
    private bool _sawPlaying;
    private bool _endedRaised;
    private bool _pauseAtStart;
    private int? _lastStatus;
    private long _lastTotalMs;
    private long? _lastPositionStamp;
    private string? _currentFile;
    private int _misses;

    /// <param name="player">PotPlayer as detected. <see cref="PlayerInfo.ExePath"/> is launched.</param>
    /// <param name="find">The main window of the PotPlayer with this process id, or of any PotPlayer when it is null.</param>
    /// <param name="start">Starts the player process.</param>
    /// <param name="time">The clock for throttling positions and judging an early exit.</param>
    /// <param name="pollInterval">How often the player is asked once a file is open (default 500 ms).</param>
    /// <param name="closeTimeout">How long disposal waits for PotPlayer to close before killing it (default 3 s).</param>
    /// <param name="attached">The session follows a PotPlayer the viewer started, and never closes it.</param>
    public PotPlayerSession(
        PlayerInfo player,
        Func<int?, IPotWindow?> find,
        Func<ProcessStartInfo, IPlayerProcess> start,
        TimeProvider? time = null,
        TimeSpan? pollInterval = null,
        TimeSpan? closeTimeout = null,
        bool attached = false)
    {
        _player = player;
        _find = find;
        _start = start;
        _time = time ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _startupInterval = _pollInterval < StartupPollInterval ? _pollInterval : StartupPollInterval;
        _closeTimeout = closeTimeout ?? PlayerLaunch.DefaultCloseTimeout;
        _attached = attached;
        _pump = new EventPump(Name, () => Event);
    }

    /// <summary>A session wired to a real process and PotPlayer's window.</summary>
    public static PotPlayerSession Create(PlayerInfo player) => new(player, PotWindow.Find, PlayerProcess.Start);

    /// <summary>A session for a PotPlayer the viewer started. Use <see cref="AttachAsync"/>, not <see cref="StartAsync"/>.</summary>
    public static PotPlayerSession CreateAttached() =>
        new(new PlayerInfo(PlayerDetector.PotPlayerId, Name, "", TracksProgress: true), PotWindow.Find, PlayerProcess.Start, attached: true);

    public string PlayerName => Name;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public Task<bool> AttachAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || !_attached) throw new InvalidOperationException("A session attaches or starts once; create a new session.");
            _started = true;
        }

        var window = _find(null);
        if (window is null) return Task.FromResult(false);

        lock (_gate)
        {
            if (_disposed)
            {
                window.Dispose();
                return Task.FromResult(false);
            }

            (_window, _answered) = (window, true);
        }

        var stop = _stop.Token;
        _ = Task.Run(() => PollAsync(null, stop), CancellationToken.None);
        return Task.FromResult(true);
    }

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) =>
        StartAsync(filePath, startAt, paused: false, ct);

    /// <summary>Launches PotPlayer. With <paramref name="paused"/> it is paused as soon as the file starts playing.</summary>
    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stop = _stop.Token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || _attached) throw new InvalidOperationException("A session plays one file; create a new session.");
            _started = true;
        }

        var startInfo = new ProcessStartInfo(_player.ExePath) { UseShellExecute = false };
        startInfo.ArgumentList.Add(filePath);

        // A PotPlayer that is open already would take the file and this process would exit.
        startInfo.ArgumentList.Add("/new");
        if (startAt > TimeSpan.Zero) startInfo.ArgumentList.Add("/seek=" + PotApi.FormatSeek(startAt.Value));

        _startStamp = _time.GetTimestamp();
        var process = PlayerLaunch.TryStart(_start, startInfo, Name, _player.ExePath, out var failure);
        if (process is null)
        {
            _pump.Raise(new PlaybackEvent.Failed(failure));
            return Task.CompletedTask;
        }

        lock (_gate) _process = process;
        (_currentFile, _pauseAtStart) = (filePath, paused);
        _ = Task.Run(() => PollAsync(process.Id, stop), CancellationToken.None);
        _ = ObserveExitAsync(process);
        return Task.CompletedTask;
    }

    /// <summary>Asks PotPlayer for its position right now. Null when it has no file open or does not answer.</summary>
    public async Task<TimeSpan?> GetPositionAsync(CancellationToken ct) =>
        (await ReadAsync(ct).ConfigureAwait(false))?.Position;

    /// <summary>
    /// What PotPlayer says right now. Null until Loaded, once PotPlayer has gone, and when it has no file open or does
    /// not answer.
    /// </summary>
    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_loadedRaised) return Task.FromResult<PlayerSnapshot?>(null);
        }

        return ReadAsync(ct);
    }

    public Task PlayAsync(CancellationToken ct) => SendAsync(PotApi.SetPlayStatus, PotApi.Playing, ct);

    public Task PauseAsync(CancellationToken ct) => SendAsync(PotApi.SetPlayStatus, PotApi.Paused, ct);

    /// <summary>Jumps to a position. PotPlayer lands on the keyframe before it.</summary>
    public Task SeekAsync(TimeSpan at, CancellationToken ct) => SendAsync(PotApi.SetCurrentTime, (long)at.TotalMilliseconds, ct);

    public void Detach() => _detached = true;

    /// <summary>Closes PotPlayer if this session started it and it is still running (asks first, kills after the close timeout). Raises no events.</summary>
    public async ValueTask DisposeAsync()
    {
        IPlayerProcess? process;
        IPotWindow? window;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            (process, window, _window) = (_process, _window, null);
        }

        _pump.Stop();
        await _stop.CancelAsync().ConfigureAwait(false);
        window?.Dispose();
        if (process is not null) await PlayerLaunch.ReleaseAsync(process, _closeTimeout, _detached).ConfigureAwait(false);
    }

    private IPotWindow? Window()
    {
        lock (_gate) return _pump.IsFinished || _disposed ? null : _window;
    }

    /// <summary>One look at the player, off the caller's thread: a window that hangs is waited for up to a second.</summary>
    private Task<PlayerSnapshot?> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Window() is not { } window) return Task.FromResult<PlayerSnapshot?>(null);

        return Task.Run<PlayerSnapshot?>(
            () =>
            {
                var status = (int?)window.Ask(PotApi.GetPlayStatus);
                if (status is not (PotApi.Playing or PotApi.Paused)) return null;

                return window.Ask(PotApi.GetCurrentTime) is { } ms and >= 0
                    ? new PlayerSnapshot(status == PotApi.Playing, TimeSpan.FromMilliseconds(ms))
                    : null;
            },
            ct);
    }

    private Task SendAsync(int command, long value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Window() is not { } window) return Task.CompletedTask;

        return Task.Run(
            () =>
            {
                if (window.Ask(command, value) is null) Trace.TraceError($"{Name} session: the player did not take a command");
            },
            ct);
    }

    // Runs on the thread pool: a window that hangs holds each question for up to a second.
    private async Task PollAsync(int? processId, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                IPotWindow? window;
                lock (_gate) window = _window;
                if (window is null && _find(processId) is { } found)
                {
                    lock (_gate)
                    {
                        if (_disposed)
                        {
                            found.Dispose();
                            return;
                        }

                        _window = window = found;
                    }
                }

                if (window is not null)
                {
                    if (window.Ask(PotApi.GetPlayStatus) is { } status)
                    {
                        _misses = 0;
                        lock (_gate) _answered = true;
                        await ApplyAsync(window, (int)status, stop).ConfigureAwait(false);
                    }
                    else if (++_misses >= MissesBeforeClosed && _attached)
                    {
                        // Nobody watches a process here, so a window that stopped answering is how PotPlayer's end shows.
                        _pump.Raise(new PlaybackEvent.Closed());
                        return;
                    }
                }

                bool loaded;
                lock (_gate) loaded = _loadedRaised;
                await Task.Delay(loaded ? _pollInterval : _startupInterval, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception e)
        {
            Trace.TraceError($"{Name} session: asking the player failed: {e.GetType().Name}: {e.Message}");
            _pump.Raise(new PlaybackEvent.ReportingStopped());

            // A launched PotPlayer still reports its exit. Nothing else would end a session that attached.
            if (_attached) _pump.Raise(new PlaybackEvent.Closed());
        }
    }

    private async Task ApplyAsync(IPotWindow window, int status, CancellationToken stop)
    {
        if (status is not (PotApi.Playing or PotApi.Paused))
        {
            // No file, a file that is still opening, or one that stopped. Only a stop after playing is the end.
            if (_open && _sawPlaying && !_endedRaised)
            {
                _endedRaised = true;
                _pump.Raise(new PlaybackEvent.Ended());
            }

            (_open, _lastStatus) = (false, null);
            return;
        }

        var totalMs = window.Ask(PotApi.GetTotalTime) ?? 0;
        if (totalMs <= 0) return; // still opening

        if (_pauseAtStart)
        {
            if (status == PotApi.Playing)
            {
                window.Ask(PotApi.SetPlayStatus, PotApi.Paused);
                return; // the next look confirms it
            }

            _pauseAtStart = false;
        }

        if (!_open || totalMs != _lastTotalMs)
        {
            // The status says a file is open and not which one. A file that cannot be named yet is asked for again.
            var path = await window.FileAsync(stop).ConfigureAwait(false);
            if (path is null && _currentFile is null) return;

            (_open, _lastTotalMs) = (true, totalMs);
            if (path is not null && !PlayerPaths.Same(path, _currentFile))
            {
                _currentFile = path;
                (_sawPlaying, _endedRaised, _lastStatus, _lastPositionStamp) = (false, false, null, null);
                lock (_gate) _loadedRaised = false;
                _pump.Raise(new PlaybackEvent.FileChanged(path));
            }
        }

        if (!_loadedRaised)
        {
            lock (_gate) _loadedRaised = true;
            _pump.Raise(new PlaybackEvent.Loaded(TimeSpan.FromMilliseconds(totalMs)));
        }

        (_sawPlaying, _endedRaised) = (true, false);
        var changed = _lastStatus != status;
        _lastStatus = status;
        if (changed) _pump.Raise(status == PotApi.Playing ? new PlaybackEvent.Playing() : new PlaybackEvent.Paused());

        var now = _time.GetTimestamp();
        var due = _lastPositionStamp is not { } last || _time.GetElapsedTime(last, now) >= PositionInterval;
        if ((status == PotApi.Playing && due) || (status == PotApi.Paused && changed))
        {
            if (window.Ask(PotApi.GetCurrentTime) is { } ms and >= 0)
            {
                _lastPositionStamp = now;
                _pump.Raise(new PlaybackEvent.Position(TimeSpan.FromMilliseconds(ms)));
            }
        }
    }

    private async Task ObserveExitAsync(IPlayerProcess process)
    {
        await process.Exited.ConfigureAwait(false);

        bool answered;
        lock (_gate)
        {
            if (_disposed) return;
            answered = _answered;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _pump.Raise(PlayerLaunch.ExitEvent(Name, PlayerLaunch.ExitCodeOrZero(process), answered, _time.GetElapsedTime(_startStamp)));
    }
}
