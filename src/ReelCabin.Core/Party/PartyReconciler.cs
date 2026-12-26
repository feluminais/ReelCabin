using ReelCabin.Core.Players;

namespace ReelCabin.Core.Party;

/// <summary>What following a room asks of this app: something to do to the player, a command for the room, or words to show.</summary>
public abstract record PartyAction
{
    public sealed record Play : PartyAction;

    public sealed record Pause : PartyAction;

    public sealed record Seek(double PositionS) : PartyAction;

    /// <summary>Plays at <paramref name="Factor"/> times the speed, to fall in step. 1 ends that.</summary>
    public sealed record Nudge(double Factor) : PartyAction;

    /// <summary>A person moved their own player and may: the room hears it.</summary>
    public sealed record Send(PartyCommand Command) : PartyAction;

    public sealed record Notice(string Text) : PartyAction;
}

/// <summary>
/// Keeps one player in step with a room: each <see cref="Step"/> compares what the player does with what the room says
/// and returns what to do about it. Has no clock, I/O or locking of its own: time is the serverNowMs argument, and the
/// caller keeps calls from overlapping.
/// </summary>
/// <remarks>
/// A change the player shows since the last step (playing or paused, or a position more than
/// <see cref="PartyRules.DriftLimit"/> from where it should have run to) is the echo of this app's own move when one of
/// that kind went out within <see cref="PartyRules.EchoWindow"/>, and a person's otherwise. A person's move goes to the
/// room, or is undone when they may not make it. Anything else follows the room. A player that sits on this app's seek
/// before it runs on, as MPC-HC can on a stream, is seeked that much further ahead next time the room is playing.
/// <para>
/// A step looks at the player once, so a player that took this app's Play and was paused by hand before the next step
/// is paused at both. <see cref="PlayerShowed"/> says what the player did in between, and that pause is then a person's
/// move like one a step has seen.
/// </para>
/// <para>
/// A flip to paused is acted on a tick late: a player at the end of the file shows paused just before it says it ended.
/// From <see cref="PlayerEnded"/> on, the player is left alone until it plays on or the room moves to another file. A
/// room that has not ended <see cref="PartyRules.EndConfirmAfter"/> after the player did plays on without it: that end
/// was a dropped stream, and the player follows the room again.
/// </para>
/// </remarks>
public sealed class PartyReconciler
{
    public const string HostOnlyNotice = "Only the host can control playback";
    public const string RestrictedNotice = "The host restricted your playback controls";

    // Positions since the player last paused or jumped, oldest first: what a stall is judged on.
    private readonly Queue<(long AtMs, double PositionS)> _playingSince = new();

    private int? _fileId;
    private PlayerSnapshot? _last;
    private long _lastAtMs;
    private long? _playSentMs;
    private long? _pauseSentMs;
    private long? _seekSentMs;
    private SeekGuard? _guard;
    private bool _ended;

    // The step that heard of the player's end.
    private long? _endedAtMs;

    // The first step of the player's present buffering.
    private long? _bufferingSinceMs;

    // PlayerEnded came since the last step, so the snapshot of this step may still be from before the end.
    private bool _endedJustNow;

    // The step that saw the player flip to paused, while that flip waits.
    private long? _pauseHeldMs;

    // The player said it plays, or pauses, since the last step that took its snapshot as the one to compare with.
    private bool _playedSince;
    private bool _pausedSince;

    // How long the player last sat on this app's seek before it ran on, capped at SeekGap. Kept across files: it belongs
    // to the player and the stream it reads.
    private double _seekDelayS;

    /// <summary>What the next status says.</summary>
    public MemberState Reported { get; private set; } = MemberState.Loading;

    /// <param name="state">The room as this member last heard it.</param>
    /// <param name="player">What the player does now, or null while it can't say.</param>
    /// <param name="serverNowMs">The server's time now, in Unix milliseconds.</param>
    public IReadOnlyList<PartyAction> Step(PartyState state, PlayerSnapshot? player, long serverNowMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.FileId != _fileId)
            Forget(state.FileId);

        var endedJustNow = _endedJustNow;
        _endedJustNow = false;
        if (endedJustNow)
            _endedAtMs = serverNowMs;
        else if (_ended && !state.Ended && _endedAtMs is { } at && serverNowMs - at >= PartyRules.EndConfirmAfter.TotalMilliseconds)
            (_ended, _endedAtMs) = (false, null);

        if (player is not { } now)
        {
            // What the player did while it couldn't say is nobody's move.
            _last = null;
            _pauseHeldMs = null;
            (_playedSince, _pausedSince) = (false, false);
            _playingSince.Clear();
            _bufferingSinceMs = null;
            Reported = _ended ? MemberState.Ended : MemberState.Loading;
            return [];
        }

