using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ReelCabin.Core.Players.MpcHc;

/// <summary>
/// Plays one file in MPC-HC started in slave mode (<c>/slave &lt;hwnd&gt;</c>), resumes at a saved position and
/// reports what happens through <see cref="Event"/>. MPC-HC's own settings are never touched.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is raised on the message-window thread (for messages from MPC-HC) or on a thread-pool
/// thread (when the process exits or start fails), one at a time and in order, with no lock held. Handlers must
/// return quickly, must not block on this session, and must marshal to the UI thread with <c>InvokeAsync</c>/<c>Post</c>,
/// never a synchronous <c>Invoke</c>. <see cref="PlaybackEvent.Closed"/> and <see cref="PlaybackEvent.Failed"/> are
/// final: nothing is raised after them. Disposal stops new events, but one already being delivered may still
/// arrive while, or just after, the session is disposed. A handler that throws is traced and does not stop
/// delivery of the events after it.
/// <para>
/// The session follows the player, not one file. When MPC-HC closes the launched file or moves on to another one
/// (next in folder, a file dropped onto the window), the session raises <see cref="PlaybackEvent.FileChanged"/>,
/// and what is reported after it belongs to the new file (none, when the file was closed). It ends when MPC-HC does.
/// </para>
/// </remarks>
public sealed class MpcHcSession : IControllablePlayer
{
    private const string Name = "MPC-HC";
    private const string OpenFailedMessage = "MPC-HC couldn't open the file";

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PositionReplyTimeout = TimeSpan.FromSeconds(2);

    // MPC-HC seeks to its own remembered position while opening, before it reports Loaded, so the app's seek
    // after Loaded should win. In case it does not, the position is checked once more shortly after: for the resume,
    // and for a seek sent within LoadSeekWindow of Loaded.
    private static readonly TimeSpan ResumeCheckDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ResumeTolerance = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LoadSeekWindow = TimeSpan.FromSeconds(2);

    private readonly PlayerInfo _player;
    private readonly Func<IMpcTransport> _transportFactory;
    private readonly Func<ProcessStartInfo, IPlayerProcess> _start;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _closeTimeout;
    private readonly TimeProvider _time;

    private readonly Lock _gate = new();
    private readonly EventPump _pump;

    private IMpcTransport? _transport;
    private IPlayerProcess? _process;
    private nint _playerWindow;
    private bool _started;
    private long _startStamp;
    private volatile bool _disposed;
    private volatile bool _detached;
    private string _filePath = "";
    private TimeSpan? _startAt;
    private bool _fileLoaded;
    private NowPlaying? _nowPlaying;

    // A file the player named without its folder, as MPC-BE does, while its playlist is asked for the path. Until the
    // answer comes, what the player reports is not passed on: it would be taken for the file before.
    private string? _awaitedName;
    private bool _loadedRaised;
    private TimeSpan _loadedAt;
    private int _seeks;
    private MpcPlayState? _playState;
    private ITimer? _pollTimer;
    private int _polling;
    private TaskCompletionSource<TimeSpan>? _positionReply;
    private bool _startTracksApplied;
    private bool _playAfterSelectingTracks;
    private bool _awaitAudioTracks;
    private bool _awaitSubtitleTracks;

    internal PlaybackTracks StartTracks { get; set; } = new();

    /// <param name="player">MPC-HC as detected. <see cref="PlayerInfo.ExePath"/> is launched.</param>
    /// <param name="transportFactory">Creates the window MPC-HC talks to. Called once by <see cref="StartAsync"/>.</param>
    /// <param name="start">Starts the player process.</param>
    /// <param name="pollInterval">How often the position is asked for while playing (default 5 s).</param>
    /// <param name="closeTimeout">How long disposal waits for MPC-HC to close before killing it (default 3 s).</param>
    /// <param name="time">The clock for the position polls, the check after a seek and judging an early exit.</param>
    public MpcHcSession(
        PlayerInfo player,
        Func<IMpcTransport> transportFactory,
        Func<ProcessStartInfo, IPlayerProcess> start,
        TimeSpan? pollInterval = null,
        TimeSpan? closeTimeout = null,
        TimeProvider? time = null)
    {
        _player = player;
        _transportFactory = transportFactory;
        _start = start;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _closeTimeout = closeTimeout ?? PlayerLaunch.DefaultCloseTimeout;
        _time = time ?? TimeProvider.System;
        _pump = new EventPump(Name, () => Event);
    }

