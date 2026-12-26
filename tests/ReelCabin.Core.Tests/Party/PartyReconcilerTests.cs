using ReelCabin.Core.Party;
using ReelCabin.Core.Players;

namespace ReelCabin.Core.Tests.Party;

public sealed class PartyReconcilerTests
{
    private const long T0 = 1_800_000_000_000;
    private const int HostId = 0;
    private const int GuestId = 7;
    private const long Seq = 42;
    private const string HostOnlyNotice = "Only the host can control playback";

    private static readonly long Tick = Ms(PartyRules.TickEvery);

    private static long Ms(TimeSpan span) => (long)span.TotalMilliseconds;

    /// <summary>The room as one member sees it: by default started and playing from 100 s at T0, seen by the host.</summary>
    private static PartyState Room(
        bool started = true, bool playing = true, double positionS = 100, long atMs = T0, int you = HostId,
        PartyControl control = PartyControl.Anyone, string? waitingFor = null, bool ended = false, int fileId = 10, long seq = Seq) =>
        new("r1", fileId, 20, "The Film", control, started, playing, positionS, atMs, seq, waitingFor, ended,
            [new PartyMember(HostId, "Sam", MemberState.Playing, IsHost: true), new PartyMember(GuestId, "Anna", MemberState.Playing, IsHost: false)],
            you, atMs);

    private static PlayerSnapshot Player(bool playing, double positionS) => new(playing, TimeSpan.FromSeconds(positionS));

    private static void Is(IReadOnlyList<PartyAction> actual, params PartyAction[] expected) => Assert.Equal(expected, actual);

    private static PartyAction.Send Sent(PartyCommandKind kind, double? positionS = null) => new(new PartyCommand(kind, positionS, Seq));

    [Fact]
    public void Follows_PlayPauseAndDrift()
    {
        Is(new PartyReconciler().Step(Room(), Player(false, 100), T0), new PartyAction.Play());
        Is(new PartyReconciler().Step(Room(playing: false), Player(true, 100), T0), new PartyAction.Pause());

        // Ten seconds on the room is at 110.
        Is(new PartyReconciler().Step(Room(), Player(true, 105), T0 + 10_000), new PartyAction.Seek(110));
        Is(new PartyReconciler().Step(Room(), Player(false, 105), T0 + 10_000), new PartyAction.Seek(110), new PartyAction.Play());
    }

    [Fact]
    public void Drift_Under2s_IsLeftAlone()
    {
        Is(new PartyReconciler().Step(Room(), Player(true, 108.1), T0 + 10_000));
        Is(new PartyReconciler().Step(Room(), Player(true, 111.9), T0 + 10_000));
        Is(new PartyReconciler().Step(Room(playing: false), Player(false, 98.1), T0 + 10_000));
    }

    [Fact]
    public void Seeks_AtMostOncePer5s()
    {
        var reconciler = new PartyReconciler();
        var seeks = new List<long>();

        // The player never takes the seek and runs on 20 s behind the room.
        for (var t = 0L; t <= 12_000; t += Tick)
        {
            var actions = reconciler.Step(Room(), Player(true, 80 + t / 1000.0), T0 + t);
            if (actions.Any(a => a is PartyAction.Seek)) seeks.Add(t);
            Assert.DoesNotContain(actions, a => a is PartyAction.Send);
        }

        Assert.Equal([0L, 5_000L, 10_000L], seeks);
    }

