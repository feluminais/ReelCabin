using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace ReelCabin.Core.Players.Vlc;

/// <summary>
/// Plays one file in VLC and follows it through VLC's HTTP interface: VLC is started with <c>--extraintf http</c> on
/// 127.0.0.1, on a free port and with a random password, and the session polls <c>/requests/status.json</c>.
/// VLC's own configuration is never touched.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is raised on a thread-pool thread, one at a time and in order, with no lock held. Handlers
/// must return quickly, must not block on this session, and must marshal to the UI thread with
/// <c>InvokeAsync</c>/<c>Post</c>, never a synchronous <c>Invoke</c>. <see cref="PlaybackEvent.Closed"/> and
/// <see cref="PlaybackEvent.Failed"/> are final: nothing is raised after them. Disposal stops new events, but one
/// already being delivered may still arrive while, or just after, the session is disposed. A handler that throws is
/// traced and does not stop delivery of the events after it.
/// <para>
/// When VLC moves on to another file (the next in its playlist, or one the viewer opens), the session raises
/// <see cref="PlaybackEvent.FileChanged"/> and what follows belongs to that file.
/// </para>
/// <para>
/// While VLC is still starting its HTTP interface does not answer yet. Failed requests are ignored for as long as
/// the process lives, and asked again quickly until VLC answers the first time.
/// </para>
/// <para>
/// VLC opened paused at a position mostly reports zero until it plays. The session seeks it to that position once,
/// which makes VLC report it.
/// </para>
/// </remarks>
public sealed class VlcSession : IPlayerSession, IAttachableSession, IControllablePlayer
{
    private const string Name = "VLC";
    private const string PasswordAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int PasswordLength = 24;
    private const int MissesBeforeClosed = 2;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly VlcStatusClient SharedClient = new();

    private readonly PlayerInfo _player;
    private readonly VlcStatusFetcher _fetch;
    private readonly VlcPlaylistFetcher? _fetchPlaylist;
    private readonly VlcCommandSender? _sendCommand;
    private readonly Func<ProcessStartInfo, IPlayerProcess> _start;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _startupInterval;
    private readonly TimeSpan _closeTimeout;

    private readonly Lock _gate = new();
    private readonly EventPump _pump;
    private readonly CancellationTokenSource _stop = new();

    private IPlayerProcess? _process;
    private long _startStamp;
    private bool _started;
    private bool _disposed;
    private volatile bool _detached;
    private bool _answered;
    private int _port;
    private string _password = "";

    // Written only by the poll loop, under the lock, and read by SnapshotAsync.
    private bool _loadedRaised;

    // Touched only by the poll loop.
    private bool _sawPlaying;
    private bool _endedRaised;
    private VlcState? _lastState;
    private string? _currentFile;
    private int _lastPlaylistId = -1;
    private TimeSpan? _pausedStartAt;
    private bool _attached;
    private int _misses;

    /// <param name="player">VLC as detected. <see cref="PlayerInfo.ExePath"/> is launched.</param>
    /// <param name="fetch">Asks VLC's HTTP interface for the status.</param>
    /// <param name="fetchPlaylist">Asks VLC's HTTP interface for the playlist, to learn which file it moved to. Null to follow the launched file only.</param>
    /// <param name="sendCommand">Sends VLC's HTTP interface play, pause and seek commands. Null to leave them undone.</param>
    /// <param name="start">Starts the player process.</param>
    /// <param name="time">The clock for judging an early exit.</param>
    /// <param name="pollInterval">How often the status is asked for once VLC answers (default 5 s).</param>
    /// <param name="closeTimeout">How long disposal waits for VLC to close before killing it (default 3 s).</param>
    public VlcSession(
        PlayerInfo player,
        VlcStatusFetcher fetch,
        Func<ProcessStartInfo, IPlayerProcess> start,
        TimeProvider? time = null,
        TimeSpan? pollInterval = null,
        TimeSpan? closeTimeout = null,
        VlcPlaylistFetcher? fetchPlaylist = null,
        VlcCommandSender? sendCommand = null,
        (int Port, string Password)? attachTo = null)
    {
        if (attachTo is { } target)
        {
            (_attached, _port, _password) = (true, target.Port, target.Password);
        }

        _player = player;
        _fetch = fetch;
        _fetchPlaylist = fetchPlaylist;
        _sendCommand = sendCommand;
        _start = start;
        _time = time ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _startupInterval = _pollInterval < StartupPollInterval ? _pollInterval : StartupPollInterval;
        _closeTimeout = closeTimeout ?? PlayerLaunch.DefaultCloseTimeout;
        _pump = new EventPump(Name, () => Event);
    }

