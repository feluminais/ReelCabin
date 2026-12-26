using System.Diagnostics;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;

namespace ReelCabin.Core.Party;

/// <summary>
/// This app's seat in one watch-together room at a time: it opens the room's file in the chosen player, keeps that player
/// in step at every change to the room and every <see cref="PartyRules.TickEvery"/>, and sends the room a status every
/// <see cref="PartyRules.StatusEvery"/>. Leaving, or the room going, leaves the player playing on its own.
/// </summary>
/// <remarks>
/// A player inside this app follows through a <see cref="PartyFollower"/>, and what a person presses in it comes through
/// <see cref="PressAsync"/>. Any other player is read and led through a <see cref="PartyReconciler"/>.
/// <para>
/// The tick, the wake that a change to the room gives and the calls below take turns under one gate. A tick that finds it
/// taken is skipped, and a wake waits. Nothing the player or the server does throws out of either. A server that can't be
/// reached makes the session <see cref="OutOfSync"/>: the player is left alone and each tick asks to rejoin.
/// </para>
/// </remarks>
public sealed class PartySession : IAsyncDisposable
{
    public const string ChoosePlayerReason = "Choose a player from the list in Settings to watch together.";
    public const string TurnSharingOnReason = "Turn sharing on to watch together.";
    public const string BlockedReason = "The host blocked you from this room.";

    private const int NothingPlays = -1;

    private readonly IPartyService _service;
    private readonly IPlaybackService _playback;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposing = new();

    // Guarded by _gate.
    private string? _id;
    private volatile ServerClock _clock;
    private PartyReconciler _reconciler = new();
    private IControllablePlayer? _player;
    private Action<PlaybackEvent>? _onPlayerEvent;
    private int? _playerFileId;
    private ITimer? _ticker;
    private MemberState? _reported;
    private long _reportedStamp;

    // The state the player last followed.
    private PartyState? _followed;

    // Held for moments only, and never while the server or a player is waited for: what a person presses waits for
    // nothing but this. Guards the fields below, writing _state, and in which order the app's own player is told things.
    private readonly Lock _pressGate = new();
    private PartyFollower _follower = new();
    private IOwnedPlayer? _owned;
    private double? _ownedDurationS;
    private double? _pressedSeekS;
    private bool? _pressedPlay;
    private bool _telling;
    private PartyControl _noticeControl;
    private bool _noticeRestricted;

    private volatile PartyState? _state;
    private volatile string? _notice;
    private volatile bool _outOfSync;
    private volatile bool _opening;
    private int _playerEnded;

    // The player said it plays, or pauses, since the last tick read these.
    private int _playerPlayed;
    private int _playerPaused;

    private int _wakeQueued;
    private Task? _waking;
    private Task? _told;
    private int _fetchAsked;
    private int _stepAsked;

    // The newest state the server sent by itself, whichever room it is of: one can come before the join it follows is
    // answered.
    private readonly Lock _pushGate = new();
    private PartyState? _pushed;

    // The file the playback service last said plays, or NothingPlays. Heard while opening too.
    private int _nowPlaying = NothingPlays;

    public PartySession(IPartyService service, IPlaybackService playback, TimeProvider time)
    {
        _service = service;
        _playback = playback;
        _time = time;
        _clock = new ServerClock(time);
        Chat = new PartyChat(service.GetMessagesAsync, time);
        service.Changed += OnServiceChanged;
        service.StatePushed += OnStatePushed;
        service.LinesPushed += OnLinesPushed;
        playback.NowPlayingChanged += OnNowPlayingChanged;
    }

    /// <summary><see cref="State"/>, <see cref="Notice"/> or <see cref="OutOfSync"/> changed. On a background thread.</summary>
    public event Action? Changed;

    /// <summary>The room as last heard, or null outside one.</summary>
    public PartyState? State => _state;

    /// <summary>The last thing to tell the person, until the room's control changes or the session ends.</summary>
    public string? Notice => _notice;