        var nowS = now.Position.TotalSeconds;
        var flipped = false;
        var jumped = false;
        var leapt = false;
        if (_last is { } last)
        {
            var predictedS = last.Position.TotalSeconds + (last.Playing ? (serverNowMs - _lastAtMs) / 1000.0 : 0);
            var moved = Math.Abs(nowS - predictedS) > PartyRules.DriftLimit.TotalSeconds;

            // Out of step with the room at both looks, and in step in between: a hand undid what the player had taken.
            var undone = last.Playing == now.Playing && now.Playing != RoomPlays(state) && (now.Playing ? _pausedSince : _playedSince);
            flipped = (last.Playing != now.Playing || undone)
                && !Recent(now.Playing ? _playSentMs : _pauseSentMs, serverNowMs, PartyRules.EchoWindow);

            // Further than playing and whole-second positions take it: the player jumped.
            leapt = Math.Abs(nowS - predictedS) > PartyRules.PositionStep.TotalSeconds;

            // A player can show this app's seek later than EchoWindow. Jumping onto its target, it is that seek landing.
            var landing = _guard is { Landed: false } pending && leapt && OnTarget(pending, nowS);
            jumped = moved && !landing && !Recent(_seekSentMs, serverNowMs, PartyRules.EchoWindow);
            if (moved)
                _playingSince.Clear();

            // Playing on from where it was, the player never reached the end. The step that hears of the end may still
            // see the player from just before it.
            if (_ended && !endedJustNow && now.Playing && nowS > last.Position.TotalSeconds)
                (_ended, _endedAtMs) = (false, null);
        }

        Reported = Report(state, now, nowS, serverNowMs);
        _bufferingSinceMs = Reported == MemberState.Buffering ? _bufferingSinceMs ?? serverNowMs : null;

        // At the end of the file a player shows paused just before it says it ended, so a flip to paused waits for the next
        // tick. Once it ended, nobody paused it. The wait is counted in time, since a room change takes a step of its own
        // right after another one, and up to half a tick, since a tick can come a little early.
        var pausedFlip = flipped && !now.Playing;
        var waited = _pauseHeldMs is { } heldMs && serverNowMs - heldMs >= PartyRules.TickEvery.TotalMilliseconds / 2;
        if (pausedFlip && !waited && !_ended && !state.Ended)
        {
            _pauseHeldMs ??= serverNowMs;
            return [];
        }

        if (!pausedFlip)
            _pauseHeldMs = null;
        _last = now;
        _lastAtMs = serverNowMs;
        (_playedSince, _pausedSince) = (false, false);

        if (state.Ended || _ended)
            return [];

