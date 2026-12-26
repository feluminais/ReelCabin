using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>A subtitle file offered with a film that comes from another PC.</summary>
/// <param name="Url">Where the player reads it.</param>
/// <param name="Title">What tells it from the others, such as "forced". Null when nothing does.</param>
/// <param name="Language">Its language code, when its name has one.</param>
public sealed record SubtitleFile(string Url, string? Title, string? Language);

/// <summary>
/// The app's own player: one film in libmpv, from Play until it is closed. Everything an interface needs is read from
/// memory, and everything it asks for is sent without waiting, so all of it is safe on the UI thread. Only
/// <see cref="DisposeAsync"/> takes time, on another thread.
/// </summary>
/// <remarks>
/// <see cref="Event"/> is what <c>PlaybackService</c> follows, as with every other player. <see cref="Changed"/> and
/// <see cref="Moved"/> are for the interface: raised on a background thread, or on the caller's when its own call made the
/// change. The others always come on a background thread.
/// </remarks>
public sealed class BuiltInPlayer : IOwnedPlayer, IMpvListener
{
    // Enough for a window to open on a slow PC. Without a picture the film would play as sound alone.
    private static readonly TimeSpan PictureTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MoveInterval = TimeSpan.FromMilliseconds(250);

    // A seek the film can't do ends without a word. After this its positions count again.
    private static readonly TimeSpan SeekTimeout = TimeSpan.FromSeconds(5);

    private readonly PlaybackTracks _tracks;
    private readonly Func<IReadOnlyDictionary<string, string>, IMpvListener, IMpv> _connect;
    private readonly Action<BuiltInPlayer>? _pictureWanted;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<SubtitleFile>>>? _subtitlesOf;
    private readonly Action<PlayerTuning>? _tuned;
    private readonly TimeProvider _time;
    private readonly EventPump _pump;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _pictureReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<Answer>> _asked = new();

    // PlaybackService saves to the database while it is told something. libmpv's event thread must not wait for that, or the
    // position would stand still.
    private readonly Channel<PlaybackEvent> _told = Channel.CreateUnbounded<PlaybackEvent>(new UnboundedChannelOptions { SingleReader = true });

    // Held while a picture is made and while the player ends, which takes longer than the UI thread may wait. Taken before _gate.
    private readonly Lock _pictureGate = new();

    // Only ever held for a moment: the UI thread takes it to read the state.
    private readonly Lock _gate = new();

    // Guarded by _gate.
    private IMpv? _mpv;
    private PlayerState _state = new();
    private PlayerTuning _tuning;
    private double _nudge = 1;
    private double _coveredBottom;
    private bool _paused;
    private bool _pausedForCache;
    private bool _lost;
    private bool _stepping;
    private bool _started;
    private bool _disposed;
    private string _film = "";
    private Source _source = new("", []);
    private double? _seekWhenOpen;
    private IReadOnlyList<SubtitleFile> _subtitles = [];
    private bool _subtitleChosen;
    private PickedTracks? _pickAgain;
    private int _opened;
    private ulong _openId;
    private bool _openTaken;
    private TaskCompletionSource? _change;
    private (Source Source, PickedTracks? Picked)? _goBack;
    private Func<Task>? _releasePicture;
    private Task _opening = Task.CompletedTask;
    private ulong _lastId;
    private ulong _seekId;
    private SeekStep _seek;
    private long _seekStamp;

    // Read from any thread without the gate.
    private double _positionS;
    private double _aheadS;
    private double _bytesPerSecond;

    // Touched only by the event thread, but for the reset on opening again.
    private volatile bool _fileLoaded;
    private bool _loadedRaised;
    private bool? _pausedRaised;
    private long? _reportStamp;
    private long? _moveStamp;
    private double _width;
    private double _height;