    /// <summary>The server can't be reached: the player plays on its own until the room answers again.</summary>
    public bool OutOfSync => _outOfSync;

    public long ServerNowMs => _clock.NowMs;

    public long RoundTripMs => _clock.LastTripMs;

    /// <summary>What is written and what happens in the room.</summary>
    public PartyChat Chat { get; }

    public event Action? Blocked;

    /// <summary>
    /// Whether this seat may play, pause and seek now. The player's controls follow it. False outside a room. With the
    /// server out of reach the player is the person's own.
    /// </summary>
    public bool CanSteer => _state is { } state && (_outOfSync || state.Started && state.CanSteer(state.You));

    /// <summary>Opens a room on the file with this device as host and plays it, paused until Start.</summary>
    /// <returns>Null, or why it couldn't start. A refused switch keeps the current session. The reason a
    /// player didn't start is in the activity log.</returns>
    public Task<string?> StartAsync(int fileId, CancellationToken ct) => EnterAsync(c => _service.CreateAsync(fileId, c), "This file is no longer available.", ct);

    /// <summary>Seats this device in the room and plays its file from where the room is.</summary>
    /// <returns><inheritdoc cref="StartAsync"/></returns>
    public Task<string?> JoinAsync(string id, CancellationToken ct) => EnterAsync(c => _service.JoinAsync(id, c), "This room is no longer available.", ct);

    /// <summary>Sends the host's Start, Continue or Next.</summary>
    public Task SendAsync(PartyCommandKind kind)
    {
        if (kind is not (PartyCommandKind.Start or PartyCommandKind.Continue or PartyCommandKind.Next))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Play, pause and seek come from the player.");

        return UnderGateAsync(async () =>
        {
            if (_id is { } id && _state is { } state && !_outOfSync)
                await AskAndFollowAsync(ct => _service.CommandAsync(id, new PartyCommand(kind, null, state.Seq), ct));
        });
    }

    public Task SetControlAsync(PartyControl control) => UnderGateAsync(async () =>
    {
        if (_id is { } id && !_outOfSync)
            await AskAsync(ct => _service.SetControlAsync(id, control, ct));
    });

    public Task SetPlayingAsync(bool playing)
    {
        lock (_pressGate)
        {
            if (_owned is not null)
                return PressAsync(playing ? PartyCommandKind.Play : PartyCommandKind.Pause, null, _disposing.Token);
        }

        return UnderGateAsync(() => AskToPlayAsync(playing));
    }

    /// <summary>What the viewer pressed in the app's own player. Moves the player at once and tells the room.</summary>
    /// <remarks>
    /// Does nothing while <see cref="CanSteer"/> is false, for Play while the room waits for someone, and for a player
    /// outside this app. A press the room refuses is undone.
    /// </remarks>
    /// <param name="at">Where a seek goes. Only a seek reads it.</param>
    /// <returns>Finishes when the player has taken it, whatever the room says to it later.</returns>
    public Task PressAsync(PartyCommandKind kind, TimeSpan? at, CancellationToken ct)
    {
        if (kind is not (PartyCommandKind.Play or PartyCommandKind.Pause or PartyCommandKind.Seek))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only play, pause and seek are pressed in a player.");
        if (kind == PartyCommandKind.Seek && at is null)
            throw new ArgumentException("A seek needs a place to go to.", nameof(at));

        ct.ThrowIfCancellationRequested();
        lock (_pressGate)
        {
            if (_owned is not { } player || _state is not { } state)
                return Task.CompletedTask;

            if (!CanSteer)
            {
                // Before Start nobody steers, so there is nothing to say about who may.
                if (state.Started)
                {
                    SetNotice(IsRestricted(state) ? PartyReconciler.RestrictedNotice : PartyReconciler.HostOnlyNotice);
                    _ = Task.Run(RaiseChanged, CancellationToken.None);
                }

                return Task.CompletedTask;
            }

            if (!_outOfSync)
            {
                if (kind == PartyCommandKind.Play && state.WaitingFor is not null)
                    return Task.CompletedTask;

                _follower.Pressed(kind, at?.TotalSeconds, _clock.NowMs);
                if (kind == PartyCommandKind.Seek)
                    _pressedSeekS = at?.TotalSeconds;
                else
                    _pressedPlay = kind == PartyCommandKind.Play;
                if (!_telling)
                {
                    _telling = true;
                    Volatile.Write(ref _told, Task.Run(TellAsync, CancellationToken.None));
                }
            }

            return DriveAsync(player, kind switch
            {
                PartyCommandKind.Play => new PartyAction.Play(),
                PartyCommandKind.Pause => new PartyAction.Pause(),
                _ => new PartyAction.Seek(at.GetValueOrDefault().TotalSeconds),
            }, ct);
        }
    }