    /// <summary>A session wired to a real message window and process.</summary>
    public static MpcHcSession Create(PlayerInfo player, TimeSpan? pollInterval = null, PlaybackTracks? tracks = null) =>
        new(player, () => new MessageWindow(), PlayerProcess.Start, pollInterval) { StartTracks = tracks ?? new() };

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) =>
        StartAsync(filePath, startAt, paused: false, ct);

    /// <summary>Launches MPC-HC. With <paramref name="paused"/> it opens the file without playing (<c>/open</c>).</summary>
    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException("A session plays one file; create a new session.");
            _started = true;
            _startAt = startAt > TimeSpan.Zero ? startAt : null;
            _filePath = filePath;
            _playAfterSelectingTracks = !paused && (StartTracks.AudioCode is not null ||
                StartTracks.Subtitles is PlaybackTracks.On or PlaybackTracks.Off || StartTracks.SubtitleCode is not null);
        }

        IMpcTransport transport;
        try
        {
            transport = _transportFactory();
        }
        catch (Win32Exception e)
        {
            Raise(new PlaybackEvent.Failed($"MPC-HC couldn't start: {e.Message}"));
            return Task.CompletedTask;
        }

        transport.Received += OnReceived;
        lock (_gate) _transport = transport;

        var startInfo = new ProcessStartInfo(_player.ExePath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("/slave");
        startInfo.ArgumentList.Add(((long)transport.HostHandle).ToString(CultureInfo.InvariantCulture));
        // A new instance even when MPC-HC is set to reuse a running one: a file handed over to another
        // instance would leave this session talking to a process that has already exited.
        startInfo.ArgumentList.Add("/new");
        if (paused || _playAfterSelectingTracks) startInfo.ArgumentList.Add("/open");
        startInfo.ArgumentList.Add(filePath);

        _startStamp = _time.GetTimestamp();
        var process = PlayerLaunch.TryStart(_start, startInfo, Name, _player.ExePath, out var failure);
        if (process is null)
        {
            Raise(new PlaybackEvent.Failed(failure));
            return Task.CompletedTask;
        }

        lock (_gate) _process = process;
        _ = process.Exited.ContinueWith(_ => OnProcessExited(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return Task.CompletedTask;
    }

    public async Task<TimeSpan?> GetPositionAsync(CancellationToken ct)
    {
        TaskCompletionSource<TimeSpan> reply;
        lock (_gate)
        {
            if (_pump.IsFinished || _playerWindow == 0) return null;
            reply = _positionReply ??= new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        if (!SendToPlayer(MpcApi.CMD_GETCURRENTPOSITION, ""))
        {
            ForgetPositionReply(reply);
            return null;
        }

        try
        {
            return await reply.Task.WaitAsync(PositionReplyTimeout, ct);
        }
        catch (TimeoutException)
        {
            ForgetPositionReply(reply);
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // disposed while waiting
        }
    }

    /// <summary>
    /// The play state MPC-HC last reported and its position asked for now. Null until Loaded, until MPC-HC has
    /// reported a play state, and once it has gone.
    /// </summary>
    public async Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_loadedRaised || _playState is null) return null;
        }

        if (await GetPositionAsync(ct) is not { } at) return null;
        lock (_gate)
        {
            return _loadedRaised && !_pump.IsFinished && _playState is { } state
                ? new PlayerSnapshot(state == MpcPlayState.Play, at)
                : null;
        }
    }

    /// <summary>Starts playback. Does nothing until MPC-HC has connected.</summary>
    public Task PlayAsync(CancellationToken ct) => CommandAsync(MpcApi.CMD_PLAY, "", ct);

    /// <summary>Pauses playback. Does nothing until MPC-HC has connected.</summary>
    public Task PauseAsync(CancellationToken ct) => CommandAsync(MpcApi.CMD_PAUSE, "", ct);

    /// <summary>
    /// Jumps to a position. Does nothing until MPC-HC has connected. A seek sent just after Loaded is checked shortly
    /// after and sent once more if MPC-HC's own resume overrode it.
    /// </summary>
    public Task SeekAsync(TimeSpan at, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int seeks;
        bool justLoaded;
        lock (_gate)
        {
            seeks = ++_seeks;
            justLoaded = _loadedRaised && _time.GetElapsedTime(_startStamp) - _loadedAt <= LoadSeekWindow;
        }

        if (SendToPlayer(MpcApi.CMD_SETPOSITION, MpcApi.FormatSeconds(at)) && justLoaded) _ = CheckSeekAsync(at, seeks);
        return Task.CompletedTask;
    }

    /// <summary>Asks MPC-HC to close. <see cref="PlaybackEvent.Closed"/> follows. Does nothing until it has connected.</summary>
    public void Close() => SendToPlayer(MpcApi.CMD_CLOSEAPP, "");

    public void Detach() => _detached = true;

    /// <summary>
    /// Closes MPC-HC if this session started it and it is still running (asks first, kills after the close
    /// timeout), then destroys the message window. Raises no events. A detached session leaves MPC-HC running.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        IPlayerProcess? process;
        IMpcTransport? transport;
        ITimer? timer;
        TaskCompletionSource<TimeSpan>? reply;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            (process, transport, timer, reply) = (_process, _transport, _pollTimer, _positionReply);
            _pollTimer = null;
            _positionReply = null;
        }

        _pump.Stop();
        reply?.TrySetCanceled();
        if (timer is not null) await timer.DisposeAsync();

        if (process is not null) await PlayerLaunch.ReleaseAsync(process, _closeTimeout, _detached);

        if (transport is not null)
        {
            transport.Received -= OnReceived;
            transport.Dispose();
        }
    }

    private void OnReceived(uint cmd, string payload)
    {
        if (_pump.IsFinished) return;

        switch (cmd)
        {
            case MpcApi.CMD_CONNECT:
                if (long.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hwnd))
                {
                    lock (_gate) _playerWindow = (nint)hwnd;
                }

                break;
            case MpcApi.CMD_STATE:
                if (int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var loadState))
                {
                    OnLoadState((MpcLoadState)loadState);
                }

                break;
            case MpcApi.CMD_PLAYMODE:
                if (int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var playState))
                {
                    OnPlayState((MpcPlayState)playState);
                }

                break;
            case MpcApi.CMD_NOWPLAYING:
                OnNowPlaying(payload);
                break;
            case MpcApi.CMD_LISTAUDIOTRACKS:
                OnTracks(payload, subtitles: false);
                break;
            case MpcApi.CMD_LISTSUBTITLETRACKS:
                OnTracks(payload, subtitles: true);
                break;
            case MpcApi.CMD_PLAYLIST:
                OnPlaylist(payload);
                break;
            case MpcApi.CMD_CURRENTPOSITION or MpcApi.CMD_NOTIFYSEEK:
                OnPosition(payload);
                break;
            case MpcApi.CMD_NOTIFYENDOFSTREAM:
                lock (_gate)
                {
                    if (_awaitedName is not null) break;
                }

                Raise(new PlaybackEvent.Ended());
                break;
            case MpcApi.CMD_DISCONNECT:
                StopPolling();
                Raise(new PlaybackEvent.Closed());
                break;
        }
    }

    private void OnLoadState(MpcLoadState state)
    {
        if (state == MpcLoadState.Failing)
        {
            StopPolling();
            Raise(new PlaybackEvent.Failed(OpenFailedMessage));
            return;
        }

        if (state is MpcLoadState.Closing or MpcLoadState.Closed)
        {
            lock (_gate)
            {
                if (!_fileLoaded) return; // The state before the launched file loaded is not a file closing.
                (_fileLoaded, _loadedRaised, _nowPlaying, _filePath, _awaitedName) = (false, false, null, "", null);
                (_awaitAudioTracks, _awaitSubtitleTracks) = (false, false);
            }

            // The player stays open: it may be about to open the next file, which has its own FileChanged.
            StopPolling();
            Raise(new PlaybackEvent.FileChanged(null));
            return;
        }

        if (state != MpcLoadState.Loaded) return;

        TimeSpan? startAt;
        lock (_gate)
        {
            if (_fileLoaded) return;
            _fileLoaded = true;
            startAt = _startAt;
        }

        if (startAt is { } at) SendToPlayer(MpcApi.CMD_SETPOSITION, MpcApi.FormatSeconds(at));
        RaiseLoadedOnce();
    }

    private void OnNowPlaying(string payload)
    {
        NowPlaying nowPlaying;
        try
        {
            nowPlaying = MpcApi.ParseNowPlaying(payload);
        }
        catch (FormatException)
        {
            return; // A DVD or malformed payload carries no usable duration.
        }

        bool otherFile;
        var askPlaylist = false;
        lock (_gate)
        {
            _nowPlaying = nowPlaying;
            if (IsNameOnly(nowPlaying.FileName))
            {
                // MPC-BE: the name says whether the file is still the same one, and only the playlist says where another is.
                otherFile = false;
                var sameFile = _filePath.Length > 0 && SameName(nowPlaying.FileName, _filePath);
                askPlaylist = !sameFile && !string.Equals(_awaitedName, nowPlaying.FileName, StringComparison.OrdinalIgnoreCase);
                _awaitedName = sameFile ? null : nowPlaying.FileName;
            }
            else
            {
                _awaitedName = null;
                otherFile = !PlayerPaths.Same(nowPlaying.FileName, _filePath);
                if (otherFile)
                {
                    _filePath = nowPlaying.FileName;
                    _loadedRaised = false;
                }
            }
        }

        if (askPlaylist) SendToPlayer(MpcApi.CMD_GETPLAYLIST, "");
        if (otherFile) Raise(new PlaybackEvent.FileChanged(nowPlaying.FileName));
        RaiseLoadedOnce();
    }

    /// <summary>The answer to the question <see cref="OnNowPlaying"/> asked: where the file it named is.</summary>
    private void OnPlaylist(string payload)
    {
        var path = MpcApi.PlaylistCurrent(payload);

        bool otherFile;
        lock (_gate)
        {
            if (_awaitedName is null || path is null || !SameName(_awaitedName, path)) return;

            _awaitedName = null;
            otherFile = !PlayerPaths.Same(path, _filePath);
            if (otherFile)
            {
                _filePath = path;
                _loadedRaised = false;
            }
        }

        if (otherFile) Raise(new PlaybackEvent.FileChanged(path));
        RaiseLoadedOnce();
    }

    private static bool IsNameOnly(string file) => file.Length > 0 && file.AsSpan().IndexOfAny('\\', '/') < 0;

    private static bool SameName(string name, string path) =>
        string.Equals(name, path[(path.AsSpan().LastIndexOfAny('\\', '/') + 1)..], StringComparison.OrdinalIgnoreCase);

    /// <summary>Loaded needs both the Loaded state and the now-playing duration. MPC-HC sends the state first.</summary>
    private void RaiseLoadedOnce()
    {
        TimeSpan duration;
        TimeSpan? startAt;
        int seeks;
        bool selectTracks;
        lock (_gate)
        {
            if (_loadedRaised || !_fileLoaded || _nowPlaying is null || _awaitedName is not null) return;
            _loadedRaised = true;
            _loadedAt = _time.GetElapsedTime(_startStamp);
            duration = _nowPlaying.Duration;
            (startAt, _startAt) = (_startAt, null); // only the launched file is resumed
            seeks = _seeks;
            selectTracks = !_startTracksApplied;
            _startTracksApplied = true;
        }

        if (selectTracks) SelectStartTracks();
        Raise(new PlaybackEvent.Loaded(duration));
        if (startAt is { } at) _ = CheckSeekAsync(at, seeks);
    }

    private void SelectStartTracks()
    {
        var askAudio = StartTracks.AudioCode is not null;
        var askSubtitles = StartTracks.Subtitles == PlaybackTracks.On || StartTracks.SubtitleCode is not null;
        lock (_gate)
        {
            _awaitAudioTracks = askAudio;
            _awaitSubtitleTracks = askSubtitles;
        }

        if (askAudio) SendToPlayer(MpcApi.CMD_GETAUDIOTRACKS, "");
        if (askSubtitles) SendToPlayer(MpcApi.CMD_GETSUBTITLETRACKS, "");
        if (StartTracks.Subtitles == PlaybackTracks.Off) SendToPlayer(MpcApi.CMD_SETSUBTITLETRACK, "-1");
        if (_playAfterSelectingTracks) SendToPlayer(MpcApi.CMD_PLAY, "");
    }

    private void OnTracks(string payload, bool subtitles)
    {
        lock (_gate)
        {
            ref var pending = ref (subtitles ? ref _awaitSubtitleTracks : ref _awaitAudioTracks);
            if (!pending) return;
            pending = false;
        }

        var language = subtitles ? StartTracks.SubtitleCode : StartTracks.AudioCode;
        if (MpcTrackNames.Choose(payload, language, subtitles) is { } track)
            SendToPlayer(subtitles ? MpcApi.CMD_SETSUBTITLETRACK : MpcApi.CMD_SETAUDIOTRACK,
                track.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Sends the seek to <paramref name="target"/> once more if MPC-HC is not there shortly after, unless a newer seek
    /// went out meanwhile (<paramref name="seeks"/> is the count of seeks this one followed).
    /// </summary>
    private async Task CheckSeekAsync(TimeSpan target, int seeks)
    {
        await Task.Delay(ResumeCheckDelay, _time).ConfigureAwait(false);
        var at = await GetPositionAsync(CancellationToken.None).ConfigureAwait(false);
        lock (_gate)
        {
            if (_seeks != seeks) return;
        }

        if (at is not null && (at.Value - target).Duration() > ResumeTolerance)
        {
            SendToPlayer(MpcApi.CMD_SETPOSITION, MpcApi.FormatSeconds(target));
        }
    }

    private void OnPlayState(MpcPlayState state)
    {
        lock (_gate)
        {
            if (_disposed || _playState == state) return;
            _playState = state;
            if (state == MpcPlayState.Play)
            {
                _pollTimer ??= _time.CreateTimer(_ => Poll(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _pollTimer.Change(_pollInterval, _pollInterval);
            }
            else
            {
                _pollTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        switch (state)
        {
            case MpcPlayState.Play:
                Raise(new PlaybackEvent.Playing());
                break;
            case MpcPlayState.Pause:
                Raise(new PlaybackEvent.Paused());
                break;
        }
    }

    private void Poll()
    {
        // A slow reply must not pile up timer callbacks.
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            lock (_gate)
            {
                if (_playState != MpcPlayState.Play) return;
            }

            SendToPlayer(MpcApi.CMD_GETCURRENTPOSITION, "");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private void OnPosition(string payload)
    {
        if (!MpcApi.TryParseSeconds(payload, out var at)) return;

        TaskCompletionSource<TimeSpan>? reply;
        bool fileKnown;
        lock (_gate)
        {
            reply = _positionReply;
            _positionReply = null;
            fileKnown = _awaitedName is null;
        }

        reply?.TrySetResult(at);
        if (fileKnown) Raise(new PlaybackEvent.Position(at));
    }

    private void OnProcessExited()
    {
        bool answered;
        IPlayerProcess? process;
        lock (_gate)
        {
            if (_disposed) return;
            (answered, process) = (_playerWindow != 0, _process);
        }

        // A CMD_DISCONNECT before the exit has already raised the final Closed, so a crash code after it is moot.
        var exit = PlayerLaunch.ExitEvent(Name, PlayerLaunch.ExitCodeOrZero(process), answered, _time.GetElapsedTime(_startStamp));
        StopPolling();
        Raise(exit);
    }

    private void StopPolling()
    {
        lock (_gate) _pollTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private Task CommandAsync(uint cmd, string payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        SendToPlayer(cmd, payload);
        return Task.CompletedTask;
    }

    private void ForgetPositionReply(TaskCompletionSource<TimeSpan> reply)
    {
        lock (_gate)
        {
            if (_positionReply == reply) _positionReply = null;
        }
    }

    /// <summary>
    /// Sends outside the lock: MPC-HC may answer with a message of its own before Send returns. False when there was
    /// no one to send to or the send failed, which is traced.
    /// </summary>
    private bool SendToPlayer(uint cmd, string payload)
    {
        IMpcTransport? transport;
        nint target;
        lock (_gate)
        {
            if (_pump.IsFinished || _disposed) return false;
            (transport, target) = (_transport, _playerWindow);
        }

        if (transport is null || target == 0) return false;
        try
        {
            transport.Send(target, cmd, payload);
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceError($"{Name} session: sending a command failed: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    private void Raise(PlaybackEvent e) => _pump.Raise(e);
}