    /// <param name="tracks">The languages to start with.</param>
    /// <param name="tuning">How the film before this one played.</param>
    /// <param name="connect">Starts libmpv with these options.</param>
    /// <param name="pictureWanted">Asks for a window to show the picture in, which answers with <see cref="OpenPicture"/>. Null plays without one.</param>
    /// <param name="subtitlesOf">Finds the subtitle files that go with a stream. The film doesn't wait for them.</param>
    /// <param name="tuned">Told of every change to <see cref="Tuning"/>.</param>
    /// <param name="time">The clock for how often positions are told.</param>
    internal BuiltInPlayer(
        PlaybackTracks tracks,
        PlayerTuning tuning,
        Func<IReadOnlyDictionary<string, string>, IMpvListener, IMpv> connect,
        Action<BuiltInPlayer>? pictureWanted = null,
        Func<string, CancellationToken, Task<IReadOnlyList<SubtitleFile>>>? subtitlesOf = null,
        Action<PlayerTuning>? tuned = null,
        TimeProvider? time = null)
    {
        _tracks = tracks;
        _tuning = tuning.Kept();
        _connect = connect;
        _pictureWanted = pictureWanted;
        _subtitlesOf = subtitlesOf;
        _tuned = tuned;
        _time = time ?? TimeProvider.System;
        _pump = new EventPump("Built-in player", () => Event);
    }

    // A seek is sent, taken by mpv, begun, and done with the first picture at the new place. Positions in between are the old
    // place's, or those of an earlier seek.
    private enum SeekStep { None, Sent, Taken, Begun }

    private readonly record struct Answer(bool Ok, string? Value);

    // Subtitles that belong inside the film but come as files.
    private sealed record Source(string File, IReadOnlyList<SubtitleFile> Inside);

    public event Action<PlaybackEvent>? Event;

    /// <summary><see cref="State"/> or <see cref="Tuning"/> is another one now.</summary>
    public event Action? Changed;

    /// <summary>The position moved: at most four times a second while the film plays, and at once after a seek.</summary>
    public event Action? Moved;

    /// <summary>This player is done, whoever ended it. Raised once. Its window can go, or show why when <see cref="PlayerState.Failed"/>.</summary>
    public event Action? Closed;

    public event Action? FeedChanged;

    public bool TracksProgress => true;

    public PlayerState State
    {
        get { lock (_gate) return _state; }
    }

    public PlayerTuning Tuning
    {
        get { lock (_gate) return _tuning; }
    }

    /// <summary>Where the film is, or where it is going while it moves there.</summary>
    public TimeSpan Position => TimeSpan.FromSeconds(Volatile.Read(ref _positionS));

    public PlayerSnapshot? Now
    {
        get
        {
            lock (_gate) return _state.Open && !_disposed && !_pump.IsFinished ? new PlayerSnapshot(_state.Playing, Position) : null;
        }
    }

    public PlayerFeed Feed
    {
        get
        {
            lock (_gate) return new PlayerFeed(_state.Buffering && !_disposed, Volatile.Read(ref _aheadS), (long)Volatile.Read(ref _bytesPerSecond));
        }
    }

    /// <summary>What it was started with. Another version of the film doesn't change it. Empty before it starts.</summary>
    public string Film
    {
        get { lock (_gate) return _film; }
    }

    /// <summary>What it plays: a path, or the address of a stream. Empty before it starts.</summary>
    public string File
    {
        get { lock (_gate) return _source.File; }
    }

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => StartAsync(filePath, startAt, paused: false, ct);

    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException("A session plays one file; create a new session.");
            _started = true;
            _film = filePath;
            _source = new Source(filePath, []);
            _paused = paused;
            Put(_state);
            Volatile.Write(ref _positionS, Math.Max(0, startAt?.TotalSeconds ?? 0));

            // libmpv takes a while to load and the window to open. Neither may hold up whoever pressed Play.
            _opening = Task.Run(OpenAsync, CancellationToken.None);
            _ = Task.Run(TellAsync, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult(Now?.Position);

    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct) => Task.FromResult(Now);

    public Task PlayAsync(CancellationToken ct)
    {
        Play();
        return Task.CompletedTask;
    }

    public Task PauseAsync(CancellationToken ct)
    {
        Pause();
        return Task.CompletedTask;
    }