    // Called with _gate held.
    private async Task AskToPlayAsync(bool playing)
    {
        if (_state is { Started: true, Ended: false } state && !_outOfSync &&
            state.WaitingFor is null && state.Playing != playing && state.CanSteer(state.You))
        {
            var command = new PartyCommand(playing ? PartyCommandKind.Play : PartyCommandKind.Pause, null, state.Seq);
            await AskAndFollowAsync(ct => _service.CommandAsync(state.Id, command, ct));
        }
    }

    /// <summary>Writes into the room's chat. Waits for nothing else the session does.</summary>
    /// <returns><see cref="SayOutcome.Unreachable"/> while out of sync, and <see cref="SayOutcome.NotSeated"/> outside a room.</returns>
    public async Task<SayOutcome> SayAsync(string text, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_state is not { } state)
            return SayOutcome.NotSeated;
        if (_outOfSync)
            return SayOutcome.Unreachable;

        try
        {
            var said = await _service.SayAsync(state.Id, text, ct);
            if (said.Message is { } message)
                Chat.Take(new PartyLines(state.Id, [message]), _disposing.Token);
            return said.Outcome;
        }
        catch (Exception e) when (e is ServerUnreachableException or ApiException or IdentityChangedException)
        {
            return SayOutcome.Unreachable;
        }
    }

    public Task ModerateAsync(string roomId, int targetId, PartyModeration action) => UnderGateAsync(async () =>
    {
        if (_state is { } state && string.Equals(state.Id, roomId, StringComparison.Ordinal) && !_outOfSync &&
            state.Members.Any(member => member.Id == state.You && member.IsHost))
        {
            // A host change between snapshots can refuse moderation while leaving the session intact.
            await AskAsync(ct => _service.ModerateAsync(state.Id, targetId, action, ct), endOnMissing: false);
        }
    });

    /// <summary>Leaves the room. The player plays on.</summary>
    public Task LeaveAsync() => UnderGateAsync(LeaveCoreAsync);

    /// <summary>
    /// Finishes when the work holding the gate now (a fetch, a leave, a call) has. <see cref="Changed"/> can come
    /// before that work ends, and a tick that comes meanwhile is skipped.
    /// </summary>
    internal Task WhenIdleAsync() => UnderGateAsync(() => Task.CompletedTask);

    /// <summary>
    /// Finishes once the room has answered what was pressed, and the last change the service told of has been taken in
    /// and followed.
    /// </summary>
    internal async Task WhenWokenAsync()
    {
        if (Volatile.Read(ref _told) is { } told)
            await told;
        if (Volatile.Read(ref _waking) is { } waking)
            await waking;
    }

    /// <summary>Stops following without telling the room, which lets the member go after <see cref="PartyRules.SilentAfter"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        _service.Changed -= OnServiceChanged;
        _service.StatePushed -= OnStatePushed;
        _service.LinesPushed -= OnLinesPushed;
        _playback.NowPlayingChanged -= OnNowPlayingChanged;
        await _disposing.CancelAsync();
        await _gate.WaitAsync();
        try
        {
            End();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> EnterAsync(Func<CancellationToken, Task<PartyState?>> enter, string unavailable, CancellationToken ct)
    {
        if (!_playback.CanControlChosenPlayer)
            return ChoosePlayerReason;
        if (!_service.Available)
            return TurnSharingOnReason;

        await _gate.WaitAsync(ct);
        try
        {
            var clock = new ServerClock(_time);
            var sent = _time.GetTimestamp();
            PartyState? state;
            try
            {
                state = await enter(ct);
            }
            catch (Exception e) when (e is ServerUnreachableException or ApiException or IdentityChangedException)
            {
                return e.Message;
            }

            if (state is { Blocked: true })
                return BlockedReason;
            if (state is null || state.You < 0)
                return unavailable;

            // Create and Join move the server seat only after accepting the destination.
            End();
            clock.Sample(sent, _time.GetTimestamp(), state.NowMs);
            _clock = clock;
            _id = state.Id;
            FollowAfresh();
            lock (_pressGate)
                _state = state;
            Chat.Open(state, _disposing.Token);
            TakePushed();
            state = _state ?? state;
            var startS = Math.Max(0, PartyReconciler.ExpectedS(state, clock.NowMs));
            if (!await OpenAsync(state.FileId, TimeSpan.FromSeconds(startS), paused: !state.Playing))
            {
                await LeaveCoreAsync();
                return null;
            }

            _ticker = _time.CreateTimer(_ => _ = TickAsync(), null, PartyRules.TickEvery, PartyRules.TickEvery);
            RaiseChanged();
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task TickAsync()
    {
        if (!_gate.Wait(0))
            return;

        try
        {
            await FollowAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // Unlike a tick it waits its turn: it knows of a change that whatever holds the gate may not.
    private Task WakeAsync() => UnderGateAsync(async () =>
    {
        // From here on a change queues one more wake behind the gate.
        Volatile.Write(ref _wakeQueued, 0);
        var fetch = Interlocked.Exchange(ref _fetchAsked, 0) == 1;
        var step = Interlocked.Exchange(ref _stepAsked, 0) == 1;
        if (_id is not { } id)
            return;

        TakePushed();
        if (fetch && !_outOfSync && !await AskAsync(ct => _service.GetAsync(id, ct)))
            return;

        // A change to the members alone asks nothing of the player.
        if (_outOfSync || step || !IsFollowed())
            await FollowAsync();
    });

    // Sends the room what was pressed, one command at a time, as each carries the Seq that the one before it left. What
    // is pressed meanwhile goes together: the last place, then the last play or pause.
    private async Task TellAsync()
    {
        try
        {
            while (NextPressed() is var (id, command))
            {
                try
                {
                    var answer = await CallAsync(ct => _service.CommandAsync(id, command, ct));
                    await UnderGateAsync(async () =>
                    {
                        if (string.Equals(_id, id, StringComparison.Ordinal) && !_outOfSync)
                            await TakeAnswerAsync(answer);
                    });
                }
                catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
                {
                    // The sharing PC's own library couldn't be read, for example. The room never heard of the press, so
                    // it is undone like a refused one.
                    Trace.TraceWarning($"Telling a party what was pressed failed: {e}");
                }
            }
        }
        catch (OperationCanceledException) when (_disposing.IsCancellationRequested)
        {
            // Disposed mid-call.
        }

        // The player goes by the room again, from where the answers left it.
        Volatile.Write(ref _stepAsked, 1);
        Wake();
    }

    private (string Id, PartyCommand Command)? NextPressed()
    {
        lock (_pressGate)
        {
            if (_state is { } state && !_outOfSync && CanSteer)
            {
                if (_pressedSeekS is { } seekS)
                {
                    _pressedSeekS = null;
                    return (state.Id, new PartyCommand(PartyCommandKind.Seek, seekS, state.Seq));
                }

                // Pressed twice while the first was on its way, the room is there already. One that waits for someone
                // stands still too, and only a pause ends that.
                if (_pressedPlay is { } play && (play ? !state.Playing && state.WaitingFor is null : state.Playing || state.WaitingFor is not null))
                {
                    _pressedPlay = null;
                    return (state.Id, new PartyCommand(play ? PartyCommandKind.Play : PartyCommandKind.Pause, null, state.Seq));
                }
            }

            ForgetPressed();
            _telling = false;
            _follower.Settled();
            return null;
        }
    }

    // Called with _pressGate held.
    private void ForgetPressed()
    {
        _pressedSeekS = null;
        _pressedPlay = null;
    }

    // Called with _gate held. Whatever the player did until now was nobody's command.
    private void FollowAfresh()
    {
        _reconciler = new PartyReconciler();
        _reported = null;
        _followed = null;
        lock (_pressGate)
        {
            LetGo();
            _follower = new PartyFollower();
        }
    }

    // Called with _pressGate held. The player plays on its own from here.
    private void LetGo()
    {
        if (_owned is { } player && _follower.LetGo() is { } action)
            _ = DriveAsync(player, action, CancellationToken.None);
    }

    // Called with _gate held. For a call that a person made: what the room says to it reaches the player at once.
    private async Task AskAndFollowAsync(Func<CancellationToken, Task<PartyState?>> call)
    {
        if (await AskAsync(call) && !IsFollowed())
            await FollowAsync();
    }

    private bool IsFollowed() => _state is { } state && _followed is { } followed && state.SamePlayback(followed);

    // Called with _gate held. A step's own requests can bring a state newer than the one it went by, which gets a step
    // too. One is enough: a room that keeps changing wakes the session each time.
    private async Task FollowAsync()
    {
        try
        {
            if (await StepAsync() && !IsFollowed())
                await StepAsync();
        }
        catch (OperationCanceledException) when (_disposing.IsCancellationRequested)
        {
            // Disposed mid-step.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Following a party failed: {e}");
        }
    }

    // Called with _gate held. False when the session ended or is out of step with the server.
    private async Task<bool> StepAsync()
    {
        if (_id is not { } id || _state is not { } state)
            return false;

        if (_outOfSync)
            return await RejoinAsync(id);

        _followed = state;
        Chat.Follow(state, _disposing.Token);
        if (_playerFileId != state.FileId && !await OpenAsync(state.FileId, TimeSpan.Zero, paused: true))
        {
            await LeaveCoreAsync();
            return false;
        }

        if (LeadOwned(state) is var (reported, positionS))
            return await ReportAsync(id, reported, positionS);

        // Read before the snapshot is taken: what the player said after it belongs to the next step.
        var played = Interlocked.Exchange(ref _playerPlayed, 0) == 1;
        var paused = Interlocked.Exchange(ref _playerPaused, 0) == 1;
        var snapshot = await SnapshotAsync();
        if (Interlocked.Exchange(ref _playerEnded, 0) == 1)
            _reconciler.PlayerEnded();
        if (played)
            _reconciler.PlayerShowed(playing: true);
        if (paused)
            _reconciler.PlayerShowed(playing: false);

        foreach (var action in _reconciler.Step(state, snapshot, _clock.NowMs))
        {
            if (!await RunAsync(id, action))
                return false;
        }

        return await ReportAsync(id, _reconciler.Reported, snapshot?.Position.TotalSeconds);
    }

    // Called with _gate held. The app's own player is told without waiting for it: it can take seconds over a seek, and a
    // person's press comes next in line. Null for any other player.
    private (MemberState Reported, double? PositionS)? LeadOwned(PartyState state)
    {
        lock (_pressGate)
        {
            if (_owned is not { } player)
                return null;

            if (Interlocked.Exchange(ref _playerEnded, 0) == 1)
                _follower.PlayerEnded(_ownedDurationS);
            var now = player.Now;
            foreach (var action in _follower.Step(state, now, player.Feed, _clock.NowMs))
                _ = DriveAsync(player, action, _disposing.Token);
            return (_follower.Reported, now?.Position.TotalSeconds);
        }
    }

    // A player that is gone, or going, does nothing. The session hears that it closed on its own.
    private static async Task DriveAsync(IOwnedPlayer player, PartyAction action, CancellationToken ct)
    {
        try
        {
            await (action switch
            {
                PartyAction.Play => player.PlayAsync(ct),
                PartyAction.Pause => player.PauseAsync(ct),
                PartyAction.Seek seek => player.SeekAsync(TimeSpan.FromSeconds(seek.PositionS), ct),
                PartyAction.Nudge nudge => player.NudgeAsync(nudge.Factor, ct),
                _ => Task.CompletedTask,
            });
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            Trace.TraceWarning($"A command to the player failed: {e.Message}");
        }
    }

    // Called with _gate held.
    private async Task<bool> RejoinAsync(string id)
    {
        if (!await AskAsync(ct => _service.JoinAsync(id, ct)))
            return false;

        FollowAfresh();
        _outOfSync = false;
        RaiseChanged();
        return true;
    }

    // Called with _gate held. False when the session ended or lost the server.
    private async Task<bool> RunAsync(string id, PartyAction action)
    {
        switch (action)
        {
            case PartyAction.Play:
                await ToPlayerAsync((player, ct) => player.PlayAsync(ct));
                return true;

            case PartyAction.Pause:
                await ToPlayerAsync((player, ct) => player.PauseAsync(ct));
                return true;

            case PartyAction.Seek seek:
                await ToPlayerAsync((player, ct) => player.SeekAsync(TimeSpan.FromSeconds(seek.PositionS), ct));
                return true;

            case PartyAction.Send send:
                return await AskAsync(ct => _service.CommandAsync(id, send.Command, ct));

            case PartyAction.Notice notice:
                lock (_pressGate)
                    SetNotice(notice.Text);
                RaiseChanged();
                return true;

            default:
                return true;
        }
    }

    // Called with _gate held. False when the session ended or lost the server.
    private async Task<bool> ReportAsync(string id, MemberState state, double? positionS)
    {
        if (state == _reported && _time.GetElapsedTime(_reportedStamp) < PartyRules.StatusEvery)
            return true;

        _reported = state;
        _reportedStamp = _time.GetTimestamp();
        return await AskAsync(ct => _service.ReportAsync(id, new PartyStatus(state, positionS, Exact: _player is IOwnedPlayer), ct));
    }

    /// <summary>
    /// Called with _gate held. Takes a reply in: the clock learns from it and it becomes <see cref="State"/> unless it is
    /// older. A room that is gone, or that this device is no longer in, ends the session. A server that can't be reached
    /// makes it out of sync.
    /// </summary>
    /// <returns>Whether the session goes on in step.</returns>
    private async Task<bool> AskAsync(Func<CancellationToken, Task<PartyState?>> call, bool endOnMissing = true) =>
        await TakeAnswerAsync(await CallAsync(call), endOnMissing);

    private async Task<Answer> CallAsync(Func<CancellationToken, Task<PartyState?>> call)
    {
        var sent = _time.GetTimestamp();
        try
        {
            var reply = await call(_disposing.Token);
            return new Answer(reply, null, sent, _time.GetTimestamp());
        }
        catch (Exception e) when (e is ServerUnreachableException or ApiException or IdentityChangedException)
        {
            return new Answer(null, e, sent, sent);
        }
    }

    // Called with _gate held. As AskAsync, which says what an answer does.
    private async Task<bool> TakeAnswerAsync(Answer answer, bool endOnMissing = true)
    {
        if (answer.Failure is ServerUnreachableException)
        {
            if (!_outOfSync)
            {
                _outOfSync = true;
                lock (_pressGate)
                    LetGo();
                RaiseChanged();
            }

            return false;
        }

        if (answer.Failure is { } refusal)
        {
            Trace.TraceWarning($"A party request was refused: {refusal.Message}");
            if (endOnMissing || refusal is IdentityChangedException)
                End();
            return false;
        }

        var reply = answer.Reply;
        if (reply is { Blocked: true })
        {
            await ToPlayerAsync((player, ct) => player.PauseAsync(ct));
            End();
            Blocked?.Invoke();
            return false;
        }

        if (reply is null || reply.You < 0)
        {
            if (endOnMissing)
                End();
            return false;
        }

        _clock.Sample(answer.Sent, answer.Received, reply.NowMs);
        TakeIn(reply);
        return true;
    }

    // Called with _gate held. A state that came by itself says nothing of the clock: how long it was on its way is unknown.
    private void TakePushed()
    {
        PartyState? pushed;
        lock (_pushGate)
            pushed = _pushed;

        if (pushed is not null && !_outOfSync && string.Equals(pushed.Id, _id, StringComparison.Ordinal))
            TakeIn(pushed);
    }

    // Called with _gate held. Makes it the State, unless that is newer.
    private void TakeIn(PartyState reply)
    {
        PartyState? current;
        lock (_pressGate)
        {
            current = _state;
            if (current is not null && reply.Seq < current.Seq)
                return;

            if (_notice is not null && (reply.Control != _noticeControl || IsRestricted(reply) != _noticeRestricted))
                _notice = null;
            _state = reply;
        }

        if (current?.Seq != reply.Seq)
            RaiseChanged();
    }

    // Called with _pressGate held.
    private void SetNotice(string text)
    {
        _notice = text;
        _noticeControl = _state?.Control ?? default;
        _noticeRestricted = IsRestricted(_state);
    }

    private static bool IsRestricted(PartyState? state) =>
        state is not null && state.Members.Any(m => m.Id == state.You && m.PlaybackRestricted);

    // Called with _gate held.
    private async Task<bool> OpenAsync(int fileId, TimeSpan startAt, bool paused)
    {
        DropPlayer();
        IControllablePlayer? player;
        _opening = true;
        try
        {
            player = await _playback.PlayControlledAsync(fileId, startAt, paused, _disposing.Token);
        }
        finally
        {
            _opening = false;
        }

        // Closed before it was ever asked where it is: the Closed came while opening, when this session ignores it.
        if (player is null || Volatile.Read(ref _nowPlaying) != fileId)
            return false;

        _player = player;
        _playerFileId = fileId;
        _onPlayerEvent = e =>
        {
            if (!ReferenceEquals(Volatile.Read(ref _player), player))
                return;

            switch (e)
            {
                case PlaybackEvent.Ended:
                    Interlocked.Exchange(ref _playerEnded, 1);
                    if (player is IOwnedPlayer)
                        StepSoon();
                    break;
                case PlaybackEvent.Loaded { Duration: var duration } when duration > TimeSpan.Zero:
                    lock (_pressGate)
                        _ownedDurationS = duration.TotalSeconds;
                    break;
                case PlaybackEvent.Playing:
                    Interlocked.Exchange(ref _playerPlayed, 1);
                    break;
                case PlaybackEvent.Paused:
                    Interlocked.Exchange(ref _playerPaused, 1);
                    break;
            }
        };
        player.Event += _onPlayerEvent;
        if (player is IOwnedPlayer owned)
        {
            lock (_pressGate)
                _owned = owned;
            owned.FeedChanged += StepSoon;
        }

        return true;
    }

    // Called with _gate held. Stops listening to the player and leaves it as it is.
    private void DropPlayer()
    {
        if (_player is { } player && _onPlayerEvent is { } handler)
            player.Event -= handler;
        lock (_pressGate)
        {
            LetGo();
            _owned?.FeedChanged -= StepSoon;
            _owned = null;
            _ownedDurationS = null;
            ForgetPressed();
        }

        _player = null;
        _onPlayerEvent = null;
        _playerFileId = null;
        Interlocked.Exchange(ref _playerEnded, 0);
        Interlocked.Exchange(ref _playerPlayed, 0);
        Interlocked.Exchange(ref _playerPaused, 0);
    }

    // Called with _gate held. Null when there is no player, it can't say, or it is gone.
    private async Task<PlayerSnapshot?> SnapshotAsync()
    {
        if (_player is not { } player)
            return null;

        try
        {
            return await player.SnapshotAsync(_disposing.Token);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            Trace.TraceWarning($"Asking the player where it is failed: {e.Message}");
            return null;
        }
    }

    // Called with _gate held. A player that is gone, or going, does nothing. The session hears that it closed on its own.
    private async Task ToPlayerAsync(Func<IControllablePlayer, CancellationToken, Task> command)
    {
        if (_player is not { } player)
            return;

        try
        {
            await command(player, _disposing.Token);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            Trace.TraceWarning($"A command to the player failed: {e.Message}");
        }
    }

    // Called with _gate held.
    private async Task LeaveCoreAsync()
    {
        if (_id is not { } id)
            return;

        End();
        try
        {
            await _service.LeaveAsync(id, _disposing.Token);
        }
        catch (Exception e) when (e is ServerUnreachableException or ApiException or IdentityChangedException)
        {
            // The room lets a silent member go by itself.
            Trace.TraceInformation($"Leaving a party failed: {e.Message}");
        }
    }

    // Called with _gate held. Ends the session here and leaves the player playing.
    private void End()
    {
        _ticker?.Dispose();
        _ticker = null;
        DropPlayer();
        var had = _id is not null;
        _id = null;
        lock (_pressGate)
        {
            _state = null;
            _notice = null;
        }

        _outOfSync = false;
        Chat.Close();
        if (had)
            RaiseChanged();
    }

    private async Task UnderGateAsync(Func<Task> act)
    {
        try
        {
            await _gate.WaitAsync(_disposing.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await act();
        }
        catch (OperationCanceledException) when (_disposing.IsCancellationRequested)
        {
            // Disposed mid-call.
        }
        finally
        {
            _gate.Release();
        }
    }

    // On whichever thread the service raised it, which must not wait here.
    private void OnServiceChanged()
    {
        if (_state is null)
            return;

        Volatile.Write(ref _fetchAsked, 1);
        Wake();
    }

    // As OnServiceChanged.
    private void OnStatePushed(PartyState state)
    {
        lock (_pushGate)
        {
            if (_pushed is null || !string.Equals(_pushed.Id, state.Id, StringComparison.Ordinal) || state.Seq > _pushed.Seq)
                _pushed = state;
        }

        if (_state is not null)
            Wake();
    }

    private void OnLinesPushed(PartyLines lines) => Chat.Take(lines, _disposing.Token);

    // The app's own player ended, or runs short of data: the room hears of it before the next tick.
    private void StepSoon()
    {
        Volatile.Write(ref _stepAsked, 1);
        Wake();
    }

    private void Wake()
    {
        if (Interlocked.Exchange(ref _wakeQueued, 1) == 0)
            Volatile.Write(ref _waking, Task.Run(WakeAsync));
    }

    // The player closed, or moved to a file other than the room's. A move this session makes itself is expected.
    private void OnNowPlayingChanged(int? fileId)
    {
        Volatile.Write(ref _nowPlaying, fileId ?? NothingPlays);
        if (!_opening && _state is { } state && fileId != state.FileId)
            _ = Task.Run(LeaveAsync);
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A party session listener failed: {e}");
        }
    }

    /// <summary>What the server said to a request, or why it didn't. The stamps are from the clock's.</summary>
    private readonly record struct Answer(PartyState? Reply, Exception? Failure, long Sent, long Received);
}