    /// <summary>A session wired to a real process and VLC's HTTP interface.</summary>
    public static VlcSession Create(PlayerInfo player, PlaybackTracks? tracks = null) =>
        new(player, SharedClient.FetchAsync, PlayerProcess.Start, fetchPlaylist: SharedClient.FetchPlaylistAsync, sendCommand: SharedClient.CommandAsync)
        { StartTracks = tracks ?? new() };

    internal PlaybackTracks StartTracks { get; set; } = new();

    private void AddTrackArguments(ICollection<string> arguments)
    {
        if (StartTracks.AudioCode is { } audio)
        {
            arguments.Add("--audio-track=-1");
            arguments.Add("--audio-track-id=-1");
            arguments.Add("--audio-language=" + audio);
        }

        var subtitles = StartTracks.Subtitles switch
        {
            PlaybackTracks.Off => "none",
            PlaybackTracks.On => "any",
            _ => StartTracks.SubtitleCode is { } code ? code + ",any" : null,
        };
        if (subtitles is not null)
        {
            arguments.Add("--sub-track=-1");
            arguments.Add("--sub-track-id=-1");
            arguments.Add("--sub-language=" + subtitles);
            if (StartTracks.Subtitles != PlaybackTracks.Off) arguments.Add("--spu");
        }

        if (StartTracks.AudioCode is not null || subtitles is not null) arguments.Add("--no-one-instance");
    }

    /// <summary>
    /// A session for a VLC the viewer started, with its web interface switched on at <paramref name="port"/> and
    /// <paramref name="password"/>. Use <see cref="AttachAsync"/>, not <see cref="StartAsync"/>.
    /// </summary>
    public static VlcSession CreateAttached(int port, string password) =>
        new(new PlayerInfo("vlc", Name, "", TracksProgress: true), SharedClient.FetchAsync, PlayerProcess.Start,
            fetchPlaylist: SharedClient.FetchPlaylistAsync, attachTo: (port, password));

    /// <summary>
    /// One request to the web interface at <paramref name="port"/>, to tell a VLC that answers from a wrong password,
    /// from another program on the port and from no answer. <see cref="AttachAsync"/> counts all but the first as no VLC.
    /// </summary>
    public static Task<WebProbe> ProbeAsync(int port, string password, CancellationToken ct) =>
        ProbeAsync(SharedClient.FetchAsync, port, password, ct);

    /// <param name="fetch">Asks VLC's HTTP interface for the status.</param>
    public static async Task<WebProbe> ProbeAsync(VlcStatusFetcher fetch, int port, string password, CancellationToken ct)
    {
        try
        {
            var json = await fetch(port, password, ct).ConfigureAwait(false);
            return VlcStatus.IsStatus(json) ? WebProbe.Answered : WebProbe.OtherProgram;
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // 403 is VLC with no password set, which no password typed here can match.
            return WebProbe.WrongPassword;
        }
        catch (HttpRequestException e) when (e.StatusCode is not null)
        {
            return WebProbe.OtherProgram;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException
                                      || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return WebProbe.NoAnswer;
        }
    }

