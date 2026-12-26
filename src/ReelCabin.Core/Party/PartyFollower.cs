using ReelCabin.Core.Players;

namespace ReelCabin.Core.Party;

/// <summary>
/// Keeps a player inside this app in step with a room: each <see cref="Step"/> says what the player should do next. Has no
/// clock, I/O or locking of its own: time is the nowMs argument, in the server's Unix milliseconds, and the caller keeps
/// calls from overlapping.
/// </summary>
/// <remarks>
/// It guesses nothing, unlike <see cref="PartyReconciler"/>, which has only an outside player to read. What a person
/// presses comes through <see cref="Pressed"/>, so whatever else the player does that the room doesn't is put right.
/// <para>
/// From a press until the room has answered it (<see cref="Settled"/>) the player does as pressed, and the room isn't
/// followed: what is known of it is from before the press. After that the room's word is final. A play or pause it
/// refused is undone where the player stands, with no seek, so nothing visibly jumps.
/// </para>
/// <para>
/// Up to <see cref="PartyRules.OwnDriftLimit"/> from the room the player closes the gap by playing a little faster or
/// slower, and further off by a seek. It starts past <see cref="PartyRules.InStep"/> and ends within
/// <see cref="PartyRules.NudgeUntil"/>, or once past the room, so it doesn't swing to and fro.
/// </para>
/// </remarks>
public sealed class PartyFollower
{
    // A nudge closes the gap in about this many seconds, within speeds nobody hears the difference of.
    private const double NudgeClosesInS = 10;
    private const double LeastNudge = 0.015;
    private const double MostNudge = 0.05;

    // How many looks at the player a nudge is judged on, so a single odd one does nothing, and the least time between them.
    private const int Looks = 3;
    private const long LookGapMs = 200;

    // What a player has to have read ahead more than before to count as still reading.
    private const double ReadsAheadS = 0.1;

    private readonly Queue<double> _drifts = new(Looks);
    private long _lookedAtMs;
    private double _nudge = 1;

    private PartyState? _room;

    // The last play or pause the player was given, by a person or from here.
    private Given? _given;

    private long? _seekSentMs;
    private Seeking? _seeking;

    // How long the player's last seek in a playing room took to play on. Kept across files: it belongs to the player and
    // the stream it reads.
    private double _seekDelayS;

    // The player goes to the room's place, however near it is: somebody moved the room, or a seek pressed here was refused.
    private bool _place;

    // Even one that is there already: a seek is what gets a player going again whose stream was cut short.
    private bool _evenThere;

    private bool _pressing;
    private bool _settled;

    private Ending? _endedJustNow;
    private End? _end;

    // The first step of the player's present wait for data in a playing room.
    private long? _bufferingSinceMs;

    // The player ran short of data and hasn't been reported ready since.
    private Refill? _refill;

    /// <summary>What the next status says.</summary>
    public MemberState Reported { get; private set; } = MemberState.Loading;

    /// <param name="state">The room as this member last heard it.</param>
    /// <param name="player">What the player does now, or null while it has no file open.</param>
    /// <param name="feed">How the player is being fed.</param>
    /// <param name="nowMs">The server's time now, in Unix milliseconds.</param>
    public IReadOnlyList<PartyAction> Step(PartyState state, PlayerSnapshot? player, PlayerFeed feed, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        TakeRoom(state);
        if (player is not { } now)
        {
            _seeking = null;
            _bufferingSinceMs = null;
            _refill = null;
            _drifts.Clear();
            Reported = _end is null ? MemberState.Loading : MemberState.Ended;
            return [];
        }

        var nowS = now.Position.TotalSeconds;
        var expectedS = ExpectedS(state, nowMs);
        TakeEnd(state, nowS, expectedS, nowMs);
        TakeAnswer(state, expectedS, nowMs);
        if (!_pressing)
            _seeking = Watch(state, now, feed, nowS, nowMs);
        Reported = Report(state, now, feed, nowMs);
        if (_pressing)
            return [];

        var actions = new List<PartyAction>();
        if (state.Ended || _end is not null)
        {
            NudgeBy(1, actions);
            return actions;
        }

        if (NeedsSeek(Math.Abs(nowS - expectedS), nowMs))
            actions.Add(SeekTo(state, expectedS, nowMs));

        var playing = RoomPlays(state);
        if (_seeking is not null || !playing || !now.Playing || _bufferingSinceMs is not null)
            _drifts.Clear();
        else
            Look(nowS - expectedS, nowMs);
        NudgeBy(Nudge(), actions);
        if (now.Playing != playing && !(_given is { } given && given.Playing == playing && Recent(given.AtMs, nowMs, PartyRules.CommandTakes)))
        {
            _given = new Given(playing, nowMs);
            actions.Add(playing ? new PartyAction.Play() : new PartyAction.Pause());
        }

        return actions;
    }

