using System.Diagnostics;
using System.Globalization;

namespace ReelCabin.Core.Players.Mpv;

/// <summary>
/// Plays one file in mpv, or in mpv.net, which takes the same switches and speaks the same IPC, and follows it over
/// mpv's JSON IPC: mpv is started with <c>--input-ipc-server</c> on a named pipe of its own, and the session observes <c>path</c>, <c>time-pos</c>, <c>duration</c>, <c>pause</c> and
/// <c>eof-reached</c>. mpv's own configuration is never touched. When mpv moves to another file, the session raises
/// <see cref="PlaybackEvent.FileChanged"/> and what follows belongs to that file.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is raised on a thread-pool thread, one at a time and in order, with no lock held. Handlers
/// must return quickly, must not block on this session, and must marshal to the UI thread with
/// <c>InvokeAsync</c>/<c>Post</c>, never a synchronous <c>Invoke</c>. <see cref="PlaybackEvent.Closed"/> and
/// <see cref="PlaybackEvent.Failed"/> are final: nothing is raised after them. Disposal stops new events, but one
/// already being delivered may still arrive while, or just after, the session is disposed. A handler that throws is
/// traced and does not stop delivery of the events after it.
/// <para>
/// <see cref="PlaybackEvent.Position"/> is raised at most once a second. <see cref="GetPositionAsync"/> returns the
/// latest position mpv reported, unthrottled.
/// </para>
/// </remarks>
public sealed class MpvSession : IPlayerSession, IAttachableSession, IControllablePlayer
{
    private const string Name = "mpv";
    private const string PipeDirectory = @"\\.\pipe\";

    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DefaultExitDrain = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);

    private readonly PlayerInfo _player;
    private readonly Func<string, CancellationToken, Task<IMpvPipe?>> _connect;
    private readonly Func<ProcessStartInfo, IPlayerProcess> _start;
    private readonly TimeProvider _time;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _closeTimeout;
    private readonly TimeSpan _exitDrain;

    private readonly Lock _gate = new();
    private readonly EventPump _pump;
    private readonly CancellationTokenSource _stop = new();

    // One line at a time on the pipe: the read loop's observe commands and the app's commands share it.
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private IPlayerProcess? _process;
    private IMpvPipe? _pipe;
    private Task _run = Task.CompletedTask;
    private long _startStamp;
    private bool _started;
    private bool _disposed;
    private volatile bool _detached;
    private bool _answered;
    private TimeSpan? _lastTimePos;

    // Written only by the read loop, under the lock, and read by SnapshotAsync.
    private bool _loadedRaised;
    private bool? _paused;

    // Touched only by the read loop.
    private bool _endedRaised;
    private long? _lastPositionStamp;
    private string? _currentFile;
    private bool _pathSeen;
    private bool _redirected;
    private readonly string? _attachPipeName;

    /// <param name="player">mpv as detected. <see cref="PlayerInfo.ExePath"/> is launched.</param>
    /// <param name="connect">One attempt to connect to the named pipe (name without <c>\\.\pipe\</c>). Null when it does not exist yet.</param>
    /// <param name="start">Starts the player process.</param>
    /// <param name="time">The clock for throttling positions, judging an early exit and timing the drain after exit.</param>
    /// <param name="connectTimeout">How long to keep trying to connect after launch (default 5 s).</param>
    /// <param name="retryDelay">The pause between connection attempts (default 100 ms).</param>
    /// <param name="closeTimeout">How long disposal waits for mpv to close before killing it (default 3 s).</param>
    /// <param name="exitDrain">After mpv exits, how long to let the pipe deliver what it still holds (default 1 s).</param>
    public MpvSession(
        PlayerInfo player,
        Func<string, CancellationToken, Task<IMpvPipe?>> connect,
        Func<ProcessStartInfo, IPlayerProcess> start,
        TimeProvider? time = null,
        TimeSpan? connectTimeout = null,
        TimeSpan? retryDelay = null,
        TimeSpan? closeTimeout = null,
        TimeSpan? exitDrain = null,
        string? attachPipeName = null)
    {
        _attachPipeName = attachPipeName;
        _player = player;
        _connect = connect;
        _start = start;
        _time = time ?? TimeProvider.System;
        _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _closeTimeout = closeTimeout ?? PlayerLaunch.DefaultCloseTimeout;
        _exitDrain = exitDrain ?? DefaultExitDrain;
        _pump = new EventPump(player.Name, () => Event);
    }

    /// <summary>A session wired to a real named pipe and process.</summary>
    public static MpvSession Create(PlayerInfo player, PlaybackTracks? tracks = null) =>
        new(player, NamedPipeMpvPipe.TryConnectAsync, PlayerProcess.Start) { StartTracks = tracks ?? new() };

    internal PlaybackTracks StartTracks { get; set; } = new();

    private void AddTrackArguments(ICollection<string> arguments)
    {
        if (StartTracks.AudioCode is { } audio)
        {
            arguments.Add("--aid=auto");
            arguments.Add("--alang=" + audio);
            arguments.Add("--watch-later-options-remove=aid");
        }

        var subtitles = StartTracks.SubtitleCode;
        if (StartTracks.Subtitles == PlaybackTracks.Off)
        {
            arguments.Add("--sid=no");
            arguments.Add("--secondary-sid=no");
        }
        else if (StartTracks.Subtitles == PlaybackTracks.On || subtitles is not null)
        {
            arguments.Add("--sid=auto");
            arguments.Add("--sub-visibility=yes");
            arguments.Add("--subs-with-matching-audio=yes");
            arguments.Add("--subs-fallback=yes");
            if (subtitles is not null) arguments.Add("--slang=" + subtitles);
        }
        else
        {
            return;
        }

        arguments.Add("--watch-later-options-remove=sid");
        arguments.Add("--watch-later-options-remove=secondary-sid");
        arguments.Add("--watch-later-options-remove=sub-visibility");
    }

    /// <summary>
    /// A session for an mpv the viewer started, which listens on <c>\\.\pipe\&lt;pipeName&gt;</c> because their
    /// <c>mpv.conf</c> says <c>input-ipc-server</c>. Use <see cref="AttachAsync"/>, not <see cref="StartAsync"/>.
    /// </summary>
    /// <param name="mpvNet">The player on the pipe is mpv.net, which reads the same <c>mpv.conf</c> line. It is named so.</param>
    public static MpvSession CreateAttached(string pipeName, bool mpvNet = false) =>
        new(
            mpvNet ? new PlayerInfo(PlayerDetector.MpvNetId, "mpv.net", "", TracksProgress: true) : new PlayerInfo("mpv", Name, "", TracksProgress: true),
            NamedPipeMpvPipe.TryConnectAsync,
            PlayerProcess.Start,
            attachPipeName: pipeName);

    public string PlayerName => _player.Name;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public async Task<bool> AttachAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stop = _stop.Token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || _attachPipeName is null) throw new InvalidOperationException("A session attaches or starts once; create a new session.");
            _started = true;
        }

        var pipe = await _connect(_attachPipeName, ct).ConfigureAwait(false);
        if (pipe is null) return false;

        lock (_gate)
        {
            if (_disposed)
            {
                pipe.Dispose();
                return false;
            }

            _pipe = pipe;
            _answered = true;
        }

        var run = AttachedRunAsync(pipe, stop);
        lock (_gate) _run = run;
        return true;
    }

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) =>
        Start(filePath, startAt, controlled: false, paused: false, ct);

    /// <summary>
    /// Launches mpv to be driven. It stays on the last frame, paused, at the end of the file (<c>--keep-open=always</c>,
    /// which also holds when a playlist has a next file, as mpv.net's always has),
    /// where a <see cref="StartAsync(string, TimeSpan?, CancellationToken)"/> closes. <c>eof-reached</c> raises
    /// <see cref="PlaybackEvent.Ended"/> as before. With <paramref name="paused"/> it opens the file without playing
    /// (<c>--pause</c>).
    /// </summary>
    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct) =>
        Start(filePath, startAt, controlled: true, paused, ct);

    private Task Start(string filePath, TimeSpan? startAt, bool controlled, bool paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stop = _stop.Token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException("A session plays one file; create a new session.");
            _started = true;
        }

        var pipeName = "reelcabin-" + Guid.NewGuid().ToString("N");
        var startInfo = new ProcessStartInfo(_player.ExePath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("--input-ipc-server=" + PipeDirectory + pipeName);
        startInfo.ArgumentList.Add("--force-window=yes");

        // mpv.net hands the file to a copy of itself that is already open and exits, which would look like the player closing.
        if (_player.Id == PlayerDetector.MpvNetId) startInfo.ArgumentList.Add("--process-instance=multi");
        if (controlled) startInfo.ArgumentList.Add("--keep-open=always");
        if (paused) startInfo.ArgumentList.Add("--pause");
        AddTrackArguments(startInfo.ArgumentList);
        if (startAt > TimeSpan.Zero)
        {
            startInfo.ArgumentList.Add("--start=" + startAt.Value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }

        startInfo.ArgumentList.Add(filePath);

        _startStamp = _time.GetTimestamp();
        var process = PlayerLaunch.TryStart(_start, startInfo, _player.Name, _player.ExePath, out var failure);
        if (process is null)
        {
            _pump.Raise(new PlaybackEvent.Failed(failure));
            return Task.CompletedTask;
        }

        _currentFile = filePath;
        var run = RunAsync(pipeName, stop);
        lock (_gate)
        {
            _process = process;
            _run = run;
        }

        _ = ObserveExitAsync(process);
        return Task.CompletedTask;
    }

    public Task<TimeSpan?> GetPositionAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_pump.IsFinished ? null : _lastTimePos);
    }

    /// <summary>
    /// The <c>pause</c> and <c>time-pos</c> mpv last reported. Null until Loaded, until mpv has reported both (each
    /// is its own property change, and <c>time-pos</c> can come after <c>duration</c>), and once mpv has gone.
    /// </summary>
    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<PlayerSnapshot?>(_loadedRaised && !_pump.IsFinished && _paused is { } paused && _lastTimePos is { } at
                ? new PlayerSnapshot(!paused, at)
                : null);
        }
    }

    /// <summary>Starts playback. Does nothing until mpv has connected.</summary>
    public Task PlayAsync(CancellationToken ct) => SendAsync(MpvProtocol.SetPause(false), ct);

    /// <summary>Pauses playback. Does nothing until mpv has connected.</summary>
    public Task PauseAsync(CancellationToken ct) => SendAsync(MpvProtocol.SetPause(true), ct);

    /// <summary>Jumps to a position. Does nothing until mpv has connected.</summary>
    public Task SeekAsync(TimeSpan at, CancellationToken ct) => SendAsync(MpvProtocol.SeekTo(at), ct);

    public void Detach() => _detached = true;

    /// <summary>
    /// Closes mpv if this session started it and it is still running (asks first, kills after the close timeout),
    /// then closes the pipe. Raises no events.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        IPlayerProcess? process;
        IMpvPipe? pipe;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            (process, pipe) = (_process, _pipe);
        }

        _pump.Stop();
        await _stop.CancelAsync();
        pipe?.Dispose();
        if (process is not null) await PlayerLaunch.ReleaseAsync(process, _closeTimeout, _detached);
    }

    /// <summary>Connects (mpv creates the pipe a moment after it starts), asks for the properties, then reads until mpv closes the pipe.</summary>
    private async Task RunAsync(string pipeName, CancellationToken stop)
    {
        try
        {
            var pipe = await ConnectAsync(pipeName, stop).ConfigureAwait(false);
            if (pipe is null)
            {
                _pump.Raise(new PlaybackEvent.Failed("Couldn't connect to mpv"));
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    pipe.Dispose();
                    return;
                }

                _pipe = pipe;
                _answered = true;
            }

            await ReadAsync(pipe, stop).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Stopped, or mpv went away. The process exit reports what happened.
        }
        catch (Exception e)
        {
            Trace.TraceError($"mpv session: reading from mpv failed: {e}");
            _pump.Raise(new PlaybackEvent.ReportingStopped()); // mpv's exit still ends the session
        }
    }

    /// <summary>Asks for the properties, then reads until mpv closes the pipe.</summary>
    private async Task ReadAsync(IMpvPipe pipe, CancellationToken stop)
    {
        var id = 1;
        foreach (var property in new[] { MpvProtocol.PathProperty, MpvProtocol.TimePosProperty, MpvProtocol.DurationProperty, MpvProtocol.PauseProperty, MpvProtocol.EofReachedProperty })
        {
            await WriteAsync(pipe, MpvProtocol.Observe(id++, property), stop).ConfigureAwait(false);
        }

        while (await pipe.ReadLineAsync(stop).ConfigureAwait(false) is { } line)
        {
            OnLine(line);
        }
    }

    /// <summary>Sends one command line. A pipe that fails (mpv gone or going) is traced, not thrown.</summary>
    private async Task SendAsync(string line, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IMpvPipe? pipe;
        lock (_gate)
        {
            if (_pump.IsFinished || _disposed) return;
            pipe = _pipe;
        }

        if (pipe is null) return;
        try
        {
            await WriteAsync(pipe, line, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Trace.TraceError($"{_player.Name} session: sending a command failed: {e.GetType().Name}: {e.Message}");
        }
    }

    private async Task WriteAsync(IMpvPipe pipe, string line, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await pipe.WriteLineAsync(line, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Reads from a running mpv until it closes the pipe, which is the end: there is no process to watch.</summary>
    private async Task AttachedRunAsync(IMpvPipe pipe, CancellationToken stop)
    {
        try
        {
            await ReadAsync(pipe, stop).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Stopped, or mpv went away.
        }
        catch (Exception e)
        {
            Trace.TraceError($"mpv session: reading from mpv failed: {e}");
            _pump.Raise(new PlaybackEvent.ReportingStopped());
        }

        if (!stop.IsCancellationRequested) _pump.Raise(new PlaybackEvent.Closed());
    }

    private async Task<IMpvPipe?> ConnectAsync(string pipeName, CancellationToken stop)
    {
        using var attempts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        attempts.CancelAfter(_connectTimeout);
        try
        {
            while (true)
            {
                var pipe = await _connect(pipeName, attempts.Token).ConfigureAwait(false);
                if (pipe is not null) return pipe;
                await Task.Delay(_retryDelay, attempts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return null; // out of time
        }
    }

    private void OnLine(string line)
    {
        switch (MpvProtocol.Parse(line))
        {
            case MpvMessage.Path p:
                OnPath(p.File);
                break;
            case MpvMessage.TimePos t:
                OnTimePos(t.At);
                break;
            case MpvMessage.Duration d:
                if (!_loadedRaised)
                {
                    lock (_gate) _loadedRaised = true;
                    _pump.Raise(new PlaybackEvent.Loaded(d.Length));
                }

                break;
            case MpvMessage.Pause p:
                if (_paused != p.Paused)
                {
                    lock (_gate) _paused = p.Paused;
                    _pump.Raise(p.Paused ? new PlaybackEvent.Paused() : new PlaybackEvent.Playing());
                }

                break;
            case MpvMessage.EofReached e:
                if (e.Reached) RaiseEnded();
                else _endedRaised = false;
                break;
            case MpvMessage.EndFile { Reason: "eof" }:
                RaiseEnded();
                break;
            case MpvMessage.EndFile { Reason: "redirect" }:
                _redirected = true;
                break;
            case MpvMessage.EndFile { Reason: "error" }:
                _pump.Raise(new PlaybackEvent.Failed($"{_player.Name} couldn't open the file"));
                break;
        }
    }

    /// <summary>mpv moved to another file (the next in a playlist, or one the viewer opened) or has none: what follows belongs to that.</summary>
    private void OnPath(string? file)
    {
        // Before the first file is open mpv has no path. That is not a file closing.
        if (file is null && !_pathSeen) return;

        // Neither is the gap after a redirect: the file was replaced by a playlist and its first entry opens next.
        // mpv.net does this at every start, since it opens the file's whole folder as a playlist.
        if (file is null && _redirected) return;
        _redirected = false;
        _pathSeen = true;
        if (PlayerPaths.Same(file, _currentFile)) return;

        _currentFile = file;
        _endedRaised = false;
        _lastPositionStamp = null;
        lock (_gate) (_loadedRaised, _lastTimePos) = (false, null);
        _pump.Raise(new PlaybackEvent.FileChanged(file));
    }

    private void OnTimePos(TimeSpan at)
    {
        lock (_gate) _lastTimePos = at;

        var now = _time.GetTimestamp();
        if (_lastPositionStamp is { } last && _time.GetElapsedTime(last, now) < PositionInterval) return;
        _lastPositionStamp = now;
        _pump.Raise(new PlaybackEvent.Position(at));
    }

    /// <summary>mpv says <c>eof-reached</c>, then <c>end-file</c> unless it keeps the file open. The file ended once.</summary>
    private void RaiseEnded()
    {
        if (_endedRaised) return;
        _endedRaised = true;
        _pump.Raise(new PlaybackEvent.Ended());
    }

    private async Task ObserveExitAsync(IPlayerProcess process)
    {
        await process.Exited.ConfigureAwait(false);

        bool answered;
        Task run;
        lock (_gate)
        {
            if (_disposed) return;
            (answered, run) = (_answered, _run);
        }

        // mpv closes its end of the pipe on the way out. Let the read loop deliver what is still in it (the
        // end-file event comes just before the exit) before the final event shuts the session. The bound is only for
        // a pipe that outlives mpv: once it runs out, lines not yet read are lost.
        if (answered) await run.WaitAsync(_exitDrain, _time).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _stop.CancelAsync().ConfigureAwait(false);

        var exit = PlayerLaunch.ExitEvent(_player.Name, PlayerLaunch.ExitCodeOrZero(process), answered, _time.GetElapsedTime(_startStamp));
        _pump.Raise(exit);
    }
}