    [Fact]
    public void FrozenAfterItsOwnSeek_IsNotSeekedAgain_UntilItMoves()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 50), T0), new PartyAction.Seek(100));

        // The seek lands and the player sits on it, as MPC-HC can on a stream, for longer than SeekGap.
        for (var t = Tick; t <= 7_000; t += Tick)
            Is(reconciler.Step(Room(), Player(true, 100), T0 + t));

        // Once it moves on, it is judged again: it sat 6 s, so the next seek aims SeekGap (the most it leads by) ahead.
        Is(reconciler.Step(Room(), Player(true, 101.5), T0 + 7_500), new PartyAction.Seek(112.5));
    }

    [Fact]
    public void FrozenAfterASeek_LongerThanDriftLimit_ConvergesOnTheSecondSeek()
    {
        var reconciler = new PartyReconciler();
        var player = new FreezingPlayer(TimeSpan.FromSeconds(3), positionS: 0, T0);
        var seeks = new List<(long AtMs, double PositionS)>();

        for (var t = 0L; t <= 40_000; t += Tick)
        {
            foreach (var action in reconciler.Step(Room(), player.Snapshot(T0 + t), T0 + t))
            {
                var seek = Assert.IsType<PartyAction.Seek>(action);
                seeks.Add((t, seek.PositionS));
                player.SeekTo(seek.PositionS, T0 + t);
            }

            if (seeks.Count == 2 && t >= seeks[1].AtMs + 3_000)
                Assert.InRange(Math.Abs(player.PositionAt(T0 + t) - (100 + t / 1000.0)), 0, PartyRules.DriftLimit.TotalSeconds);
        }

        // The first seek measures the 3 s the player sits. The second aims 3 s ahead, where the room is when it moves.
        Assert.Equal([(0L, 100.0), (5_000L, 108.0)], seeks);
    }

    [Fact]
    public void SeekDelay_IsNotAddedWhileTheRoomIsPaused()
    {
        var reconciler = new PartyReconciler();
        var player = new FreezingPlayer(TimeSpan.FromSeconds(3), positionS: 0, T0);
        Is(reconciler.Step(Room(), player.Snapshot(T0), T0), new PartyAction.Seek(100));
        player.SeekTo(100, T0);
        for (var t = Tick; t <= 4_500; t += Tick)
            Is(reconciler.Step(Room(), player.Snapshot(T0 + t), T0 + t));

        // 3 s measured. The room pauses at 300 s: a paused room doesn't run on while the player sits.
        var paused = Room(playing: false, positionS: 300, atMs: T0 + 4_500, seq: Seq + 1);
        Is(reconciler.Step(paused, player.Snapshot(T0 + 5_000), T0 + 5_000), new PartyAction.Seek(300), new PartyAction.Pause());
    }

    [Fact]
    public void SeekDelay_IsCappedAtSeekGap()
    {
        var reconciler = new PartyReconciler();
        var player = new FreezingPlayer(TimeSpan.FromSeconds(8), positionS: 0, T0);
        Is(reconciler.Step(Room(), player.Snapshot(T0), T0), new PartyAction.Seek(100));
        player.SeekTo(100, T0);
        for (var t = Tick; t <= 9_000; t += Tick)
            Is(reconciler.Step(Room(), player.Snapshot(T0 + t), T0 + t));

        // It sat 8 s. The room is at 109.5 and the seek leads by SeekGap, not 8 s.
        Is(reconciler.Step(Room(), player.Snapshot(T0 + 9_500), T0 + 9_500), new PartyAction.Seek(114.5));
    }

    // A pause while the player sits on the app's seek drops that measurement: the time paused is not the player's delay.
    [Fact]
    public void PauseWhileFrozen_MeasuresNoSeekDelay()
    {
        var room = Room(you: GuestId, control: PartyControl.HostOnly);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(true, 50), T0), new PartyAction.Seek(100));
        for (var t = Tick; t <= 2_500; t += Tick)
            Is(reconciler.Step(room, Player(true, 100), T0 + t));

        // The guest pauses, which is undone a step later. The player runs on from 100 s once it plays.
        Is(reconciler.Step(room, Player(false, 100), T0 + 3_000));
        Is(reconciler.Step(room, Player(false, 100), T0 + 3_500), new PartyAction.Play(), new PartyAction.Notice(HostOnlyNotice));
        for (var t = 4_000L; t < 5_000; t += Tick)
            Is(reconciler.Step(room, Player(true, 100 + (t - 4_000) / 1000.0), T0 + t));

        Is(reconciler.Step(room, Player(true, 101), T0 + 5_000), new PartyAction.Seek(105));
    }

    [Fact]
    public void SeekShownLate_KeepsTheGuard_AndMeasuresTheDelay()
    {
        // Two ticks on the old position, then the target from 1.5 s, sitting there 3 s before it runs on.
        var reconciler = new PartyReconciler();
        var player = new FreezingPlayer(TimeSpan.FromSeconds(4.5), positionS: 0, T0, showAfter: TimeSpan.FromSeconds(1.5));
        var seeks = new List<(long AtMs, double PositionS)>();

        for (var t = 0L; t <= 40_000; t += Tick)
        {
            foreach (var action in reconciler.Step(Room(), player.Snapshot(T0 + t), T0 + t))
            {
                var seek = Assert.IsType<PartyAction.Seek>(action);
                seeks.Add((t, seek.PositionS));
                player.SeekTo(seek.PositionS, T0 + t);
            }
        }

        // 4.5 s measured from the first seek. The second leads by it and lands in step, so there is no third.
        Assert.Equal([(0L, 100.0), (6_000L, 110.5)], seeks);
        Assert.InRange(Math.Abs(player.PositionAt(T0 + 40_000) - 140), 0, PartyRules.DriftLimit.TotalSeconds);
    }

    [Fact]
    public void SeekShownAfterEchoWindow_IsNotSentAsAPersonsSeek()
    {
        var reconciler = new PartyReconciler();
        var player = new FreezingPlayer(TimeSpan.FromSeconds(2), positionS: 50, T0, showAfter: TimeSpan.FromSeconds(2));
        Is(reconciler.Step(Room(), player.Snapshot(T0), T0), new PartyAction.Seek(100));
        player.SeekTo(100, T0);

        for (var t = Tick; t <= 10_000; t += Tick)
            Assert.DoesNotContain(reconciler.Step(Room(), player.Snapshot(T0 + t), T0 + t), a => a is PartyAction.Send);
    }

    [Fact]
    public void SeekNeverShown_IsRetriedAfterSeekGap()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 50), T0), new PartyAction.Seek(100));

        // The player plays on from its old position and never shows the seek.
        for (var t = Tick; t < 5_000; t += Tick)
            Is(reconciler.Step(Room(), Player(true, 50 + t / 1000.0), T0 + t));

        Is(reconciler.Step(Room(), Player(true, 55), T0 + 5_000), new PartyAction.Seek(105));
    }

    // A player 2.5 s behind that never shows the seek runs through its target on its own: that is no landing, so no
    // delay is measured from it and the retry aims at the room.
    [Fact]
    public void RunningThroughTheTarget_IsNotALanding()
    {
        var reconciler = new PartyReconciler();
        var seeks = new List<(long AtMs, double PositionS)>();

        for (var t = 0L; t <= 5_000; t += Tick)
        {
            foreach (var action in reconciler.Step(Room(), Player(true, 97.5 + t / 1000.0), T0 + t))
                seeks.Add((t, Assert.IsType<PartyAction.Seek>(action).PositionS));
        }

        Assert.Equal([(0L, 100.0), (5_000L, 105.0)], seeks);
    }

    [Fact]
    public void PersonSeekElsewhere_WhileAGuardIsPending_IsStillSent()
    {
        var reconciler = new PartyReconciler();
        var player = new FreezingPlayer(TimeSpan.FromSeconds(4), positionS: 50, T0, showAfter: TimeSpan.FromSeconds(4));
        Is(reconciler.Step(Room(), player.Snapshot(T0), T0), new PartyAction.Seek(100));
        player.SeekTo(100, T0);
        for (var t = Tick; t <= 1_500; t += Tick)
            Is(reconciler.Step(Room(), player.Snapshot(T0 + t), T0 + t));

        // Past EchoWindow and before the seek shows, the person seeks to 640.
        Is(reconciler.Step(Room(), Player(true, 640), T0 + 2_000), Sent(PartyCommandKind.Seek, 640));
    }

    [Fact]
    public void OwnEcho_IsNotACommand()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(playing: false), Player(true, 100), T0), new PartyAction.Pause());
        Is(reconciler.Step(Room(playing: false), Player(false, 100.3), T0 + Tick));

        // Someone else seeks the paused room. The player follows and lands there.
        var moved = Room(playing: false, positionS: 300, atMs: T0 + Tick, seq: Seq + 1);
        Is(reconciler.Step(moved, Player(false, 100.3), T0 + 2 * Tick), new PartyAction.Seek(300));
        Is(reconciler.Step(moved, Player(false, 300), T0 + 3 * Tick));

        // Someone else plays it.
        var playing = Room(positionS: 300, atMs: T0 + 3 * Tick, seq: Seq + 2);
        Is(reconciler.Step(playing, Player(false, 300), T0 + 4 * Tick), new PartyAction.Play());
        Is(reconciler.Step(playing, Player(true, 300.2), T0 + 5 * Tick));
    }

    [Fact]
    public void PersonPause_SendsACommand_WithTheSeq()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 100), T0));

        // A pause waits a step, in case the player only reached the end of the file.
        Is(reconciler.Step(Room(), Player(false, 100.4), T0 + Tick));
        Is(reconciler.Step(Room(), Player(false, 100.4), T0 + 2 * Tick), Sent(PartyCommandKind.Pause));
    }

    // A change to the room takes a look of its own, which may come right after the one that saw the player pause. At the
    // end of a file the player says it ended only a moment later, so that look must not settle what the pause was.
    [Fact]
    public void PersonPause_WaitsATick_HoweverSoonTheNextLookComes()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 100), T0));
        Is(reconciler.Step(Room(), Player(false, 100.5), T0 + Tick));
        Is(reconciler.Step(Room(), Player(false, 100.5), T0 + Tick + 20));

        Is(reconciler.Step(Room(), Player(false, 100.5), T0 + 2 * Tick), Sent(PartyCommandKind.Pause));
    }

    [Fact]
    public void PauseBetweenTwoLooks_AfterThisAppsPlay_SendsACommand()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(false, 100), T0), new PartyAction.Play());

        // The player took the Play and a hand paused it again before the next look: paused at both.
        reconciler.PlayerShowed(playing: true);
        Is(reconciler.Step(Room(), Player(false, 100.3), T0 + Tick));
        Is(reconciler.Step(Room(), Player(false, 100.3), T0 + 2 * Tick), Sent(PartyCommandKind.Pause));

        // The room pauses on that, and the player is where the room is.
        Is(reconciler.Step(Room(playing: false, positionS: 100.3, atMs: T0 + 2 * Tick, seq: Seq + 1), Player(false, 100.3), T0 + 3 * Tick));
    }

    [Fact]
    public void PlayThatDidNotTake_IsSentAgain()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(false, 100), T0), new PartyAction.Play());

        // The player never said it plays, so nobody paused it.
        Is(reconciler.Step(Room(), Player(false, 100), T0 + Tick));
        Is(reconciler.Step(Room(), Player(false, 100), T0 + Ms(PartyRules.EchoWindow)), new PartyAction.Play());
    }

    [Fact]
    public void PlayBetweenTwoLooks_AfterThisAppsPause_SendsACommand()
    {
        var room = Room(playing: false);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(true, 100), T0), new PartyAction.Pause());

        reconciler.PlayerShowed(playing: false);
        Is(reconciler.Step(room, Player(true, 100.2), T0 + Tick), Sent(PartyCommandKind.Play));
    }

    [Fact]
    public void PauseBetweenTwoLooks_ByAGuestUnderHostOnly_IsUndone_WithTheNotice()
    {
        var room = Room(you: GuestId, control: PartyControl.HostOnly);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(false, 100), T0), new PartyAction.Play());

        reconciler.PlayerShowed(playing: true);
        Is(reconciler.Step(room, Player(false, 100.3), T0 + Tick));
        Is(reconciler.Step(room, Player(false, 100.3), T0 + 2 * Tick), new PartyAction.Play(), new PartyAction.Notice(HostOnlyNotice));
    }

    [Fact]
    public void PlayedBetweenTwoLooks_BackWhereTheRoomIs_IsNobodysMove()
    {
        // Before Start the room holds the player paused. One that cannot open paused plays for a moment first.
        var room = Room(started: false, playing: false);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(false, 100), T0));

        reconciler.PlayerShowed(playing: true);
        reconciler.PlayerShowed(playing: false);
        Is(reconciler.Step(room, Player(false, 100.2), T0 + Tick));
        Is(reconciler.Step(room, Player(false, 100.2), T0 + 2 * Tick));
    }

    [Fact]
    public void WhatThePlayerShowed_IsForgottenOnceALookHasSeenIt()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(false, 100), T0), new PartyAction.Play());

        // Seen playing at the next look, so that showing is used up.
        reconciler.PlayerShowed(playing: true);
        Is(reconciler.Step(Room(), Player(true, 100.3), T0 + Tick));

        // Someone else pauses the room. The player follows, and that is this app's own pause.
        var paused = Room(playing: false, positionS: 100.8, atMs: T0 + 2 * Tick, seq: Seq + 1);
        Is(reconciler.Step(paused, Player(true, 100.8), T0 + 2 * Tick), new PartyAction.Pause());
        Is(reconciler.Step(paused, Player(false, 100.9), T0 + 3 * Tick));
        Is(reconciler.Step(paused, Player(false, 100.9), T0 + 4 * Tick));
    }

    [Fact]
    public void PersonSeek_SendsTheirPosition()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 100), T0));

        Is(reconciler.Step(Room(), Player(true, 640), T0 + Tick), Sent(PartyCommandKind.Seek, 640));
    }

    // Two at once go one per step, so each is sent with the Seq the other left: the seek first, then the pause.
    [Fact]
    public void PersonSeekAndPause_InOneStep_AreSentOneAfterTheOther()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 100), T0));

        Is(reconciler.Step(Room(), Player(false, 640), T0 + Tick));
        Is(reconciler.Step(Room(), Player(false, 640), T0 + 2 * Tick), Sent(PartyCommandKind.Seek, 640));
        var seeked = Room(positionS: 640, atMs: T0 + 2 * Tick, seq: Seq + 1);
        Is(reconciler.Step(seeked, Player(false, 640), T0 + 3 * Tick), new PartyAction.Send(new PartyCommand(PartyCommandKind.Pause, null, Seq + 1)));
        var paused = Room(playing: false, positionS: 640.5, atMs: T0 + 3 * Tick, seq: Seq + 2);
        Is(reconciler.Step(paused, Player(false, 640), T0 + 4 * Tick));
    }

    [Fact]
    public void GuestUnderHostOnly_IsUndone_WithTheNotice()
    {
        var room = Room(you: GuestId, control: PartyControl.HostOnly);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(true, 100), T0));

        Is(reconciler.Step(room, Player(false, 100.5), T0 + Tick));
        Is(reconciler.Step(room, Player(false, 100.5), T0 + 2 * Tick), new PartyAction.Play(), new PartyAction.Notice(HostOnlyNotice));
        Is(reconciler.Step(room, Player(true, 101), T0 + 3 * Tick));
        Is(reconciler.Step(room, Player(true, 400), T0 + 4 * Tick), new PartyAction.Seek(102), new PartyAction.Notice(HostOnlyNotice));
    }

    [Fact]
    public void HostUnderHostOnly_IsSent()
    {
        var room = Room(control: PartyControl.HostOnly);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(true, 100), T0));

        Is(reconciler.Step(room, Player(false, 100.5), T0 + Tick));
        Is(reconciler.Step(room, Player(false, 100.5), T0 + 2 * Tick), Sent(PartyCommandKind.Pause));
    }

    [Fact]
    public void BeforeStart_HoldsThePlayerPaused()
    {
        var room = Room(started: false, playing: false, positionS: 600);
        var reconciler = new PartyReconciler();

        Is(reconciler.Step(room, Player(true, 600), T0), new PartyAction.Pause());
        Assert.Equal(MemberState.Ready, reconciler.Reported);
        Is(reconciler.Step(room, Player(false, 600.3), T0 + Tick));

        // Play pressed in the player before Start is undone, and the room hears nothing of it.
        Is(reconciler.Step(room, Player(true, 600.3), T0 + 2 * Tick), new PartyAction.Pause());
        Assert.Equal(MemberState.Ready, reconciler.Reported);
    }

    [Fact]
    public void Hold_PausesThePlayer_AndIsNotSentAsACommand()
    {
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(Room(), Player(true, 100), T0));

        // Anna stalls: the room stops where it was expected to be.
        var hold = Room(playing: false, positionS: 101, atMs: T0 + 2 * Tick, waitingFor: "Anna", seq: Seq + 1);
        Is(reconciler.Step(hold, Player(true, 101), T0 + 2 * Tick), new PartyAction.Pause());
        Is(reconciler.Step(hold, Player(false, 101.3), T0 + 3 * Tick));
        Is(reconciler.Step(hold, Player(false, 101.3), T0 + 4 * Tick));
    }

    // The room holds ahead of the one who stalled. Seeking there is how they catch up.
    [Fact]
    public void Hold_SeeksTheStalledPlayerToWhereTheRoomStopped()
    {
        var hold = Room(playing: false, positionS: 101, atMs: T0, waitingFor: "Anna", you: GuestId);

        Is(new PartyReconciler().Step(hold, Player(true, 98), T0), new PartyAction.Seek(101), new PartyAction.Pause());
    }

    [Fact]
    public void WholeSecondPositions_NeverLookLikeASeek()
    {
        var room = Room(positionS: 100.4);
        var reconciler = new PartyReconciler();

        // A late joiner far behind is seeked. VLC takes it 300 ms later and from then on drops the fraction.
        Is(reconciler.Step(room, Player(true, 70), T0), new PartyAction.Seek(100.4));
        for (var t = Tick; t <= 20_000; t += Tick)
        {
            Is(reconciler.Step(room, Player(true, Math.Floor(100.4 + (t - 300) / 1000.0)), T0 + t));
            Assert.Equal(MemberState.Playing, reconciler.Reported);
        }
    }

    [Fact]
    public void StalledPlayer_ReportsBuffering()
    {
        var reconciler = new PartyReconciler();

        reconciler.Step(Room(), Player(true, 100), T0);
        Assert.Equal(MemberState.Playing, reconciler.Reported);
        reconciler.Step(Room(), Player(true, 100.2), T0 + Tick);
        Assert.Equal(MemberState.Playing, reconciler.Reported);
        reconciler.Step(Room(), Player(true, 100.3), T0 + 2 * Tick);
        Assert.Equal(MemberState.Buffering, reconciler.Reported);

        reconciler.Step(Room(), Player(true, 100.9), T0 + 3 * Tick);
        Assert.Equal(MemberState.Playing, reconciler.Reported);
    }

    // The room waits for a player that stalls. A seek would only start its buffering over.
    [Fact]
    public void StalledPlayer_IsNotDriftSeeked_BeforeTheHold()
    {
        var reconciler = new PartyReconciler();

        for (var t = 0L; t <= Ms(PartyRules.StallAfter) + 2_000; t += Tick)
            Is(reconciler.Step(Room(), Player(true, 100), T0 + t));

        Assert.Equal(MemberState.Buffering, reconciler.Reported);
    }

    // A room still playing well after a member started buffering held for them already, or plays on without them.
    [Fact]
    public void StalledPlayer_TheRoomPlayingOnWithoutIt_IsSeekedToTheRoom()
    {
        var reconciler = new PartyReconciler();
        long? bufferingFrom = null;
        long? seekedAt = null;

        for (var t = 0L; t <= 12_000 && seekedAt is null; t += Tick)
        {
            var actions = reconciler.Step(Room(), Player(true, 100), T0 + t);
            if (reconciler.Reported == MemberState.Buffering)
                bufferingFrom ??= t;
            if (actions.Any(a => a is PartyAction.Seek))
                seekedAt = t;
        }

        var wait = Ms(PartyRules.StallAfter + PartyRules.StatusEvery);
        Assert.NotNull(bufferingFrom);
        Assert.InRange(seekedAt!.Value - bufferingFrom.Value, wait, wait + Tick);
    }

    [Fact]
    public void PausedPlayer_InAStartedRoom_ReportsReady()
    {
        var reconciler = new PartyReconciler();

        reconciler.Step(Room(playing: false), Player(false, 100), T0);
        Assert.Equal(MemberState.Ready, reconciler.Reported);

        reconciler.Step(Room(playing: false), Player(false, 100), T0 + Tick);
        Assert.Equal(MemberState.Ready, reconciler.Reported);

        reconciler.Step(Room(atMs: T0 + Tick, seq: Seq + 1), Player(true, 100), T0 + 2 * Tick);
        Assert.Equal(MemberState.Playing, reconciler.Reported);
    }

    [Fact]
    public void NoSnapshot_IsLoading_AndTouchesNothing()
    {
        var reconciler = new PartyReconciler();

        Is(reconciler.Step(Room(), null, T0));
        Assert.Equal(MemberState.Loading, reconciler.Reported);
    }

    [Fact]
    public void EndedRoom_LeavesThePlayerAlone()
    {
        var ended = Room(playing: false, positionS: 5_000, ended: true);
        var reconciler = new PartyReconciler();

        Is(reconciler.Step(ended, Player(true, 5_200), T0));
        Is(reconciler.Step(ended, Player(false, 5_300), T0 + Tick));
    }

    [Fact]
    public void PlayerEnded_IsReported_UntilTheRoomMovesToAnotherFile()
    {
        var reconciler = new PartyReconciler();
        reconciler.Step(Room(), Player(true, 100), T0);

        reconciler.PlayerEnded();
        Is(reconciler.Step(Room(), Player(false, 100.5), T0 + Tick));
        Assert.Equal(MemberState.Ended, reconciler.Reported);

        reconciler.Step(Room(started: false, playing: false, positionS: 0, fileId: 11, seq: Seq + 1), Player(false, 0), T0 + 2 * Tick);
        Assert.Equal(MemberState.Ready, reconciler.Reported);
    }

    // MPC-HC shows paused at the end of the file a moment before the session hears that it ended.
    [Theory]
    [InlineData(PartyControl.Anyone)]
    [InlineData(PartyControl.HostOnly)]
    public void PlayerReachingTheEnd_IsNotAPersonsPause(PartyControl control)
    {
        var room = Room(positionS: 7_190, you: GuestId, control: control);
        var reconciler = new PartyReconciler();
        Is(reconciler.Step(room, Player(true, 7_190), T0));

        Is(reconciler.Step(room, Player(false, 7_190.5), T0 + Tick));
        reconciler.PlayerEnded();
        for (var t = 2 * Tick; t <= 10 * Tick; t += Tick)
            Is(reconciler.Step(room, Player(false, 7_190.5), T0 + t));

        Assert.Equal(MemberState.Ended, reconciler.Reported);
    }

    // A stream that drops mid-file can make the player say it ended. The room plays on, so that end was not one.
    [Fact]
    public void PlayerEnded_WhileTheRoomPlaysOn_IsBroughtBackIntoStep()
    {
        var reconciler = new PartyReconciler();
        reconciler.Step(Room(), Player(true, 100), T0);

        reconciler.PlayerEnded();
        var wait = Ms(PartyRules.EndConfirmAfter);
        for (var t = Tick; t < wait + Tick; t += Tick)
        {
            Is(reconciler.Step(Room(), Player(false, 100.5), T0 + t));
            Assert.Equal(MemberState.Ended, reconciler.Reported);
        }

        var late = wait + 2 * Tick;
        Is(reconciler.Step(Room(), Player(false, 100.5), T0 + late), new PartyAction.Seek(100 + late / 1000.0), new PartyAction.Play());
        Assert.Equal(MemberState.Ready, reconciler.Reported);
    }

    [Fact]
    public void PlayerEnded_WhileTheRoomPlaysOn_WithNoSnapshot_LoadsAgain()
    {
        var reconciler = new PartyReconciler();
        reconciler.Step(Room(), Player(true, 100), T0);

        reconciler.PlayerEnded();
        Is(reconciler.Step(Room(), null, T0 + Tick));
        Assert.Equal(MemberState.Ended, reconciler.Reported);

        Is(reconciler.Step(Room(), null, T0 + Tick + Ms(PartyRules.EndConfirmAfter)));
        Assert.Equal(MemberState.Loading, reconciler.Reported);
    }

    [Fact]
    public void PlayerEnded_TheRoomEndingToo_StaysEnded()
    {
        var reconciler = new PartyReconciler();
        reconciler.Step(Room(positionS: 7_190), Player(true, 7_190), T0);

        reconciler.PlayerEnded();
        Is(reconciler.Step(Room(positionS: 7_190), Player(false, 7_190.5), T0 + Tick));
        var ended = Room(playing: false, positionS: 7_191, ended: true);
        Is(reconciler.Step(ended, Player(false, 7_190.5), T0 + Tick + Ms(PartyRules.EndConfirmAfter) * 3));
        Assert.Equal(MemberState.Ended, reconciler.Reported);
    }

    // VLC says it stopped at the end, so it has no position to give.
    [Fact]
    public void PlayerEnded_WithNoSnapshot_ReportsEnded()
    {
        var reconciler = new PartyReconciler();
        reconciler.Step(Room(), Player(true, 100), T0);

        reconciler.PlayerEnded();
        Is(reconciler.Step(Room(), null, T0 + Tick));

        Assert.Equal(MemberState.Ended, reconciler.Reported);
    }

    [Fact]
    public void EndedThenPlayingAgain_ReportsPlaying()
    {
        var reconciler = new PartyReconciler();
        reconciler.Step(Room(), Player(true, 100), T0);

        reconciler.PlayerEnded();
        reconciler.Step(Room(), Player(true, 100.5), T0 + Tick);
        Assert.Equal(MemberState.Ended, reconciler.Reported);

        reconciler.Step(Room(), Player(true, 101), T0 + 2 * Tick);
        Assert.Equal(MemberState.Playing, reconciler.Reported);
    }

    /// <summary>
    /// Sam (host) and Anna each follow one room through a reconciler. Every message takes 200 ms each way and every player
    /// takes 300 ms to do what the app asks. Sam pauses. Anna seeks a second later. Sam plays. Sam seeks while it plays.
    /// Then both pause in the same tick. Nobody may end up fighting: the room takes one command per human action at most,
    /// and everything settles.
    /// </summary>
    [Fact]
    public void TwoClients_WithDelay_NeverLoop()
    {
        var room = new PartyRoom("r1", new PartyFile(10, 20, "The Film", 7_200), new PartySeat(HostId, 1, "Sam"), 100, T0);
        Assert.True(room.Join(new PartySeat(GuestId, 2, "Anna"), T0));
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0));
        var sim = new Simulation(room, T0);
        var sam = sim.Add(HostId);
        var anna = sim.Add(GuestId);

        sim.RunTo(T0 + 2_100);
        sam.Player.SetPlaying(false, sim.NowMs);
        sim.RunTo(T0 + 3_100);
        anna.Player.SeekTo(400, sim.NowMs);
        sim.RunTo(T0 + 8_100);
        sam.Player.SetPlaying(true, sim.NowMs);
        sim.RunTo(T0 + 11_100);
        sam.Player.SeekTo(900, sim.NowMs);
        sim.RunTo(T0 + 17_100);
        sam.Player.SetPlaying(false, sim.NowMs);
        anna.Player.SetPlaying(false, sim.NowMs);
        sim.RunTo(T0 + 33_000);

        var final = room.State(-1, sim.NowMs);
        Assert.InRange(final.PositionS, 900, 910);
        var expectedS = final.Playing ? final.PositionS + (sim.NowMs - final.AtMs) / 1000.0 : final.PositionS;
        foreach (var client in new[] { sam, anna })
        {
            Assert.Equal(final.Playing, client.Player.Playing);
            Assert.InRange(Math.Abs(client.Player.PositionAt(sim.NowMs) - expectedS), 0, PartyRules.DriftLimit.TotalSeconds);
            Assert.DoesNotContain(client.Actions, a => a.AtMs > T0 + 23_000);
        }

        Assert.InRange(sam.CommandsTaken, 1, 4);
        Assert.InRange(anna.CommandsTaken, 1, 2);
    }

    /// <summary>
    /// A playing player that runs on from each seek <paramref name="freeze"/> after it was asked. Until
    /// <paramref name="showAfter"/> has passed it still reports where it was running before the seek. From then on it
    /// reports the seek's target until it runs on.
    /// </summary>
    private sealed class FreezingPlayer(TimeSpan freeze, double positionS, long startMs, TimeSpan showAfter = default)
    {
        private (double PositionS, long RunsFromMs) _shown = (positionS, startMs);
        private (double PositionS, long RunsFromMs) _before = (positionS, startMs);
        private long _shownFromMs = startMs;

        public double PositionAt(long nowMs)
        {
            var (fromS, runsFromMs) = nowMs < _shownFromMs ? _before : _shown;
            return fromS + Math.Max(0, nowMs - runsFromMs) / 1000.0;
        }

        public PlayerSnapshot Snapshot(long nowMs) => new(true, TimeSpan.FromSeconds(PositionAt(nowMs)));

        public void SeekTo(double positionS, long nowMs)
        {
            _before = (PositionAt(nowMs), nowMs);
            _shown = (positionS, nowMs + Ms(freeze));
            _shownFromMs = nowMs + Ms(showAfter);
        }
    }

    /// <summary>A room on a server and its members' players, run on one simulated clock.</summary>
    private sealed class Simulation
    {
        private const long Latency = 200;
        private const long PlayerDelay = 300;

        private readonly PriorityQueue<Action, (long AtMs, long Order)> _events = new();
        private readonly List<Client> _clients = [];
        private readonly PartyRoom _room;
        private long _order;

        public Simulation(PartyRoom room, long startMs)
        {
            _room = room;
            NowMs = startMs;
            Every(Tick, () =>
            {
                if (_room.Tick(NowMs)) Broadcast();
            });
        }

        public long NowMs { get; private set; }

        public Client Add(int seatId)
        {
            var client = new Client(this, seatId, _room.State(seatId, NowMs), NowMs);
            _clients.Add(client);
            Every(Tick, client.Tick);
            return client;
        }

        public void RunTo(long endMs)
        {
            while (_events.TryPeek(out _, out var next) && next.AtMs <= endMs)
            {
                var act = _events.Dequeue();
                NowMs = next.AtMs;
                act();
            }

            NowMs = endMs;
        }

        public void At(long atMs, Action act) => _events.Enqueue(act, (atMs, _order++));

        /// <summary>A request from a client: it reaches the room after one latency and its reply comes back after another.</summary>
        public void Request(Client from, Func<PartyRoom, long, bool> act) => At(NowMs + Latency, () =>
        {
            var changed = act(_room, NowMs);
            var reply = _room.State(from.SeatId, NowMs);
            At(NowMs + Latency, () => from.Take(reply));
            if (changed) Broadcast();
        });

        // party-changed reaches each client after one latency, and each fetches the state.
        private void Broadcast()
        {
            foreach (var client in _clients)
                At(NowMs + Latency, () => Request(client, (_, _) => false));
        }

        private void Every(long periodMs, Action act)
        {
            void Run()
            {
                act();
                At(NowMs + periodMs, Run);
            }

            At(NowMs, Run);
        }

        public sealed class Client(Simulation sim, int seatId, PartyState state, long startMs)
        {
            private readonly PartyReconciler _reconciler = new();
            private PartyState _state = state;
            private MemberState? _reported;
            private long _reportedMs;

            public int SeatId => seatId;

            public SimPlayer Player { get; } = new(startMs);

            public List<(long AtMs, PartyAction Action)> Actions { get; } = [];

            public int CommandsTaken { get; private set; }

            public void Take(PartyState reply)
            {
                if (reply.Seq < _state.Seq) return;

                // As the session does: a change to the playback is followed at once, one to the members alone is not.
                var same = reply.SamePlayback(_state);
                _state = reply;
                if (!same) Tick();
            }

            public void Tick()
            {
                var now = sim.NowMs;
                var snapshot = Player.Snapshot(now);
                foreach (var action in _reconciler.Step(_state, snapshot, now))
                {
                    Actions.Add((now, action));
                    switch (action)
                    {
                        case PartyAction.Play:
                            sim.At(now + PlayerDelay, () => Player.SetPlaying(true, sim.NowMs));
                            break;
                        case PartyAction.Pause:
                            sim.At(now + PlayerDelay, () => Player.SetPlaying(false, sim.NowMs));
                            break;
                        case PartyAction.Seek seek:
                            sim.At(now + PlayerDelay, () => Player.SeekTo(seek.PositionS, sim.NowMs));
                            break;
                        case PartyAction.Send send:
                            sim.Request(this, (room, at) =>
                            {
                                CommandsTaken++;
                                var seq = room.Seq;
                                room.Command(seatId, send.Command, at);
                                return room.Seq != seq;
                            });
                            break;
                    }
                }

                var reported = _reconciler.Reported;
                if (reported == _reported && now - _reportedMs < Ms(PartyRules.StatusEvery)) return;

                _reported = reported;
                _reportedMs = now;
                var status = new PartyStatus(reported, snapshot.Position.TotalSeconds);
                sim.Request(this, (room, at) => room.Report(seatId, status, at));
            }
        }

        /// <summary>Sits where each seek put it for this long before it runs on, longer than DriftLimit, as MPC-HC can on a stream.</summary>
        public sealed class SimPlayer(long startMs)
        {
            private const long SeekFreeze = 2_500;

            private double _positionS = 100;
            private long _atMs = startMs;

            public bool Playing { get; private set; } = true;

            public double PositionAt(long nowMs) => Playing ? _positionS + Math.Max(0, nowMs - _atMs) / 1000.0 : _positionS;

            public PlayerSnapshot Snapshot(long nowMs) => new(Playing, TimeSpan.FromSeconds(PositionAt(nowMs)));

            public void SetPlaying(bool playing, long nowMs)
            {
                _positionS = PositionAt(nowMs);
                _atMs = nowMs;
                Playing = playing;
            }

            public void SeekTo(double positionS, long nowMs)
            {
                _positionS = positionS;
                _atMs = nowMs + SeekFreeze;
            }
        }
    }
}
