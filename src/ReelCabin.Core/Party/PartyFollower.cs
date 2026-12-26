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
/// </remarks>
public sealed class PartyFollower
{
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

    // The first step of the player's present wait for data.
    private long? _bufferingSinceMs;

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
            Reported = _end is null ? MemberState.Loading : MemberState.Ended;
            return [];
        }

        var nowS = now.Position.TotalSeconds;
        var expectedS = ExpectedS(state, nowMs);
        TakeEnd(state, nowS, expectedS, nowMs);
        TakeAnswer(state, expectedS, nowMs);
        Reported = Report(state, now, feed);
        _bufferingSinceMs = Reported == MemberState.Buffering ? _bufferingSinceMs ?? nowMs : null;
        if (_pressing || state.Ended || _end is not null)
            return [];

        var actions = new List<PartyAction>();
        _seeking = Watch(state, now, feed, nowS, nowMs);
        if (NeedsSeek(state, Math.Abs(nowS - expectedS), nowMs))
            actions.Add(SeekTo(state, expectedS, nowMs));

        var playing = RoomPlays(state);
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

    private MemberState Report(PartyState state, PlayerSnapshot now, PlayerFeed feed)
    {
        if (_end is not null)
            return MemberState.Ended;
        if (!state.Started || !now.Playing)
            return MemberState.Ready;
        return RoomPlays(state) && feed.Buffering ? MemberState.Buffering : MemberState.Playing;
    }

    private bool NeedsSeek(PartyState state, double driftS, long nowMs)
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
        var waitedFor = Reported == MemberState.Buffering
            && Recent(_bufferingSinceMs, nowMs, PartyRules.StallAfter + PartyRules.StatusEvery);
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

    private readonly record struct Ending(double? DurationS);

    /// <summary>Where the player stands at the end of the file, and since when.</summary>
    private readonly record struct End(double PositionS, long AtMs);
}
