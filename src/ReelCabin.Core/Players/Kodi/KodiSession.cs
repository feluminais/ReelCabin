using System.Diagnostics;
using System.Text.Json;
using ReelCabin.Core.Players.MediaControls;

namespace ReelCabin.Core.Players.Kodi;

/// <summary>
/// Plays one file in Kodi and follows it through Kodi's JSON-RPC on the local TCP port: the session asks twice a
/// second which player is active, where it is and how long the file is. Kodi answers there with its default
/// settings, so it needs no setup.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is raised on a thread-pool thread, one at a time and in order, with no lock held. Handlers
/// must return quickly, must not block on this session, and must marshal to the UI thread with
/// <c>InvokeAsync</c>/<c>Post</c>, never a synchronous <c>Invoke</c>. <see cref="PlaybackEvent.Closed"/> and
/// <see cref="PlaybackEvent.Failed"/> are final: nothing is raised after them. Disposal stops new events, but one
/// already being delivered may still arrive while, or just after, the session is disposed. A handler that throws is
/// traced and does not stop delivery of the events after it.
/// <para>
/// Kodi runs once: a Kodi that is open already takes the file, and the session then stops the file when it is
/// disposed and leaves Kodi open. Otherwise the session starts Kodi and closes it. A Kodi with a
/// <c>portable_data</c> folder beside it is started in portable mode (<c>-p</c>). Kodi from the Microsoft Store is
/// started by its app id. A Kodi the session started that does not answer within a minute (its remote control is
/// off, or another program has the port) raises <see cref="PlaybackEvent.Failed"/>.
/// </para>
/// <para>
/// When Kodi opens another file, the session raises <see cref="PlaybackEvent.FileChanged"/> and what follows belongs
/// to that file. A file the viewer stops raises it with no path. <see cref="PlaybackEvent.Position"/> is raised at
/// most once a second. <see cref="PlaybackEvent.Playing"/> and <see cref="PlaybackEvent.Paused"/> come as Kodi
/// announces them, so a pause right after a play is raised too, however soon it follows. Kodi has no way to open a file paused, so a paused start pauses it the moment it starts
/// playing. <see cref="PlaybackEvent.Loaded"/> comes once it is paused. A Kodi that was playing something else takes
/// a moment to switch: what it played before is reported only if it is still there 3 s after the file was sent.
/// </para>
/// <para>
/// A session that follows a Kodi the viewer opened attaches only while a video plays there and ends with
/// <see cref="PlaybackEvent.Closed"/> when it stops, because Kodi is often left open with nothing playing.
/// </para>
/// </remarks>
public sealed class KodiSession : IPlayerSession, IAttachableSession, IControllablePlayer
{
    private const string Name = "Kodi";
    private const string PortableFolder = "portable_data";
    private const int OpenTries = 3;
    private const int NotStopped = 0;
    private const int StoppedEarly = 1;
    private const int StoppedAtEnd = 2;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan OwnFileWait = TimeSpan.FromSeconds(3);

    // A first start, when Kodi builds its databases, takes well under this.
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(1);

    // Kodi 21 takes about 3.5 s to shut down, which the 3 s other players get would cut short with a kill.
    private static readonly TimeSpan DefaultCloseTimeout = TimeSpan.FromSeconds(10);

    private readonly PlayerInfo _player;
    private readonly Func<CancellationToken, Task<IKodiLink?>> _connect;
    private readonly Func<ProcessStartInfo, IPlayerProcess> _start;
    private readonly Func<string, bool> _folderExists;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _startupInterval;
    private readonly TimeSpan _closeTimeout;
    private readonly bool _attached;

    private readonly Lock _gate = new();

    // Orders Playing and Paused between the poll loop and Kodi's announcements.
    private readonly Lock _playGate = new();
    private readonly EventPump _pump;
    private readonly CancellationTokenSource _stop = new();

    private IPlayerProcess? _process;
    private IKodiLink? _link;
    private int? _playerId;
    private long _startStamp;
    private bool _started;
    private bool _disposed;
    private volatile bool _detached;
    private bool _answered;
    private bool _loadedRaised;