    /// <summary>A person pressed play, pause or seek. The player does it already, and the room is asked.</summary>
    /// <param name="positionS">Where a seek goes, in seconds.</param>
    public void Pressed(PartyCommandKind kind, double? positionS, long nowMs)
    {
        _pressing = true;
        if (kind == PartyCommandKind.Seek && positionS is { } targetS)
        {
            _endedJustNow = null;
            _end = null;
            (_place, _evenThere) = (false, false);
            _seekSentMs = nowMs;
            _seeking = new Seeking(targetS, nowMs, Pressed: true);
        }
        else
        {
            _given = new Given(kind == PartyCommandKind.Play, nowMs);
        }
    }

    /// <summary>The room has answered every press, and the state that the next <see cref="Step"/> gets has the answer.</summary>
    public void Settled()
    {
        _settled = _pressing;
        _pressing = false;
    }

    /// <summary>
    /// The player reached the end of the file. Near where the room is, that is the room's end too, and the player is left
    /// there until the room moves. Anywhere else the stream was cut short, and the player goes back to the room.
    /// </summary>
    /// <param name="durationS">The file's length in seconds, or null when unknown.</param>
    public void PlayerEnded(double? durationS) => _endedJustNow = new Ending(durationS);

    /// <summary>What it takes to leave the player playing on its own, or null: the end of a nudge.</summary>
    public PartyAction? LetGo()
    {
        var nudged = _nudge != 1;
        _nudge = 1;
        _drifts.Clear();
        return nudged ? new PartyAction.Nudge(1) : null;
    }

    /// <summary>Where the room's playback is at <paramref name="nowMs"/>, in seconds.</summary>
    internal static double ExpectedS(PartyState state, long nowMs) =>
        state.Playing ? state.PositionS + (nowMs - state.AtMs) / 1000.0 : state.PositionS;

    private static bool Recent(long? sentMs, long nowMs, TimeSpan within) => sentMs is { } at && nowMs - at < within.TotalMilliseconds;

    private static bool RoomPlays(PartyState state) => state.Started && state.Playing;

    // What changed in the room since the last step.
    private void TakeRoom(PartyState state)
    {
        var before = _room;
        _room = state;
        if (before is null || state.SamePlayback(before))
            return;

        _drifts.Clear();
        if (state.FileId != before.FileId)
        {
            _given = null;
            _seekSentMs = null;
            _seeking = null;
            (_place, _evenThere) = (false, false);
            _endedJustNow = null;
            _end = null;
            return;
        }

        // Playing and pausing leave the room where it was at that moment. Anything else moved it.
        var moved = Math.Abs(state.PositionS - ExpectedS(before, state.AtMs)) > PartyRules.InStep.TotalSeconds;
        var pressedHere = _seeking is { Pressed: true } seeking && Math.Abs(state.PositionS - seeking.TargetS) <= PartyRules.InStep.TotalSeconds;
        if (moved && !pressedHere)
            GoToRoom();
    }

