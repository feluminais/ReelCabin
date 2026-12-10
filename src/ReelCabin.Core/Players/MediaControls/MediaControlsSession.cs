using System.Diagnostics;

namespace ReelCabin.Core.Players.MediaControls;

/// <summary>
/// Plays one file in a store app (Media Player, Movies &amp; TV) and follows it through Windows media controls: Windows
/// opens the file in the app, and the session reads twice a second what the app publishes there. The app needs no setup.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is raised on a thread-pool thread, one at a time and in order, with no lock held. Handlers
/// must return quickly, must not block on this session, and must marshal to the UI thread with
/// <c>InvokeAsync</c>/<c>Post</c>, never a synchronous <c>Invoke</c>. <see cref="PlaybackEvent.Closed"/> and
/// <see cref="PlaybackEvent.Failed"/> are final: nothing is raised after them. Disposal stops new events, but one
/// already being delivered may still arrive while, or just after, the session is disposed. A handler that throws is
/// traced and does not stop delivery of the events after it.
/// <para>
/// The app tells Windows its position about every five seconds, so positions in between are that position plus the
/// time played since (<see cref="TimelineClock"/>), right to about half a second.
/// </para>
/// <para>
/// The app names the file by a title, never by a path. The file a session opened is known. Any other title is looked
/// up with <c>findByTitle</c>, and <see cref="PlaybackEvent.FileChanged"/> has no path when that finds nothing. A
/// session that follows an app the viewer opened attaches only when the title is found.
/// </para>
/// <para>
/// The app runs once: an app that is open already takes the file, and the session then pauses it when it is disposed
/// and leaves it open. The app opens a file playing from the start, so a start further in seeks once the file is
/// open, and a paused start pauses it then and moves it back to where it should stand;
/// <see cref="PlaybackEvent.Loaded"/> comes after that.
/// </para>
/// </remarks>
public sealed class MediaControlsSession : IPlayerSession, IAttachableSession, IControllablePlayer
{
    private const int LooksBeforeGone = 3;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);

    // A file that is still opening shows as paused before it plays, and loses a seek. One that stays paused this long
    // opened paused.
    private static readonly TimeSpan OpeningPause = TimeSpan.FromSeconds(1.5);

    // The clock can run a little past what the app would say, so a stop this close to the end is the end.
    private static readonly TimeSpan EndMargin = TimeSpan.FromSeconds(1.5);

    private readonly StoreApp _app;
    private readonly IMediaControls _controls;
    private readonly IStoreAppHost _host;
    private readonly Func<string, string?>? _findByTitle;
    private readonly TimeProvider _time;
    private readonly TimelineClock _clock;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _startupInterval;
    private readonly TimeSpan _closeTimeout;
    private readonly bool _attached;

    private readonly Lock _gate = new();
    private readonly EventPump _pump;
    private readonly CancellationTokenSource _stop = new();

    private IPlayerProcess? _process;
    private bool _appWasOpen;
    private long _startStamp;
    private bool _started;
    private bool _disposed;
    private volatile bool _detached;
    private bool _answered;
    private bool _loadedRaised;

    // Touched only by the poll loop.
    private string? _title;
    private string? _currentFile;
    private bool _ownFile;
    private bool _awaitsOwnFile;
    private string _titleBefore = "";
    private long _openedAt;
    private TimeSpan? _startAt;
    private TimeSpan? _seekAtStart;
    private bool _pauseAtStart;
    private bool _fileRuns;
    private long? _pausedSince;
    private bool _open;
    private bool _sawPlaying;
    private bool _endedRaised;
    private bool? _lastPlaying;
    private TimeSpan _lastAt;
    private TimeSpan _lastLength;
    private long? _lastPositionStamp;
    private int _looksWithNothing;

    /// <param name="app">The app to play in.</param>
    /// <param name="controls">Windows media controls.</param>
    /// <param name="host">Opens files in the app.</param>
    /// <param name="findByTitle">The path of the library file an app's title stands for. Null when there is not exactly one.</param>
    /// <param name="time">The clock for positions and for judging an early exit.</param>
    /// <param name="pollInterval">How often the app's media controls are read once a file is open (default 500 ms).</param>
    /// <param name="closeTimeout">How long disposal waits for the app to close before killing it (default 3 s).</param>
    /// <param name="attached">The session follows an app the viewer started, and never closes it.</param>
    public MediaControlsSession(
        StoreApp app,
        IMediaControls controls,
        IStoreAppHost host,
        Func<string, string?>? findByTitle = null,
        TimeProvider? time = null,
        TimeSpan? pollInterval = null,
        TimeSpan? closeTimeout = null,
        bool attached = false)
    {
        _app = app;
        _controls = controls;
        _host = host;
        _findByTitle = findByTitle;
        _time = time ?? TimeProvider.System;
        _clock = new TimelineClock(_time);
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _startupInterval = _pollInterval < StartupPollInterval ? _pollInterval : StartupPollInterval;
        _closeTimeout = closeTimeout ?? PlayerLaunch.DefaultCloseTimeout;
        _attached = attached;
        _pump = new EventPump(app.Name, () => Event);
    }

    /// <summary>A session wired to Windows for the store app <paramref name="player"/> stands for.</summary>
    /// <exception cref="ArgumentException">The player is no store app.</exception>
    public static MediaControlsSession Create(PlayerInfo player, Func<string, string?>? findByTitle = null) =>
        new(
            StoreApp.ById(player.Id) ?? throw new ArgumentException($"No store app has the id {player.Id}", nameof(player)),
            WindowsMediaControls.Shared,
            StoreAppHost.Instance,
            findByTitle);

    /// <summary>A session for an app the viewer started. Use <see cref="AttachAsync"/>, not <see cref="StartAsync"/>.</summary>
    public static MediaControlsSession CreateAttached(StoreApp app, Func<string, string?> findByTitle) =>
        new(app, WindowsMediaControls.Shared, StoreAppHost.Instance, findByTitle, attached: true);

    public string PlayerName => _app.Name;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    /// <summary>True when the app has a file open whose title is one library file's name.</summary>
    public async Task<bool> AttachAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stop = _stop.Token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || !_attached) throw new InvalidOperationException("A session attaches or starts once; create a new session.");
            _started = true;
        }

        if (await _controls.ReadAsync(_app.AppId, ct).ConfigureAwait(false) is not { Open: true, Title.Length: > 0 } state
            || _findByTitle?.Invoke(state.Title) is null)
        {
            return false;
        }

        lock (_gate)
        {
            if (_disposed) return false;
            _answered = true;
        }

        _ = Task.Run(() => PollAsync(stop), CancellationToken.None);
        return true;
    }

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) =>
        StartAsync(filePath, startAt, paused: false, ct);

    /// <summary>
    /// Opens the file in the app. Once it is open, seeks to <paramref name="startAt"/> and, with
    /// <paramref name="paused"/>, pauses it.
    /// </summary>
    public async Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stop = _stop.Token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || _attached) throw new InvalidOperationException("A session plays one file; create a new session.");
            _started = true;
        }

        // Windows hands a store app files, not addresses: a stream from a shared library has no file here.
        if (!Path.IsPathFullyQualified(filePath))
        {
            _pump.Raise(new PlaybackEvent.Failed($"{_app.Name} can only play files on this PC"));
            return;
        }

        // An app that is open goes on showing what it had until the file is in.
        IPlayerProcess process;
        var wasOpen = _host.IsRunning(_app);
        if (wasOpen) _titleBefore = (await _controls.ReadAsync(_app.AppId, ct).ConfigureAwait(false))?.Title ?? "";
        _startStamp = _time.GetTimestamp();
        _openedAt = _time.GetUtcNow().UtcTicks;
        try
        {
            process = _host.OpenFile(_app, filePath);
        }
        catch (InvalidOperationException e)
        {
            Trace.TraceError($"{_app.Name} session: opening the file failed: {e.Message}");
            _pump.Raise(new PlaybackEvent.Failed($"{_app.Name} couldn't open the file"));
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                process.Dispose();
                return;
            }

            (_process, _appWasOpen) = (process, wasOpen);
        }

        (_currentFile, _ownFile, _awaitsOwnFile) = (filePath, true, wasOpen);
        _startAt = startAt > TimeSpan.Zero ? startAt : null;
        (_seekAtStart, _pauseAtStart) = (_startAt, paused);
        _ = Task.Run(() => PollAsync(stop), CancellationToken.None);
        _ = ObserveExitAsync(process);
    }

    /// <summary>The app's position right now. Null when it has no file open.</summary>
    public async Task<TimeSpan?> GetPositionAsync(CancellationToken ct) =>
        (await ReadAsync(ct).ConfigureAwait(false))?.Position;

    /// <summary>What the app says right now. Null until Loaded, once the app has gone, and when it has no file open.</summary>
    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_loadedRaised) return Task.FromResult<PlayerSnapshot?>(null);
        }

        return ReadAsync(ct);
    }

    public Task PlayAsync(CancellationToken ct) => SendAsync("play", () => _controls.PlayAsync(_app.AppId, ct), ct);

    public Task PauseAsync(CancellationToken ct) => SendAsync("pause", () => _controls.PauseAsync(_app.AppId, ct), ct);

    public Task SeekAsync(TimeSpan at, CancellationToken ct) => SendAsync("seek", () => MoveAsync(at, ct), ct);

    public void Detach() => _detached = true;

    /// <summary>
    /// Closes the app if this session started it and it is still running (asks first, kills after the close timeout).
    /// An app that was open before is paused and left open. Raises no events.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        IPlayerProcess? process;
        bool wasOpen;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            (process, wasOpen) = (_process, _appWasOpen);
        }

        _pump.Stop();
        await _stop.CancelAsync().ConfigureAwait(false);
        if (process is null) return;

        if (wasOpen && !_detached && !process.HasExited)
        {
            await _controls.PauseAsync(_app.AppId, CancellationToken.None).ConfigureAwait(false);
        }

        await PlayerLaunch.ReleaseAsync(process, _closeTimeout, _detached || wasOpen).ConfigureAwait(false);
    }

    private bool Gone()
    {
        lock (_gate) return _pump.IsFinished || _disposed;
    }

    private async Task<PlayerSnapshot?> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Gone()) return null;

        return await _controls.ReadAsync(_app.AppId, ct).ConfigureAwait(false) is { Open: true } state
            ? new PlayerSnapshot(state.Playing, _clock.Observe(state))
            : null;
    }

    private async Task SendAsync(string what, Func<Task<bool>> send, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Gone()) return;

        if (!await send().ConfigureAwait(false)) Trace.TraceError($"{_app.Name} session: the player did not take {what}");
    }

    private async Task<bool> MoveAsync(TimeSpan at, CancellationToken ct)
    {
        var asked = _time.GetUtcNow().UtcTicks;
        if (!await _controls.SeekAsync(_app.AppId, at, ct).ConfigureAwait(false)) return false;

        _clock.Moved(at, asked);
        return true;
    }

    private async Task PollAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var state = await _controls.ReadAsync(_app.AppId, stop).ConfigureAwait(false);
                if (state is { Open: true } open && open.Length > TimeSpan.Zero)
                {
                    lock (_gate) _answered = true;
                    _looksWithNothing = 0;
                    await ApplyAsync(open, stop).ConfigureAwait(false);
                }
                else if (NothingPlays(appGone: state is null))
                {
                    return;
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
            Trace.TraceError($"{_app.Name} session: reading the media controls failed: {e.GetType().Name}: {e.Message}");
            _pump.Raise(new PlaybackEvent.ReportingStopped());

            // An app this session opened a file in still reports its exit. Nothing else would end a session that attached.
            if (_attached) _pump.Raise(new PlaybackEvent.Closed());
        }
    }

    // True when that ends the session.
    private bool NothingPlays(bool appGone)
    {
        if (_open)
        {
            (_open, _lastPlaying) = (false, null);
            if (_sawPlaying && _lastAt >= _lastLength - EndMargin)
            {
                if (!_endedRaised)
                {
                    _endedRaised = true;
                    _pump.Raise(new PlaybackEvent.Ended());
                }
            }
            else
            {
                (_title, _currentFile, _ownFile, _sawPlaying, _lastPositionStamp) = (null, null, false, false, null);
                lock (_gate) _loadedRaised = false;
                _pump.Raise(new PlaybackEvent.FileChanged(null));
            }
        }

        // Nobody watches a process for an app the viewer opened, so its media controls going away is how its end shows.
        if (!_attached || !appGone || ++_looksWithNothing < LooksBeforeGone) return false;

        _pump.Raise(new PlaybackEvent.Closed());
        return true;
    }

    private async Task ApplyAsync(MediaControlsState state, CancellationToken stop)
    {
        if (_awaitsOwnFile)
        {
            // The file is in once the title is another one, or, for a file of the same title, once the app has said
            // where it is since.
            if (state.Title.Length == 0) return;
            if (string.Equals(state.Title, _titleBefore, StringComparison.Ordinal) && state.Update <= _openedAt) return;

            _awaitsOwnFile = false;
        }

        // An app the viewer opened is followed by its title, so there is nothing to tell before it has one.
        if (!_ownFile && state.Title.Length == 0 && _title is null) return;

        if (state.Title.Length > 0 && !string.Equals(state.Title, _title, StringComparison.Ordinal))
        {
            // The first title after this session opened a file is that file's, whatever it reads. Any other is looked up.
            var own = _ownFile && _title is null;
            _title = state.Title;
            if (!own)
            {
                _ownFile = false;
                var path = _findByTitle?.Invoke(state.Title);
                (_startAt, _seekAtStart, _pauseAtStart) = (null, null, false);
                (_sawPlaying, _endedRaised, _lastPlaying, _lastPositionStamp) = (false, false, null, null);
                lock (_gate) _loadedRaised = false;
                if (!PlayerPaths.Same(path, _currentFile) || path is null)
                {
                    _currentFile = path;
                    _pump.Raise(new PlaybackEvent.FileChanged(path));
                }
            }
        }

        if ((_pauseAtStart || _seekAtStart is not null) && !_fileRuns)
        {
            if (!state.Playing)
            {
                _pausedSince ??= _time.GetTimestamp();
                if (_time.GetElapsedTime(_pausedSince.Value) < OpeningPause) return;
            }

            _fileRuns = true;
        }

        if (_pauseAtStart && state.Playing)
        {
            // It plays for a moment before the pause reaches it, so it is moved back afterwards.
            await _controls.PauseAsync(_app.AppId, stop).ConfigureAwait(false);
            _seekAtStart = _startAt ?? TimeSpan.Zero;
            return; // the next look confirms it
        }

        if (_seekAtStart is { } startAt)
        {
            if (await MoveAsync(startAt, stop).ConfigureAwait(false)) _seekAtStart = null;
            return; // the next look goes on from there, and pauses again a player that went on playing
        }

        _pauseAtStart = false;

        var at = _clock.Observe(state);
        (_open, _lastAt, _lastLength) = (true, at, state.Length);
        if (!_loadedRaised)
        {
            lock (_gate) _loadedRaised = true;
            _pump.Raise(new PlaybackEvent.Loaded(state.Length));
        }

        var changed = _lastPlaying != state.Playing;
        _lastPlaying = state.Playing;
        if (state.Playing) (_sawPlaying, _endedRaised) = (true, false);
        if (changed) _pump.Raise(state.Playing ? new PlaybackEvent.Playing() : new PlaybackEvent.Paused());

        var now = _time.GetTimestamp();
        var due = _lastPositionStamp is not { } last || _time.GetElapsedTime(last, now) >= PositionInterval;
        if ((state.Playing && due) || (!state.Playing && changed))
        {
            _lastPositionStamp = now;
            _pump.Raise(new PlaybackEvent.Position(at));
        }

        // An app that stops at the end of the file and keeps it open shows as paused there.
        if (!state.Playing && _sawPlaying && !_endedRaised && at >= state.Length - EndMargin)
        {
            _endedRaised = true;
            _pump.Raise(new PlaybackEvent.Ended());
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

        // A store app that Windows closes has no exit code worth reading.
        _pump.Raise(PlayerLaunch.ExitEvent(_app.Name, exitCode: 0, answered, _time.GetElapsedTime(_startStamp)));
    }
}