    // Written by the link's reader when Kodi says so, read by the poll loop.
    private int _stopKind;
    private int _itemChanged;

    // Counts the pauses and resumes Kodi announced: an answer asked for before the last one is older than it.
    private int _heard;

    // Under _playGate: whether the last Playing or Paused raised said it plays.
    private bool? _lastPlaying;

    // Touched only by the poll loop.
    private bool _open;
    private bool _sawPlaying;
    private bool _endedRaised;
    private bool _pauseAtStart;
    private bool _awaitsOwnFile;
    private long _openedStamp;
    private TimeSpan _lastTotal;
    private long? _lastPositionStamp;
    private string? _currentFile;
    private int _looksWithNothing;

    /// <param name="player">Kodi as detected. <see cref="PlayerInfo.ExePath"/> is launched when no Kodi is open.</param>
    /// <param name="connect">A link to the Kodi that is open now. Null when there is none.</param>
    /// <param name="start">Starts the player process.</param>
    /// <param name="folderExists">Whether a folder exists (default <see cref="Directory.Exists"/>).</param>
    /// <param name="time">The clock for throttling positions and judging an early exit.</param>
    /// <param name="pollInterval">How often Kodi is asked once a file is open (default 500 ms).</param>
    /// <param name="closeTimeout">How long disposal waits for Kodi to close before killing it (default 10 s).</param>
    /// <param name="attached">The session follows a Kodi the viewer started, and never closes it.</param>
    public KodiSession(
        PlayerInfo player,
        Func<CancellationToken, Task<IKodiLink?>> connect,
        Func<ProcessStartInfo, IPlayerProcess> start,
        Func<string, bool>? folderExists = null,
        TimeProvider? time = null,
        TimeSpan? pollInterval = null,
        TimeSpan? closeTimeout = null,
        bool attached = false)
    {
        _player = player;
        _connect = connect;
        _start = start;
        _folderExists = folderExists ?? Directory.Exists;
        _time = time ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _startupInterval = _pollInterval < StartupPollInterval ? _pollInterval : StartupPollInterval;
        _closeTimeout = closeTimeout ?? DefaultCloseTimeout;
        _attached = attached;
        _pump = new EventPump(Name, () => Event);
    }

    /// <summary>A session wired to a real process and Kodi's JSON-RPC on <paramref name="port"/>.</summary>
    public static KodiSession Create(PlayerInfo player, int port = KodiRpc.DefaultPort) =>
        new(player, ct => KodiLink.ConnectAsync(port, ct), PlayerProcess.Start);

    /// <summary>A session for a Kodi the viewer started. Use <see cref="AttachAsync"/>, not <see cref="StartAsync"/>.</summary>
    public static KodiSession CreateAttached(int port = KodiRpc.DefaultPort) =>
        new(
            new PlayerInfo(PlayerDetector.KodiId, Name, "", TracksProgress: true),
            ct => KodiLink.ConnectAsync(port, ct),
            PlayerProcess.Start,
            attached: true);

    public string PlayerName => Name;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    /// <summary>True when a Kodi is open and a video plays in it.</summary>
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

        var link = await _connect(ct).ConfigureAwait(false);
        if (link is null) return false;

        if (await link.CallAsync(KodiRpc.ActivePlayers, null, ct).ConfigureAwait(false) is not { } players
            || KodiRpc.VideoPlayer(players) is null
            || !Adopt(link))
        {
            await link.DisposeAsync().ConfigureAwait(false);
            return false;
        }