    private void TakeEnd(PartyState state, double nowS, double expectedS, long nowMs)
    {
        if (_endedJustNow is { } ending)
        {
            _endedJustNow = null;
            if (state.Ended || _pressing || (ending.DurationS ?? nowS) - expectedS <= PartyRules.EndMargin.TotalSeconds)
                _end = new End(nowS, nowMs);
            else
                GoToRoom(evenThere: true);
        }
        else if (_end is { } end)
        {
            // Playing on from further back, it isn't at the end any more.
            if (nowS < end.PositionS - PartyRules.PositionStep.TotalSeconds)
                _end = null;
            else if (!state.Ended && nowMs - end.AtMs >= PartyRules.EndConfirmAfter.TotalMilliseconds)
                GoToRoom(evenThere: true);
        }
    }

    // The room's answer to what was pressed. A seek it took leaves the player on its way. One it refused, or that another
    // member's overtook, is undone.
    private void TakeAnswer(PartyState state, double expectedS, long nowMs)
    {
        if (!_settled)
            return;

        _settled = false;
        if (_seeking is not { Pressed: true } seeking)
            return;

        // A room that took it stands where it was pressed, or has played on from there since.
        var ranS = expectedS - seeking.TargetS;
        var marginS = PartyRules.InStep.TotalSeconds;
        if (ranS < -marginS || ranS > (nowMs - seeking.SentMs) / 1000.0 + marginS)
            GoToRoom();
    }

    private void GoToRoom(bool evenThere = false)
    {
        _place = true;
        _evenThere |= evenThere;
        _seeking = null;
        _end = null;
    }

    private MemberState Report(PartyState state, PlayerSnapshot now, PlayerFeed feed, long nowMs)
    {
        // A seek that takes its time is waiting for data too.
        var slowSeek = !_pressing && _seeking is { } seeking && !Recent(seeking.SentMs, nowMs, PartyRules.ExactStallAfter);
        var shortOfData = RoomPlays(state) && now.Playing && (feed.Buffering || slowSeek);
        _bufferingSinceMs = shortOfData ? _bufferingSinceMs ?? nowMs : null;
        if (_end is not null)
            return MemberState.Ended;
        if (shortOfData)
        {
            _refill = new Refill(feed.AheadS, nowMs);
            return MemberState.Buffering;
        }

        if (Refills(state, feed, nowMs))
            return MemberState.Buffering;
        return state.Started && now.Playing ? MemberState.Playing : MemberState.Ready;
    }

    // The room that waits for this member plays on as soon as it says it is ready, so it reads some way ahead first. A
    // player that reads no further has all there is to read.
    private bool Refills(PartyState state, PlayerFeed feed, long nowMs)
    {
        if (state.WaitingFor is null || feed.AheadS >= PartyRules.ReadyAhead.TotalSeconds)
            _refill = null;
        else if (_refill is { } before && feed.AheadS > before.AheadS + ReadsAheadS)
            _refill = new Refill(feed.AheadS, nowMs);
        else if (!Recent(_refill?.AtMs, nowMs, PartyRules.StallAfter))
            _refill = null;
        return _refill is not null;
    }

    private void Look(double driftS, long nowMs)
    {
        if (_drifts.Count > 0 && nowMs - _lookedAtMs < LookGapMs)
            return;

        if (_drifts.Count == Looks)
            _drifts.Dequeue();
        _drifts.Enqueue(driftS);
        _lookedAtMs = nowMs;
    }