    public string PlayerName => Name;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public async Task<bool> AttachAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int port;
        string password;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || !_attached) throw new InvalidOperationException("A session attaches or starts once; create a new session.");
            _started = true;
            (port, password) = (_port, _password);
        }

        // Anything else answering on the port (or a wrong password) is no VLC of the viewer's.
        if (await TryFetchAsync(port, password, ct).ConfigureAwait(false) is null) return false;

        lock (_gate) _answered = true;
        _ = PollAsync(port, password, _stop.Token);
        return true;
    }

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) =>
        StartAsync(filePath, startAt, paused: false, ct);

    /// <summary>Launches VLC. With <paramref name="paused"/> it opens the file without playing (<c>--start-paused</c>).</summary>
    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stop = _stop.Token;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException("A session plays one file; create a new session.");
            _started = true;
        }

        int port;
        try
        {
            port = FreePort();
        }
        catch (SocketException e)
        {
            _pump.Raise(new PlaybackEvent.Failed($"{Name} couldn't start: {e.Message}"));
            return Task.CompletedTask;
        }

        var password = RandomNumberGenerator.GetString(PasswordAlphabet, PasswordLength);

        var startInfo = new ProcessStartInfo(_player.ExePath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("--extraintf");
        startInfo.ArgumentList.Add("http");
        startInfo.ArgumentList.Add("--http-host");
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("--http-port");
        startInfo.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--http-password");
        startInfo.ArgumentList.Add(password);
        if (paused) startInfo.ArgumentList.Add("--start-paused");
        AddTrackArguments(startInfo.ArgumentList);
        if (startAt > TimeSpan.Zero)
        {
            startInfo.ArgumentList.Add("--start-time=" + startAt.Value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }

        startInfo.ArgumentList.Add(filePath);

        _startStamp = _time.GetTimestamp();
        var process = PlayerLaunch.TryStart(_start, startInfo, Name, _player.ExePath, out var failure);
        if (process is null)
        {
            _pump.Raise(new PlaybackEvent.Failed(failure));
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            _process = process;
            (_port, _password) = (port, password);
        }

        _currentFile = filePath;
        if (paused && startAt > TimeSpan.Zero) _pausedStartAt = startAt;
        _ = PollAsync(port, password, stop);
        _ = ObserveExitAsync(process);
        return Task.CompletedTask;
    }

    /// <summary>Asks VLC for its position right now. Null when it does not answer or is not playing.</summary>
    public async Task<TimeSpan?> GetPositionAsync(CancellationToken ct)
    {
        int port;
        string password;
        lock (_gate)
        {
            if (_pump.IsFinished || _port == 0) return null;
            (port, password) = (_port, _password);
        }

        var status = await TryFetchAsync(port, password, ct).ConfigureAwait(false);
        return status is { State: not VlcState.Stopped } playing ? playing.Time : null;
    }

    /// <summary>
    /// What VLC says right now, from one status request. Null until Loaded, once VLC has gone, and when it does not
    /// answer or has stopped.
    /// </summary>
    public async Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct)
    {
        int port;
        string password;
        lock (_gate)
        {
            if (!_loadedRaised || _pump.IsFinished) return null;
            (port, password) = (_port, _password);
        }

        var status = await TryFetchAsync(port, password, ct).ConfigureAwait(false);
        return status is { State: not VlcState.Stopped } open ? new PlayerSnapshot(open.State == VlcState.Playing, open.Time) : null;
    }

    /// <summary>Starts playback. Does nothing until VLC has answered.</summary>
    public Task PlayAsync(CancellationToken ct) => CommandAsync("command=pl_forceresume", ct);

    /// <summary>Pauses playback. Does nothing until VLC has answered.</summary>
    public Task PauseAsync(CancellationToken ct) => CommandAsync("command=pl_forcepause", ct);

    /// <summary>Jumps to a position, to the nearest whole second (all VLC takes). Does nothing until VLC has answered.</summary>
    public Task SeekAsync(TimeSpan at, CancellationToken ct)
    {
        var seconds = Math.Round(at.TotalSeconds, MidpointRounding.AwayFromZero);
        return CommandAsync("command=seek&val=" + seconds.ToString("0", CultureInfo.InvariantCulture), ct);
    }

    public void Detach() => _detached = true;

    /// <summary>Closes VLC if this session started it and it is still running (asks first, kills after the close timeout). Raises no events.</summary>
    public async ValueTask DisposeAsync()
    {
        IPlayerProcess? process;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            process = _process;
        }

        _pump.Stop();
        await _stop.CancelAsync();
        if (process is not null) await PlayerLaunch.ReleaseAsync(process, _closeTimeout, _detached);
    }

    /// <summary>A port nothing listens on right now. VLC binds it a moment later, so another program could in theory take it first.</summary>
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task PollAsync(int port, string password, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (await TryFetchAsync(port, password, stop).ConfigureAwait(false) is { } status)
                {
                    _misses = 0;
                    lock (_gate) _answered = true;
                    status = await AtPausedStartAsync(port, password, status, stop).ConfigureAwait(false);
                    await FollowFileAsync(port, password, status, stop).ConfigureAwait(false);
                    Apply(status);
                }
                else if (_attached && ++_misses >= MissesBeforeClosed)
                {
                    // Nobody watches a process here, so VLC not answering any more is how its end shows.
                    _pump.Raise(new PlaybackEvent.Closed());
                    return;
                }

                bool answered;
                lock (_gate) answered = _answered;
                await Task.Delay(answered ? _pollInterval : _startupInterval, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception e)
        {
            Trace.TraceError($"{Name} session: polling failed: {e.GetType().Name}: {e.Message}");
            _pump.Raise(new PlaybackEvent.ReportingStopped());

            // A launched VLC still reports its exit. Nothing else would end a session that attached.
            if (_attached) _pump.Raise(new PlaybackEvent.Closed());
        }
    }

    /// <summary>
    /// The first status of a file opened paused at a position: when VLC says zero, the status after a seek to that
    /// position.
    /// </summary>
    private async Task<VlcStatus> AtPausedStartAsync(int port, string password, VlcStatus status, CancellationToken stop)
    {
        if (_pausedStartAt is not { } at || status.State == VlcState.Stopped) return status;

        _pausedStartAt = null;
        if (status.State != VlcState.Paused || status.Time > TimeSpan.Zero) return status;

        await SeekAsync(at, stop).ConfigureAwait(false);
        return await TryFetchAsync(port, password, stop).ConfigureAwait(false) ?? status;
    }

    /// <summary>Sends one command. A VLC that does not take it (gone or going) is traced, not thrown.</summary>
    private async Task CommandAsync(string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int port;
        string password;
        lock (_gate)
        {
            if (_sendCommand is null || !_answered || _pump.IsFinished || _disposed) return;
            (port, password) = (_port, _password);
        }

        try
        {
            await _sendCommand(port, password, query, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Trace.TraceError($"{Name} session: sending a command failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The status, or null when VLC did not answer (it may still be starting) or said something unusable.</summary>
    private async Task<VlcStatus?> TryFetchAsync(int port, string password, CancellationToken ct)
    {
        try
        {
            var json = await _fetch(port, password, ct).ConfigureAwait(false);
            return VlcStatus.TryParse(json, out var status) ? status : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException
                                      || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>
    /// VLC reports the item it plays by id only, so a new id is looked up in the playlist. When that is another file
    /// than before, <see cref="PlaybackEvent.FileChanged"/> goes out ahead of the status, which already belongs to it.
    /// A playlist that does not answer is asked again at the next poll.
    /// </summary>
    private async Task FollowFileAsync(int port, string password, VlcStatus status, CancellationToken ct)
    {
        if (_fetchPlaylist is null || status.State == VlcState.Stopped || status.PlaylistId < 0 || status.PlaylistId == _lastPlaylistId) return;

        string path;
        try
        {
            var json = await _fetchPlaylist(port, password, ct).ConfigureAwait(false);
            if (!VlcPlaylist.TryFindPath(json, status.PlaylistId, out path)) return;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException
                                      || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return;
        }

        _lastPlaylistId = status.PlaylistId;
        if (PlayerPaths.Same(path, _currentFile)) return;

        _currentFile = path;
        (_sawPlaying, _endedRaised, _lastState) = (false, false, null);
        lock (_gate) _loadedRaised = false;
        _pump.Raise(new PlaybackEvent.FileChanged(path));
    }

    private void Apply(VlcStatus status)
    {
        if (!_loadedRaised && status.State != VlcState.Stopped)
        {
            lock (_gate) _loadedRaised = true;
            _pump.Raise(new PlaybackEvent.Loaded(status.Length));
        }

        var changed = _lastState != status.State;
        _lastState = status.State;
        switch (status.State)
        {
            case VlcState.Playing:
                (_sawPlaying, _endedRaised) = (true, false);
                if (changed) _pump.Raise(new PlaybackEvent.Playing());
                _pump.Raise(new PlaybackEvent.Position(status.Time));
                break;
            case VlcState.Paused:
                (_sawPlaying, _endedRaised) = (true, false);
                if (changed)
                {
                    _pump.Raise(new PlaybackEvent.Paused());
                    _pump.Raise(new PlaybackEvent.Position(status.Time));
                }

                break;
            case VlcState.Stopped:
                // Stopped is also what VLC says before it has opened the file. Only a stop after playing is the end.
                if (_sawPlaying && !_endedRaised)
                {
                    _endedRaised = true;
                    _pump.Raise(new PlaybackEvent.Ended());
                }

                break;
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