        _ = Task.Run(() => RunAsync(link, null, null, stop), CancellationToken.None);
        return true;
    }

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) =>
        StartAsync(filePath, startAt, paused: false, ct);

    /// <summary>
    /// Opens the file in the Kodi that is open, or in one it launches. With <paramref name="paused"/> the file is
    /// paused as soon as it starts playing.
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

        var link = await _connect(ct).ConfigureAwait(false);
        if (link is null)
        {
            var startInfo = new ProcessStartInfo(_player.ExePath) { UseShellExecute = false };
            if (StoreApp.AppIdOf(_player.ExePath) is null
                && Path.GetDirectoryName(_player.ExePath) is { Length: > 0 } folder
                && _folderExists(Path.Combine(folder, PortableFolder)))
            {
                startInfo.ArgumentList.Add("-p");
            }

            _startStamp = _time.GetTimestamp();
            var process = PlayerLaunch.TryStart(_start, startInfo, Name, _player.ExePath, out var failure);
            if (process is null)
            {
                _pump.Raise(new PlaybackEvent.Failed(failure));
                return;
            }

            lock (_gate) _process = process;
            _ = ObserveExitAsync(process);
        }

        (_currentFile, _pauseAtStart) = (filePath, paused);
        _ = Task.Run(() => RunAsync(link, filePath, startAt, stop), CancellationToken.None);
    }

    /// <summary>Asks Kodi for its position right now. Null when no video plays or it does not answer.</summary>
    public async Task<TimeSpan?> GetPositionAsync(CancellationToken ct) =>
        (await ReadAsync(ct).ConfigureAwait(false))?.Position;

    /// <summary>What Kodi says right now. Null until Loaded, once Kodi has gone, and when no video plays or it does not answer.</summary>
    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_loadedRaised) return Task.FromResult<PlayerSnapshot?>(null);
        }

        return ReadAsync(ct);
    }

    public Task PlayAsync(CancellationToken ct) => SendAsync(KodiRpc.PlayPause, id => KodiRpc.PlayPauseParams(id, play: true), ct);

    public Task PauseAsync(CancellationToken ct) => SendAsync(KodiRpc.PlayPause, id => KodiRpc.PlayPauseParams(id, play: false), ct);

    public Task SeekAsync(TimeSpan at, CancellationToken ct) => SendAsync(KodiRpc.Seek, id => KodiRpc.SeekParams(id, at), ct);

    public void Detach() => _detached = true;

    /// <summary>
    /// Closes Kodi if this session started it and it is still running (asks first, kills after the close timeout). In a
    /// Kodi that was open before, stops the file this session opened. Raises no events.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        IPlayerProcess? process;
        IKodiLink? link;
        int? playerId;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            (process, link, playerId, _link) = (_process, _link, _playerId, null);
        }

        _pump.Stop();
        await _stop.CancelAsync().ConfigureAwait(false);
        if (link is not null)
        {
            if (process is null && !_attached && !_detached && playerId is { } id)
            {
                await link.CallAsync(KodiRpc.Stop, KodiRpc.PlayerParams(id), CancellationToken.None).ConfigureAwait(false);
            }

            await link.DisposeAsync().ConfigureAwait(false);
        }

        if (process is not null) await PlayerLaunch.ReleaseAsync(process, _closeTimeout, _detached).ConfigureAwait(false);
    }

    // The link and the player to talk to. Null when there is none to talk to now.
    private (IKodiLink Link, int PlayerId)? Target()
    {
        lock (_gate)
        {
            return !_pump.IsFinished && !_disposed && _link is { } link && _playerId is { } id ? (link, id) : null;
        }
    }

    private async Task<PlayerSnapshot?> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Target() is not var (link, id)) return null;

        return await link.CallAsync(KodiRpc.Properties, KodiRpc.PropertiesParams(id), ct).ConfigureAwait(false) is { } properties
            && KodiRpc.Time(properties, "time") is { } at && KodiRpc.Speed(properties) is { } speed
                ? new PlayerSnapshot(speed != 0, at)
                : null;
    }

    private async Task SendAsync(string method, Func<int, string> parameters, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Target() is not var (link, id)) return;

        if (await link.CallAsync(method, parameters(id), ct).ConfigureAwait(false) is null)
        {
            Trace.TraceError($"{Name} session: the player did not take {method}");
        }
    }

    // Takes the link as the session's own. False when the session was disposed meanwhile.
    private bool Adopt(IKodiLink link)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            (_link, _answered) = (link, true);
        }

        link.Notified += OnNotified;
        _ = ObserveLinkAsync(link);
        return true;
    }

    private void OnNotified(string method, JsonElement data)
    {
        switch (method)
        {
            case KodiRpc.OnStop:
                Volatile.Write(ref _stopKind, KodiRpc.StoppedAtEnd(data) ? StoppedAtEnd : StoppedEarly);
                break;
            case KodiRpc.OnPlay:
                Volatile.Write(ref _stopKind, NotStopped);
                Volatile.Write(ref _itemChanged, 1);
                break;
            case KodiRpc.OnPause:
                Heard(playing: false);
                break;
            case KodiRpc.OnResume:
                Heard(playing: true);
                break;
        }
    }

    // A play or pause between two looks shows only here. Before Loaded the poll loop alone tells the start apart.
    private void Heard(bool playing)
    {
        Interlocked.Increment(ref _heard);
        lock (_gate)
        {
            if (!_loadedRaised) return;
        }

        ShowPlaying(playing);
    }

    private bool ShowPlaying(bool playing)
    {
        lock (_playGate)
        {
            var changed = _lastPlaying != playing;
            _lastPlaying = playing;
            if (changed) _pump.Raise(playing ? new PlaybackEvent.Playing() : new PlaybackEvent.Paused());
            return changed;
        }
    }

    private async Task RunAsync(IKodiLink? link, string? file, TimeSpan? startAt, CancellationToken stop)
    {
        try
        {
            if (link is null)
            {
                // Kodi takes a few seconds to start listening.
                while ((link = await _connect(stop).ConfigureAwait(false)) is null)
                {
                    if (_time.GetElapsedTime(_startStamp) >= ConnectTimeout)
                    {
                        _pump.Raise(new PlaybackEvent.Failed($"Couldn't connect to {Name}"));
                        return;
                    }

                    await Task.Delay(_startupInterval, stop).ConfigureAwait(false);
                }
            }

            if (!_attached && !Adopt(link))
            {
                await link.DisposeAsync().ConfigureAwait(false);
                return;
            }

            if (file is not null && !await OpenAsync(link, file, startAt, stop).ConfigureAwait(false))
            {
                _pump.Raise(new PlaybackEvent.Failed($"{Name} couldn't open the file"));
                return;
            }

            await PollAsync(link, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception e)
        {
            Trace.TraceError($"{Name} session: asking the player failed: {e.GetType().Name}: {e.Message}");
            _pump.Raise(new PlaybackEvent.ReportingStopped());

            // A Kodi this session started still reports its exit. Nothing else would end the session.
            bool launched;
            lock (_gate) launched = _process is not null;
            if (!launched) _pump.Raise(new PlaybackEvent.Closed());
        }
    }

    private async Task<bool> OpenAsync(IKodiLink link, string file, TimeSpan? startAt, CancellationToken stop)
    {
        bool launched;
        lock (_gate) launched = _process is not null;

        // A Kodi that has only just started may refuse while it is still loading.
        for (var tries = launched ? OpenTries : 1; ; await Task.Delay(_pollInterval, stop).ConfigureAwait(false))
        {
            if (await link.CallAsync(KodiRpc.Open, KodiRpc.OpenParams(file, startAt), stop).ConfigureAwait(false) is not null)
            {
                (_awaitsOwnFile, _openedStamp) = (true, _time.GetTimestamp());
                return true;
            }

            if (--tries == 0) return false;
        }
    }

    private async Task PollAsync(IKodiLink link, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            if (await link.CallAsync(KodiRpc.ActivePlayers, null, stop).ConfigureAwait(false) is { } players)
            {
                var heard = Volatile.Read(ref _heard);
                if (KodiRpc.VideoPlayer(players) is { } id
                    && await link.CallAsync(KodiRpc.Properties, KodiRpc.PropertiesParams(id), stop).ConfigureAwait(false) is { } properties)
                {
                    lock (_gate) _playerId = id;
                    await ApplyAsync(link, id, properties, heard, stop).ConfigureAwait(false);
                }
                else if (NothingPlays())
                {
                    return;
                }
            }

            bool loaded;
            lock (_gate) loaded = _loadedRaised;
            await Task.Delay(loaded ? _pollInterval : _startupInterval, stop).ConfigureAwait(false);
        }
    }

    // True when that ends the session.
    private bool NothingPlays()
    {
        // The notification that says how the file stopped can be a moment behind the answer that shows it gone.
        var kind = Volatile.Read(ref _stopKind);
        if ((_open || _attached) && kind == NotStopped && ++_looksWithNothing < 2) return false;

        _looksWithNothing = 0;
        lock (_gate) _playerId = null;

        if (_open)
        {
            _open = false;
            lock (_playGate) _lastPlaying = null;
            if (kind != StoppedAtEnd)
            {
                (_currentFile, _sawPlaying, _lastPositionStamp) = (null, false, null);
                lock (_gate) _loadedRaised = false;
                _pump.Raise(new PlaybackEvent.FileChanged(null));
            }
            else if (_sawPlaying && !_endedRaised)
            {
                _endedRaised = true;
                _pump.Raise(new PlaybackEvent.Ended());
            }
        }

        if (!_attached) return false;

        _pump.Raise(new PlaybackEvent.Closed());
        return true;
    }

    /// <param name="heard">The count of Kodi's pause and resume announcements when <paramref name="properties"/> were asked for.</param>
    private async Task ApplyAsync(IKodiLink link, int playerId, JsonElement properties, int heard, CancellationToken stop)
    {
        if (KodiRpc.Time(properties, "totaltime") is not { } total || total <= TimeSpan.Zero
            || KodiRpc.Time(properties, "time") is not { } at
            || KodiRpc.Speed(properties) is not { } speed)
        {
            return; // still opening
        }

        _looksWithNothing = 0;
        var playing = speed != 0;
        var itemChanged = Interlocked.Exchange(ref _itemChanged, 0) == 1;
        if (!_open || itemChanged || total != _lastTotal)
        {
            // The properties say a video plays and not which one. A file that cannot be named yet is asked for again.
            var path = await link.CallAsync(KodiRpc.Item, KodiRpc.ItemParams(playerId), stop).ConfigureAwait(false) is { } item
                ? KodiRpc.File(item)
                : null;
            if (path is null && _currentFile is null) return;

            if (_awaitsOwnFile)
            {
                if (!PlayerPaths.Same(path, _currentFile) && _time.GetElapsedTime(_openedStamp) < OwnFileWait)
                {
                    return; // Kodi still shows what it played before; _open stays false, so the next look asks again
                }

                _awaitsOwnFile = false;
            }

            (_open, _lastTotal) = (true, total);
            if (path is not null && !PlayerPaths.Same(path, _currentFile))
            {
                _currentFile = path;
                (_sawPlaying, _endedRaised, _lastPositionStamp) = (false, false, null);
                lock (_playGate) _lastPlaying = null;
                lock (_gate) _loadedRaised = false;
                _pump.Raise(new PlaybackEvent.FileChanged(path));
            }
        }

        if (_pauseAtStart)
        {
            if (playing)
            {
                await link.CallAsync(KodiRpc.PlayPause, KodiRpc.PlayPauseParams(playerId, play: false), stop).ConfigureAwait(false);
                return; // the next look confirms it
            }

            _pauseAtStart = false;
        }

        if (!_loadedRaised)
        {
            lock (_gate) _loadedRaised = true;
            _pump.Raise(new PlaybackEvent.Loaded(total));
        }

        (_sawPlaying, _endedRaised) = (true, false);

        // What Kodi announced since these properties were asked for is newer than they are.
        if (Volatile.Read(ref _heard) != heard)
        {
            lock (_playGate) playing = _lastPlaying ?? playing;
        }

        var changed = ShowPlaying(playing);

        var now = _time.GetTimestamp();
        var due = _lastPositionStamp is not { } last || _time.GetElapsedTime(last, now) >= PositionInterval;
        if ((playing && due) || (!playing && changed))
        {
            _lastPositionStamp = now;
            _pump.Raise(new PlaybackEvent.Position(at));
        }
    }

    // Kodi that goes while the session did not start it is seen only here.
    private async Task ObserveLinkAsync(IKodiLink link)
    {
        await link.Closed.ConfigureAwait(false);

        lock (_gate)
        {
            if (_disposed || _process is not null) return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _pump.Raise(new PlaybackEvent.Closed());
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