    // How fast to play now, going by the looks since the player last had to be left to itself.
    private double Nudge()
    {
        if (_drifts.Count == 0)
            return 1;
        if (_drifts.Count < Looks)
            return _nudge;

        var driftS = _drifts.Order().ElementAt(Looks / 2);
        var offS = Math.Abs(driftS);
        var past = driftS < 0 ? _nudge < 1 : _nudge > 1;
        if (past || offS > PartyRules.OwnDriftLimit.TotalSeconds || offS <= (_nudge == 1 ? PartyRules.InStep : PartyRules.NudgeUntil).TotalSeconds)
            return 1;

        // One that is on keeps its speed, or gains: changing it as the gap closes would only be heard.
        var by = Math.Max(Math.Round(Math.Clamp(offS / NudgeClosesInS, LeastNudge, MostNudge), 3), Math.Abs(_nudge - 1));
        return driftS < 0 ? 1 + by : 1 - by;
    }

    private void NudgeBy(double factor, List<PartyAction> actions)
    {
        if (factor == _nudge)
            return;

        _nudge = factor;
        actions.Add(new PartyAction.Nudge(factor));
    }

    private bool NeedsSeek(double driftS, long nowMs)
    {
        if (_place)
        {
            // A stream that keeps breaking ends again as soon as it is seeked.
            if (_evenThere && Recent(_seekSentMs, nowMs, PartyRules.SeekGap))
                return false;

            var evenThere = _evenThere;
            (_place, _evenThere) = (false, false);
            return evenThere || driftS > PartyRules.InStep.TotalSeconds;
        }

        // A player short of data is the room's to wait for: a seek would start its wait over. Once the wait outlasts
        // StallAfter and one status more, a room that still plays goes on without this member, and the player is seeked
        // to it.
        var waitedFor = Recent(_bufferingSinceMs, nowMs, PartyRules.StallAfter + PartyRules.StatusEvery);
        return driftS > PartyRules.OwnDriftLimit.TotalSeconds && _seeking is null && !waitedFor
            && !Recent(_seekSentMs, nowMs, PartyRules.SeekGap);
    }

    // A playing room runs on while the player seeks, so it is met where it will be by then.
    private PartyAction.Seek SeekTo(PartyState state, double expectedS, long nowMs)
    {
        var targetS = Math.Max(0, expectedS + (RoomPlays(state) ? _seekDelayS : 0));
        _seekSentMs = nowMs;
        _seeking = new Seeking(targetS, nowMs, Pressed: false);
        return new PartyAction.Seek(targetS);
    }

    /// <summary>
    /// The seek under way, until the player is there and, in a playing room, plays on from there, or the seek is
    /// <see cref="PartyRules.SeekGap"/> old. The time that took, less what has played since, is what the next one leads by.
    /// </summary>
    private Seeking? Watch(PartyState state, PlayerSnapshot now, PlayerFeed feed, double nowS, long nowMs)
    {
        if (_seeking is not { } seeking || !Recent(seeking.SentMs, nowMs, PartyRules.SeekGap))
            return null;

        var ranS = nowS - seeking.TargetS;
        if (!RoomPlays(state) || !now.Playing)
            return Math.Abs(ranS) <= PartyRules.PositionStep.TotalSeconds ? null : seeking;

        var elapsedS = (nowMs - seeking.SentMs) / 1000.0;
        if (feed.Buffering || ranS <= 0 || ranS > elapsedS)
            return seeking;

        // Only in a room that has played on ever since the seek does this tell how long the seek took.
        if (state.AtMs - seeking.SentMs <= PartyRules.InStep.TotalMilliseconds)
            _seekDelayS = Math.Clamp(elapsedS - ranS, 0, PartyRules.SeekGap.TotalSeconds);
        return null;
    }

    private readonly record struct Given(bool Playing, long AtMs);

    /// <param name="Pressed">A person asked for it, here.</param>
    private readonly record struct Seeking(double TargetS, long SentMs, bool Pressed);

    /// <summary>The most the player had read ahead, and since when.</summary>
    private readonly record struct Refill(double AheadS, long AtMs);

    private readonly record struct Ending(double? DurationS);

    /// <summary>Where the player stands at the end of the file, and since when.</summary>
    private readonly record struct End(double PositionS, long AtMs);
}