        return flipped || jumped ? PersonMoved(state, now, nowS, flipped, jumped, serverNowMs) : Follow(state, now, nowS, leapt, serverNowMs);
    }

    /// <summary>
    /// The player reached the end of the file. Holds until the room moves to another file or the player plays on, and
    /// meanwhile the player is left as it is.
    /// </summary>
    public void PlayerEnded()
    {
        _ended = true;
        _endedJustNow = true;
    }

    /// <summary>The player said it plays, or pauses, since the last step.</summary>
    public void PlayerShowed(bool playing)
    {
        if (playing)
            _playedSince = true;
        else
            _pausedSince = true;
    }

    /// <summary>Where the room's playback is at <paramref name="nowMs"/>, in seconds.</summary>
    internal static double ExpectedS(PartyState state, long nowMs) =>
        state.Playing ? state.PositionS + (nowMs - state.AtMs) / 1000.0 : state.PositionS;

    private static bool Recent(long? sentMs, long nowMs, TimeSpan within) => sentMs is { } at && nowMs - at < within.TotalMilliseconds;

    private static bool RoomPlays(PartyState state) => state.Started && state.Playing;

    private static Anchor AnchorOf(PartyState state) => new(state.Started, state.Playing, state.PositionS, state.AtMs);

    private IReadOnlyList<PartyAction> PersonMoved(PartyState state, PlayerSnapshot now, double nowS, bool flipped, bool jumped, long nowMs)
    {
        // The player left this app's seek by a person's hand, so how long it would have sat there is unknown.
        _guard = null;
        var mayControl = state.CanSteer(state.You);
        if (state.Started && mayControl)
        {
            if (!jumped)
                return [new PartyAction.Send(new PartyCommand(now.Playing ? PartyCommandKind.Play : PartyCommandKind.Pause, null, state.Seq))];

            // Both in one step: the seek goes now and the flip next step, with the Seq the seek leaves behind.
            if (flipped)
                _last = now with { Playing = !now.Playing };
            return [new PartyAction.Send(new PartyCommand(PartyCommandKind.Seek, nowS, state.Seq))];
        }

        var undo = new List<PartyAction>();
        if (jumped)
            undo.Add(SeekTo(state, nowMs));
        if (flipped)
            undo.Add(PlayOrPause(RoomPlays(state), nowMs));

        // Before Start nobody steers, so there is nothing to say about who may.
        if (state.Started)
            undo.Add(new PartyAction.Notice(state.Members.Any(m => m.Id == state.You && m.PlaybackRestricted)
                ? RestrictedNotice : HostOnlyNotice));
        return undo;
    }

    /// <param name="leapt">The player jumped since the last step, by more than playing on explains.</param>
    private List<PartyAction> Follow(PartyState state, PlayerSnapshot now, double nowS, bool leapt, long nowMs)
    {
        var actions = new List<PartyAction>();
        if (_guard is { } guard)
            _guard = Watch(guard, state, now, nowS, leapt, nowMs);

        // A player still sitting where this app seeked it is on its way, however far the room has run since. A room that
        // runs on while the player sits is met where it will be once the player moves. A stalled player is the room's to
        // wait for: a seek would start its buffering, and the time until the room holds, over. Once the stall outlasts
        // StallAfter and one status more, a room that still plays is not waiting for this member: it held already, or
        // plays on without them, and the player is seeked to it.
        var drift = Math.Abs(nowS - ExpectedS(state, nowMs));
        var stalled = Reported == MemberState.Buffering && RoomPlays(state)
            && Recent(_bufferingSinceMs, nowMs, PartyRules.StallAfter + PartyRules.StatusEvery);
        if (drift > PartyRules.DriftLimit.TotalSeconds && _guard is null && !stalled && !Recent(_seekSentMs, nowMs, PartyRules.SeekGap))
            actions.Add(SeekTo(state, nowMs, RoomPlays(state) ? _seekDelayS : 0));

        var playing = RoomPlays(state);
        if (now.Playing != playing && !Recent(playing ? _playSentMs : _pauseSentMs, nowMs, PartyRules.EchoWindow))
            actions.Add(PlayOrPause(playing, nowMs));
        return actions;
    }

    private PartyAction.Seek SeekTo(PartyState state, long nowMs, double leadS = 0)
    {
        var targetS = ExpectedS(state, nowMs) + leadS;
        _seekSentMs = nowMs;
        _guard = new SeekGuard(targetS, AnchorOf(state), nowMs, Landed: false);
        return new PartyAction.Seek(targetS);
    }

    /// <summary>
    /// The guard until the player has shown the seek and moved on from it, the room moves elsewhere, or a seek that never
    /// showed is <see cref="PartyRules.SeekGap"/> old. The seek shows as a jump onto its target: a player running through
    /// the target on its own hasn't shown it. A player that landed and then ran on ahead, playing, in a playing room that
    /// stayed put, gives its seek delay: the time since the seek less how far it has run, which whole-second positions
    /// only round.
    /// </summary>
    private SeekGuard? Watch(SeekGuard guard, PartyState state, PlayerSnapshot now, double nowS, bool leapt, long nowMs)
    {
        if (guard.Room != AnchorOf(state))
            return null;

        if (OnTarget(guard, nowS) && (guard.Landed || leapt))
            return guard with { Landed = true };

        if (!guard.Landed)
            return Recent(guard.SentMs, nowMs, PartyRules.SeekGap) ? guard : null;

        var ranS = nowS - guard.TargetS;
        if (ranS > 0 && now.Playing && RoomPlays(state))
            _seekDelayS = Math.Clamp((nowMs - guard.SentMs) / 1000.0 - ranS, 0, PartyRules.SeekGap.TotalSeconds);
        return null;
    }

    private static bool OnTarget(SeekGuard guard, double nowS) => Math.Abs(nowS - guard.TargetS) <= PartyRules.PositionStep.TotalSeconds;

    private PartyAction PlayOrPause(bool play, long nowMs)
    {
        if (play)
        {
            _playSentMs = nowMs;
            return new PartyAction.Play();
        }

        _pauseSentMs = nowMs;
        return new PartyAction.Pause();
    }

    private MemberState Report(PartyState state, PlayerSnapshot now, double nowS, long nowMs)
    {
        if (!now.Playing)
            _playingSince.Clear();
        else
            _playingSince.Enqueue((nowMs, nowS));

        // Keeps the newest sample at least StallWindow old at the head.
        var windowMs = PartyRules.StallWindow.TotalMilliseconds;
        while (_playingSince.Count > 1 && nowMs - _playingSince.ElementAt(1).AtMs >= windowMs)
            _playingSince.Dequeue();

        if (_ended)
            return MemberState.Ended;
        if (!state.Started || !now.Playing)
            return MemberState.Ready;

        var stalled = _playingSince.TryPeek(out var then) && nowMs - then.AtMs >= windowMs
            && nowS - then.PositionS < PartyRules.StallProgress.TotalSeconds;
        return RoomPlays(state) && stalled ? MemberState.Buffering : MemberState.Playing;
    }

    private void Forget(int fileId)
    {
        _fileId = fileId;
        _last = null;
        _playSentMs = null;
        _pauseSentMs = null;
        _seekSentMs = null;
        _guard = null;
        _ended = false;
        _endedAtMs = null;
        _bufferingSinceMs = null;
        _endedJustNow = false;
        _pauseHeldMs = null;
        (_playedSince, _pausedSince) = (false, false);
        _playingSince.Clear();
    }

    /// <summary>Where the room's playback was anchored: any change to it is a new place to follow.</summary>
    private readonly record struct Anchor(bool Started, bool Playing, double PositionS, long AtMs);

    /// <summary>This app's last seek, until the player moves on from it or the room moves elsewhere.</summary>
    /// <param name="Landed">The player has been seen jumping onto the target.</param>
    private readonly record struct SeekGuard(double TargetS, Anchor Room, long SentMs, bool Landed);
}