    public Task SeekAsync(TimeSpan at, CancellationToken ct)
    {
        Seek(at);
        return Task.CompletedTask;
    }

    public Task NudgeAsync(double factor, CancellationToken ct)
    {
        Retune(() => _nudge = double.IsFinite(factor) ? Math.Clamp(factor, 0.95, 1.05) : 1);
        return Task.CompletedTask;
    }

    /// <summary>Plays. A film that has ended starts over.</summary>
    public void Play()
    {
        if (State.Ended) Seek(TimeSpan.Zero);
        SetPaused(false);
    }

    public void Pause() => SetPaused(true);

    /// <summary>Goes to a place in the film.</summary>
    /// <param name="at">Kept within the film.</param>
    /// <param name="exact">False stops at the nearest full picture, which is much faster: for a picture that follows a dragged seek bar.</param>
    public void Seek(TimeSpan at, bool exact = true)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var end = _state.Duration > TimeSpan.Zero ? _state.Duration.TotalSeconds : double.MaxValue;
            var place = Math.Clamp(at.TotalSeconds, 0, end);
            Volatile.Write(ref _positionS, place);
            Put(_state with { Ended = false });
            if (_state.Open) SendSeek(place, exact);
            else _seekWhenOpen = place;
        }

        Moved?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>One frame on or back. Pauses first when it plays.</summary>
    public void Step(bool forward)
    {
        if (State is not { Open: true } state) return;
        if (state.Playing) SetPaused(true);
        lock (_gate)
        {
            _stepping = true;
            if (forward) _mpv?.Command(0, "frame-step", "1", "mute");
            else _mpv?.Command(0, "frame-back-step");
        }
    }

    public void PickAudio(int id)
    {
        lock (_gate)
        {
            if (_pickAgain is { } waiting) _pickAgain = waiting with { Audio = id };
        }

        Set("aid", id.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Null turns subtitles off.</summary>
    public void PickSubtitle(int? id)
    {
        lock (_gate)
        {
            _subtitleChosen = true;
            if (_pickAgain is { } waiting) _pickAgain = waiting with { Subtitle = id };
            SendSubtitle(id);
        }
    }

    /// <summary>Adds a subtitle file to the film and shows it. False when it isn't one.</summary>
    public async Task<bool> AddSubtitleAsync(string path)
    {
        lock (_gate) _subtitleChosen = true;
        var added = await AskAsync((mpv, id) => mpv.Command(id, "sub-add", path, "select")).ConfigureAwait(false);
        lock (_gate)
        {
            if (!added.Ok || _disposed) return added.Ok;

            // Offered again when the film has to be opened again.
            _subtitles = [.. _subtitles, new SubtitleFile(path, null, null)];
            SendStill();
        }

        return added.Ok;
    }

    /// <summary>Changes how the film plays. Only what differs from <see cref="Tuning"/> is sent.</summary>
    public void Tune(PlayerTuning tuning)
    {
        var kept = tuning.Kept();
        Retune(() => _tuning = kept);
        _tuned?.Invoke(kept);
        Changed?.Invoke();
    }

    /// <summary>The part of the picture's height, 0 to 1, that controls cover at the bottom. Subtitles go above it.</summary>
    public void CoverBottom(double part) => Retune(() => _coveredBottom = part);

    /// <summary>The sound devices of this PC, for <see cref="PlayerTuning.AudioDevice"/>.</summary>
    public async Task<IReadOnlyList<AudioDevice>> AudioDevicesAsync() =>
        MpvLists.AudioDevices((await AskAsync((mpv, id) => mpv.Get(id, "audio-device-list")).ConfigureAwait(false)).Value);

    /// <summary>Asks how the film plays, for an information panel. Ask while the panel is open, not all the time.</summary>
    public async Task<PlayerStats> StatsAsync()
    {
        var values = await Task.WhenAll(MpvStats.Properties.Select(property => AskAsync((mpv, id) => mpv.Get(id, property)))).ConfigureAwait(false);
        return MpvStats.Read(MpvStats.Properties.Zip(values, (name, answer) => (name, answer.Value))
            .ToDictionary(pair => pair.name, pair => pair.Value, StringComparer.Ordinal));
    }

    /// <summary>
    /// The stream behind the film broke and may come back: call <see cref="Reopen"/> then. Until that, what the player makes of
    /// the break counts for nothing: it takes it for the end of the film once it has played what it had.
    /// </summary>
    public void LoseStream()
    {
        Update(state =>
        {
            _lost = true;
            return state;
        });
    }

    /// <summary>
    /// Opens the same file again where it was, with the same tracks, after the stream behind it broke. It plays on or
    /// stays paused as before.
    /// </summary>
    public void Reopen()
    {
        lock (_gate)
        {
            if (_mpv is null || _disposed || !_started) return;

            KeepPicked();
            SendOpenAgain();
        }

        Changed?.Invoke();
        RaiseFeedChanged();
    }

    /// <summary>
    /// Goes on with another version of the film, such as a smaller picture, where this one is by then: playing or paused as it is, with
    /// the same subtitles and tuning. It stays one session, so no <see cref="Event"/> tells of it. Completes when that version is open.
    /// When it can't be opened, or <paramref name="ct"/> fires, the film goes on as it was.
    /// </summary>
    /// <param name="file">A path, or the address of a stream.</param>
    /// <param name="audio">The number of the sound track to turn on. Null leaves it to the languages the film started with.</param>
    /// <param name="inside">Subtitles from inside the film that this version has as files. They get the numbers they had in the film.</param>
    /// <param name="ct">Gives up.</param>
    /// <exception cref="IOException">It can't be opened.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> fired, another version was asked for, or the player ended.</exception>
    public async Task ReopenAsync(string file, int? audio, IReadOnlyList<SubtitleFile> inside, CancellationToken ct)
    {
        var change = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            KeepPicked();
            _change?.TrySetCanceled(CancellationToken.None);
            _change = change;
            _goBack ??= (_source, _pickAgain);
            _source = new Source(file, inside);
            if (_pickAgain is { } picked) _pickAgain = picked with { Audio = audio };

            // Before the first one is sent, this one is opened in its place.
            if (_opened > 0) SendOpenAgain();
        }

        Changed?.Invoke();
        RaiseFeedChanged();
        try
        {
            await change.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            GoBack(change);
            throw;
        }
    }

    private void GoBack(TaskCompletionSource change)
    {
        lock (_gate)
        {
            if (_change != change || _disposed || _goBack is not { } before) return;
            (_change, _goBack) = (null, null);
            (_source, _pickAgain) = before;
            if (_opened > 0) SendOpenAgain();
        }

        Changed?.Invoke();
        RaiseFeedChanged();
    }

    /// <summary>
    /// Gives this player a place to draw, before its film opens or later, when an earlier one was lost.
    /// </summary>
    /// <param name="device">An ID3D11Device to draw and decode with, or 0 to draw in memory.</param>
    /// <param name="frameReady">Wakes the thread that draws. Called from a thread that must not be held up.</param>
    /// <param name="release">
    /// Stops drawing and disposes the picture. Called when the player ends, which waits for it, so it must not need the UI
    /// thread: that one may be waiting for the player.
    /// </param>
    /// <returns>Null when it can't draw this way, or has ended.</returns>
    public MpvPicture? OpenPicture(nint device, Action frameReady, Func<Task> release)
    {
        MpvPicture? picture;
        lock (_pictureGate)
        {
            IMpv? mpv;
            lock (_gate) mpv = _disposed ? null : _mpv;
            picture = mpv?.OpenPicture(device, frameReady);
            if (picture is null) return null;
            _releasePicture = release;

            // libmpv drops the video track when its picture goes.
            lock (_gate)
            {
                if (_state.Open) mpv!.Set("vid", "auto");
            }
        }

        _pictureReady.TrySetResult();
        return picture;
    }

    /// <summary>The viewer closed the player. Ends the session as closing any other player's window does.</summary>
    public void Close()
    {
        // The last position told can be a second old. A player closed before its film opened still has to say something, or it
        // counts as one that reports nothing.
        Tell(Now is { } now ? new PlaybackEvent.Position(now.Position) : new PlaybackEvent.Paused());
        Tell(new PlaybackEvent.Closed());
    }

    /// <summary>Closing the app closes this player with it.</summary>
    public void Detach()
    {
    }

    public async ValueTask DisposeAsync()
    {
        Task opening;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            opening = _opening;
            _change?.TrySetCanceled(CancellationToken.None);
        }

        _pump.Stop();
        _told.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        Closed?.Invoke();
        await opening.ConfigureAwait(false);
        await Task.Run(EndAsync).ConfigureAwait(false);
        foreach (var asked in _asked.Values) asked.TrySetResult(default);
        _stop.Dispose();
    }

    private async Task EndAsync()
    {
        IMpv? mpv;
        Func<Task>? release;
        lock (_pictureGate)
        {
            (release, _releasePicture) = (_releasePicture, null);
            lock (_gate) (mpv, _mpv) = (_mpv, null);
        }

        // In this order: libmpv must not be ended while something still draws from it.
        if (release is not null) await release().ConfigureAwait(false);
        mpv?.Dispose();
    }

    private async Task TellAsync()
    {
        await foreach (var told in _told.Reader.ReadAllAsync().ConfigureAwait(false)) _pump.Raise(told);
    }

    private void Tell(PlaybackEvent e) => _told.Writer.TryWrite(e);

    private void RaiseFeedChanged() => ThreadPool.QueueUserWorkItem(_ => FeedChanged?.Invoke());

    private async Task OpenAsync()
    {
        try
        {
            PlayerTuning tuning;
            Dictionary<string, string> options;
            lock (_gate)
            {
                tuning = _tuning;
                options = MpvOptions.ForFilm(_tracks, _paused, tuning);
            }

            var mpv = _connect(options, this);
            lock (_gate)
            {
                _mpv = mpv;

                // Whatever was changed while libmpv started.
                SendTuning(MpvOptions.Tuned(tuning, coveredBottom: 0), tuning.ReduceLoudSounds);
            }

            if (_pictureWanted is not null)
            {
                _pictureWanted(this);
                await _pictureReady.Task.WaitAsync(PictureTimeout, _time, _stop.Token).ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (_disposed) return;

                // Whatever was pressed since Play.
                mpv.Set("pause", _paused ? "yes" : "no");
                SendOpen();
            }

            if (_subtitlesOf is not null) await OfferSubtitlesAsync(_subtitlesOf).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Closed before it opened.
        }
        catch (TimeoutException)
        {
            Fail("Couldn't show the video");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceError($"The built-in player didn't start: {e}");
            Fail("Couldn't start the built-in player");
        }
    }

    private async Task OfferSubtitlesAsync(Func<string, CancellationToken, Task<IReadOnlyList<SubtitleFile>>> subtitlesOf)
    {
        IReadOnlyList<SubtitleFile> found;
        try
        {
            found = await subtitlesOf(_film, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            Trace.TraceWarning($"No subtitle files for the stream: {e.GetType().Name}");
            return;
        }

        bool open;
        lock (_gate)
        {
            _subtitles = [.. found, .. _subtitles];
            open = _state.Open;
        }

        if (open) await AddSubtitlesAsync(found).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds subtitle files to the open film, then picks one if the viewer's wish isn't met yet: mpv picks by language when a file
    /// opens, before these are there. One at a time, so each gets the same number whenever the film is opened again.
    /// </summary>
    private async Task AddSubtitlesAsync(IReadOnlyList<SubtitleFile> files)
    {
        int opened;
        lock (_gate) opened = _opened;
        foreach (var file in files)
        {
            // "auto" doesn't show it.
            await AskAsync((mpv, id) => mpv.Command(id, "sub-add", file.Url, "auto", file.Title ?? "", file.Language ?? "")).ConfigureAwait(false);
        }

        var tracks = MpvLists.Tracks((await AskAsync((mpv, id) => mpv.Get(id, "track-list")).ConfigureAwait(false)).Value);
        lock (_gate)
        {
            if (opened != _opened || !_state.Open) return;
            if (_pickAgain is { } picked)
            {
                _pickAgain = null;
                SendSubtitle(picked.Subtitle);
            }
            else if (!_subtitleChosen && OfferedSubtitle(tracks) is { } offered)
            {
                SendSubtitle(offered);
            }
        }
    }

    // Called with _gate held. The file may be opened again before the last time is done, and mpv then has other tracks on
    // than the viewer picked: those still wait for the subtitle files.
    private void KeepPicked()
    {
        if (_state.Open) _pickAgain ??= MpvLists.Picked(_state.Tracks);
    }

    // The methods below with "Send" in the name are called with _gate held.
    private void SendOpen()
    {
        _opened++;
        Put(_state with { Tried = true });
        _seekWhenOpen = null;
        (_openId, _openTaken) = (++_lastId, false);
        _mpv?.Command(_openId, MpvOptions.Open(_source.File, Volatile.Read(ref _positionS)));
    }

    private void SendOpenAgain()
    {
        _lost = false;
        _fileLoaded = false;
        _seek = SeekStep.None;
        Put(_state with { Open = false, Ended = false });

        // At the end of what it had, mpv paused by itself.
        _mpv?.Set("pause", _paused ? "yes" : "no");
        SendOpen();
    }

    private void SendSubtitle(int? id)
    {
        _mpv?.Set("sid", id?.ToString(CultureInfo.InvariantCulture) ?? "no");
        SendStill();
    }

    // On pause libmpv draws once when a subtitle is picked. Lines it reads after that stay invisible until something else is
    // drawn, which going to the same place does.
    private void SendStill()
    {
        if (_state is { Open: true, Playing: false, Ended: false }) SendSeek(Volatile.Read(ref _positionS), exact: true);
    }

    private void SendSeek(double place, bool exact)
    {
        _seekId = ++_lastId;
        _seek = SeekStep.Sent;
        _seekStamp = _time.GetTimestamp();
        _mpv?.Command(_seekId, "seek", MpvOptions.Seconds(place), exact ? "absolute+exact" : "absolute+keyframes");
    }

    private void SendTuning(Dictionary<string, string> before, bool reducedLoudSounds)
    {
        foreach (var (name, value) in MpvOptions.Tuned(_tuning, _coveredBottom, _nudge))
        {
            if (before[name] != value) _mpv?.Set(name, value);
        }

        if (reducedLoudSounds != _tuning.ReduceLoudSounds) _mpv?.Command(0, MpvOptions.LoudSounds(_tuning.ReduceLoudSounds));
    }

    private void Set(string property, string value)
    {
        lock (_gate) _mpv?.Set(property, value);
    }

    private void SetPaused(bool paused)
    {
        bool fed;
        lock (_gate)
        {
            if (_disposed) return;
            var buffering = _state.Buffering;
            _paused = paused;
            _stepping = false;
            Put(_state);
            _mpv?.Set("pause", paused ? "yes" : "no");
            fed = buffering != _state.Buffering;
        }

        Changed?.Invoke();
        if (fed) RaiseFeedChanged();
    }

    /// <summary>Makes a change to what decides mpv's values, and sends those that became different.</summary>
    private void Retune(Action change)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var (before, reduced) = (MpvOptions.Tuned(_tuning, _coveredBottom, _nudge), _tuning.ReduceLoudSounds);
            change();
            SendTuning(before, reduced);
        }
    }

    private Task<Answer> AskAsync(Action<IMpv, ulong> ask)
    {
        lock (_gate)
        {
            if (_mpv is null || _disposed) return Task.FromResult(default(Answer));
            var id = ++_lastId;
            var answer = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
            _asked[id] = answer;
            ask(_mpv, id);
            return answer.Task;
        }
    }

    private void Fail(string message)
    {
        lock (_gate)
        {
            if (_disposed || _state.Failed) return;
            _paused = true;
            Put(_state with { Failed = true, Open = false });
        }

        Changed?.Invoke();
        Tell(new PlaybackEvent.Failed(message));
    }

    // With _gate held. What follows from the rest is worked out here alone.
    private void Put(PlayerState state) => _state = state with
    {
        Playing = !_paused && !state.Ended,
        Buffering = !_paused && (_pausedForCache || _lost || !state.Open),
    };

    /// <summary>Replaces the state, and tells the interface when it is another one.</summary>
    private void Update(Func<PlayerState, PlayerState> change)
    {
        bool changed, fed;
        lock (_gate)
        {
            if (_disposed) return;
            var before = _state;
            Put(change(before));
            changed = _state != before;
            fed = _state.Buffering != before.Buffering;
        }

        if (changed) Changed?.Invoke();
        if (fed) RaiseFeedChanged();
    }

    void IMpvListener.Number(MpvProperty property, double value)
    {
        switch (property)
        {
            case MpvProperty.TimePos:
                MovedTo(value);
                break;
            case MpvProperty.Duration:
                Update(state => state with { Duration = TimeSpan.FromSeconds(Math.Max(0, value)) });
                if (_fileLoaded) RaiseLoaded();
                break;
            case MpvProperty.CacheSpeed:
                Volatile.Write(ref _bytesPerSecond, Math.Max(0, value));
                break;
            case MpvProperty.CacheDuration:
                Volatile.Write(ref _aheadS, Math.Max(0, value));
                break;
            case MpvProperty.Width:
                _width = value;
                Reshape();
                break;
            case MpvProperty.Height:
                _height = value;
                Reshape();
                break;
        }
    }

    void IMpvListener.Flag(MpvProperty property, bool value)
    {
        switch (property)
        {
            // Until the file is open, what was pressed counts, and mpv is told.
            case MpvProperty.Pause when _fileLoaded:
                lock (_gate)
                {
                    // For a step mpv plays one frame and pauses again. Nobody pressed Play, so nobody is told.
                    if (_lost || (_stepping && !value)) break;
                }

                Update(state =>
                {
                    _paused = value;
                    return state;
                });
                RaisePaused(value);
                break;
            case MpvProperty.PausedForCache:
                Update(state =>
                {
                    _pausedForCache = value;
                    return state;
                });
                break;
            case MpvProperty.EofReached:
                var ended = false;
                Update(state =>
                {
                    if (value && _lost) return state;
                    if (value) _seek = SeekStep.None;
                    ended = value && !state.Ended;
                    return state with { Ended = value };
                });
                if (ended) Tell(new PlaybackEvent.Ended());
                break;
        }
    }

    void IMpvListener.Text(MpvProperty property, string? value)
    {
        switch (property)
        {
            case MpvProperty.TrackList:
                var tracks = MpvLists.Tracks(value);
                Update(state => state with { Tracks = tracks });
                break;
            case MpvProperty.ChapterList:
                var chapters = MpvLists.Chapters(value);
                // A film opened again in another version has none of its own, and none at all until it is open.
                if (chapters.Count > 0) Update(state => state with { Chapters = chapters });
                break;
        }
    }

    void IMpvListener.FileLoaded()
    {
        IReadOnlyList<SubtitleFile> subtitles;
        lock (_gate)
        {
            // An earlier file, which opened just before the one asked for since.
            if (!_openTaken) return;
            _fileLoaded = true;
            _change?.TrySetResult();
            (_change, _goBack) = (null, null);
            subtitles = [.. _source.Inside, .. _subtitles];
            if (MpvOptions.IsStream(_source.File)) _mpv?.Set(MpvOptions.FollowsReferences, "no");
            if (_pickAgain?.Audio is { } audio) _mpv?.Set("aid", audio.ToString(CultureInfo.InvariantCulture));
            if (_seekWhenOpen is { } place) SendSeek(place, exact: true);
            _seekWhenOpen = null;
        }

        Update(state => state with { Open = true });
        if (State.Duration > TimeSpan.Zero) RaiseLoaded();
        _ = AddSubtitlesAsync(subtitles);
    }

    void IMpvListener.FileEnded(string? error)
    {
        lock (_gate)
        {
            if (!_openTaken) return;
            _fileLoaded = false;
            if (error is null || _lost) return;
        }

        Trace.TraceWarning($"The built-in player couldn't play a file: {error}");
        lock (_gate)
        {
            // Whoever asked for this version goes back to the one before.
            if (_change?.TrySetException(new IOException("This version can't be played")) == true) return;
        }

        Fail("This file can't be played");
    }

    void IMpvListener.SeekStarted()
    {
        lock (_gate)
        {
            if (_seek == SeekStep.Taken) _seek = SeekStep.Begun;
        }
    }

    void IMpvListener.Restarted()
    {
        lock (_gate)
        {
            if (_seek == SeekStep.Begun) _seek = SeekStep.None;
        }

        // A file without a length still opened.
        if (_fileLoaded) RaiseLoaded();
    }

    void IMpvListener.Replied(ulong id, bool ok, string? value)
    {
        lock (_gate)
        {
            if (id == _openId) _openTaken = true;
            if (id == _seekId && _seek == SeekStep.Sent) _seek = ok ? SeekStep.Taken : SeekStep.None;
        }

        if (_asked.TryRemove(id, out var asked)) asked.TrySetResult(new Answer(ok, value));
    }

    private void Reshape()
    {
        if (_width > 0 && _height > 0) Update(state => state with { Shape = _width / _height });
    }

    // Runs for every frame of the film, so it allocates only when a second or a quarter of one has passed.
    private void MovedTo(double positionS)
    {
        var now = _time.GetTimestamp();
        lock (_gate)
        {
            if (!_state.Open) return;
            if (_seek != SeekStep.None && _time.GetElapsedTime(_seekStamp, now) < SeekTimeout) return;
            _seek = SeekStep.None;
            Volatile.Write(ref _positionS, Math.Max(0, positionS));
        }

        if (_loadedRaised && IsDue(ref _reportStamp, now, ReportInterval)) Tell(new PlaybackEvent.Position(Position));
        if (Moved is { } moved && IsDue(ref _moveStamp, now, MoveInterval)) moved();
    }

    private bool IsDue(ref long? last, long now, TimeSpan interval)
    {
        if (last is { } stamp && _time.GetElapsedTime(stamp, now) < interval) return false;
        last = now;
        return true;
    }

    private void RaiseLoaded()
    {
        if (_loadedRaised) return;
        _loadedRaised = true;
        Tell(new PlaybackEvent.Loaded(State.Duration));
        bool paused;
        lock (_gate) paused = _paused;
        RaisePaused(paused);
    }

    private void RaisePaused(bool paused)
    {
        if (!_loadedRaised || _pausedRaised == paused) return;
        _pausedRaised = paused;
        Tell(paused ? new PlaybackEvent.Paused() : new PlaybackEvent.Playing());
    }

    /// <summary>The subtitle to show from the files added, or null when the film's own choice stands.</summary>
    private int? OfferedSubtitle(IReadOnlyList<PlayerTrack> tracks)
    {
        var offered = tracks.Where(t => t is { Kind: TrackKind.Subtitle, External: true }).ToList();
        var shown = tracks.FirstOrDefault(t => t is { Kind: TrackKind.Subtitle, Selected: true });
        var wanted = _tracks.SubtitleCode;
        if (wanted is not null)
        {
            if (SameLanguage(shown?.Language, wanted)) return null;
            if (offered.Find(t => SameLanguage(t.Language, wanted)) is { } match) return match.Id;
        }

        var wantsAny = wanted is not null || _tracks.Subtitles == PlaybackTracks.On;
        return shown is null && wantsAny && offered.Count > 0 ? offered[0].Id : null;
    }

    private static bool SameLanguage(string? language, string wanted) =>
        language is not null && string.Equals(FfprobeMediaInfoProbe.NormalizeLanguage(language) ?? language,
            FfprobeMediaInfoProbe.NormalizeLanguage(wanted) ?? wanted, StringComparison.OrdinalIgnoreCase);
}
