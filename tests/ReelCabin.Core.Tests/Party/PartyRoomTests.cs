using System.Text.Json;
using ReelCabin.Core.Party;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Party;

public sealed class PartyRoomTests
{
    private const long T0 = 1_800_000_000_000;
    private const int HostId = 0;
    private const int GuestId = 7;
    private const int KimId = 2;

    private static readonly PartySeat Host = new(HostId, 1, "Sam");
    private static readonly PartySeat Guest = new(GuestId, 2, "Anna");
    private static readonly PartySeat Kim = new(KimId, 3, "Kim");
    private static readonly PartyFile Film = new(10, 20, "The Film", 1800);

    private static long Ms(TimeSpan span) => (long)span.TotalMilliseconds;

    private static PartyRoom NewRoom(double startS = 100, PartyFile? file = null)
    {
        var room = new PartyRoom("r1", file ?? Film, Host, startS, T0);
        Assert.True(room.Join(Guest, T0));
        return room;
    }

    private static PartyRoom StartedRoom(double startS = 100, PartyFile? file = null)
    {
        var room = NewRoom(startS, file);
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0));
        return room;
    }

    private static PartyRoom StartedRoomWithKim()
    {
        var room = NewRoom();
        Assert.True(room.Join(Kim, T0));
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0));
        return room;
    }

    [Fact]
    public void Details_RetainFiftyEntries_AndKeepReportsOffThePlaybackSequence()
    {
        var room = StartedRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Playing, 101), T0 + 1000);
        var seq = room.Seq;
        var before = room.Details(HostId, null);

        Assert.False(room.Report(GuestId, new PartyStatus(MemberState.Playing, 101.5), T0 + 2000));
        Assert.Equal(seq, room.Seq);
        var details = room.Details(HostId, before.ActivityVersion);
        Assert.Null(details.Activity);
        var sample = Assert.Single(details.MemberStats, member => member.Id == GuestId);
        Assert.Equal(-0.5, sample.DriftS);

        for (var i = 0; i < 70; i++)
        {
            var kind = i % 2 == 0 ? PartyCommandKind.Pause : PartyCommandKind.Play;
            Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(kind, null, room.Seq), T0 + 3000 + i));
        }

        var activity = room.Details(HostId, details.ActivityVersion).Activity;
        Assert.NotNull(activity);
        Assert.Equal(50, activity.Count);
        Assert.Equal("Sam resumed playback", activity[0].Text);
    }

    // From fromMs up to toMs: every member reports each StatusEvery (those listed buffering, the rest ready) and the
    // room ticks each TickEvery.
    private static void Run(PartyRoom room, long fromMs, long toMs, params int[] buffering)
    {
        for (var t = fromMs; t < toMs; t += Ms(PartyRules.TickEvery))
        {
            if ((t - fromMs) % Ms(PartyRules.StatusEvery) == 0)
            {
                foreach (var seat in room.Seats)
                    room.Report(seat.Id, new PartyStatus(buffering.Contains(seat.Id) ? MemberState.Buffering : MemberState.Ready, 100), t);
            }

            room.Tick(t);
        }
    }

    // From fromMs through toMs: every member reports each StatusEvery where the room is, playing while it plays and ready
    // while it doesn't, and the room ticks each TickEvery.
    private static void InStep(PartyRoom room, long fromMs, long toMs)
    {
        for (var t = fromMs; t <= toMs; t += Ms(PartyRules.TickEvery))
        {
            if ((t - fromMs) % Ms(PartyRules.StatusEvery) == 0)
            {
                var state = Look(room, t);
                foreach (var seat in room.Seats)
                    room.Report(seat.Id, new PartyStatus(state.Playing ? MemberState.Playing : MemberState.Ready, Expected(state)), t);
            }

            room.Tick(t);
        }
    }

    // Anna reports buffering where the room is at atMs, and the host reports in step. The room ticks StallAfter later.
    private static void StallGuest(PartyRoom room, long atMs)
    {
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, Expected(Look(room, atMs))), atMs);
        var heldAtMs = atMs + Ms(PartyRules.StallAfter);
        room.Report(HostId, new PartyStatus(MemberState.Playing, Expected(Look(room, heldAtMs))), heldAtMs);
        room.Tick(heldAtMs);
    }

    // Anna, held for, sits ready on the frozen position from heldAtMs + 1 s. The hold ends StallAfter after that.
    private static long CatchUp(PartyRoom room, long heldAtMs)
    {
        room.Report(GuestId, new PartyStatus(MemberState.Ready, Look(room, heldAtMs).PositionS), heldAtMs + 1_000);
        var resumedAtMs = heldAtMs + 1_000 + Ms(PartyRules.StallAfter);
        Assert.True(room.Tick(resumedAtMs));
        Assert.Null(Look(room, resumedAtMs).WaitingFor);
        return resumedAtMs;
    }

    private static CommandOutcome Send(PartyRoom room, int seatId, PartyCommandKind kind, long nowMs, double? positionS = null) =>
        room.Command(seatId, new PartyCommand(kind, positionS, room.Seq), nowMs);

    private static PartyState Look(PartyRoom room, long nowMs) => room.State(-1, nowMs);

    private static double Expected(PartyState state) =>
        state.Playing ? state.PositionS + (state.NowMs - state.AtMs) / 1000.0 : state.PositionS;

    // Anna buffers from T0 on, and the room holds for her at T0 + StallAfter.
    private static PartyRoom HeldForGuest(out long heldAtMs)
    {
        var room = StartedRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        heldAtMs = T0 + Ms(PartyRules.StallAfter);
        Assert.True(room.Tick(heldAtMs));
        Assert.Equal("Anna", Look(room, heldAtMs).WaitingFor);
        return room;
    }

    [Fact]
    public void ExpectedPosition_RunsOnWhilePlaying_AndStopsWhilePaused()
    {
        var room = StartedRoom();
        var playing = Look(room, T0 + 4_000);
        Assert.Equal(104, Expected(playing), 3);
        Assert.Equal(T0, playing.AtMs);
        Assert.Equal(T0 + 4_000, playing.NowMs);

        Assert.Equal(CommandOutcome.Applied, Send(room, GuestId, PartyCommandKind.Pause, T0 + 4_000));
        var paused = Look(room, T0 + 60_000);
        Assert.False(paused.Playing);
        Assert.Equal(104, paused.PositionS, 3);
        Assert.Equal(T0 + 4_000, paused.AtMs);
    }

    [Fact]
    public void EveryChange_RaisesSeqByOne()
    {
        var room = NewRoom();
        var seq = room.Seq;

        Assert.True(room.SetControl(HostId, PartyControl.HostOnly));
        Assert.Equal(++seq, room.Seq);
        room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0);
        Assert.Equal(++seq, room.Seq);
        Send(room, HostId, PartyCommandKind.Seek, T0 + 1_000, 300);
        Assert.Equal(++seq, room.Seq);
        Assert.True(room.Report(GuestId, new PartyStatus(MemberState.Playing, 300), T0 + 1_000));
        Assert.Equal(++seq, room.Seq);
        Assert.True(room.Leave(GuestId, T0 + 2_000));
        Assert.Equal(++seq, room.Seq);
        Assert.Equal(seq, Look(room, T0 + 3_000).Seq);
    }

    [Fact]
    public void PositionOnlyReport_KeepsSeq()
    {
        var room = StartedRoom();
        Assert.True(room.Report(GuestId, new PartyStatus(MemberState.Playing, 100), T0 + 1_000));
        var seq = room.Seq;

        Assert.False(room.Report(GuestId, new PartyStatus(MemberState.Playing, 103), T0 + 3_000));
        Assert.False(room.Report(GuestId, new PartyStatus(MemberState.Playing, 105), T0 + 5_000));

        Assert.Equal(seq, room.Seq);
    }

    [Fact]
    public void Start_ByGuest_IsRefused()
    {
        var room = NewRoom(startS: 250);
        var seq = room.Seq;

        Assert.Equal(CommandOutcome.Refused, room.Command(GuestId, new PartyCommand(PartyCommandKind.Start, null, seq), T0));
        foreach (var kind in new[] { PartyCommandKind.Play, PartyCommandKind.Pause, PartyCommandKind.Seek })
            Assert.Equal(CommandOutcome.Refused, Send(room, HostId, kind, T0, 10));
        Assert.Equal(seq, room.Seq);
        Assert.False(Look(room, T0).Started);

        Assert.True(room.SetControl(HostId, PartyControl.HostOnly));
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0 + 1_000));
        var state = Look(room, T0 + 1_000);
        Assert.True(state.Started);
        Assert.True(state.Playing);
        Assert.Equal(250, state.PositionS);
        Assert.Equal(T0 + 1_000, state.AtMs);
    }

    [Fact]
    public void Start_Twice_IsRefused()
    {
        var room = StartedRoom();

        Assert.Equal(CommandOutcome.Refused, room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, room.Seq), T0 + 1_000));
    }

    // Someone pauses and plays again at once. Between the two, every player shows the pause, and each report of that
    // changes a member and nothing about playback.
    [Fact]
    public void Command_BuiltBeforeOnlyMembersChanged_StillCounts()
    {
        var room = StartedRoom();
        room.Report(HostId, new PartyStatus(MemberState.Playing, 101), T0 + 500);
        room.Report(GuestId, new PartyStatus(MemberState.Playing, 101), T0 + 500);
        var beforePause = room.Seq;
        Assert.Equal(CommandOutcome.Applied, room.Command(GuestId, new PartyCommand(PartyCommandKind.Pause, null, beforePause), T0 + 1_000));
        var paused = room.Seq;

        room.Report(HostId, new PartyStatus(MemberState.Ready, 101), T0 + 1_500);
        room.Report(GuestId, new PartyStatus(MemberState.Ready, 101), T0 + 1_500);
        Assert.True(room.Seq > paused);

        Assert.Equal(CommandOutcome.Stale, room.Command(GuestId, new PartyCommand(PartyCommandKind.Play, null, beforePause), T0 + 2_000));
        Assert.Equal(CommandOutcome.Stale, room.Command(GuestId, new PartyCommand(PartyCommandKind.Play, null, room.Seq + 1), T0 + 2_000));
        Assert.Equal(CommandOutcome.Applied, room.Command(GuestId, new PartyCommand(PartyCommandKind.Play, null, paused), T0 + 2_000));
        Assert.True(room.State(GuestId, T0 + 2_000).Playing);
    }

    [Fact]
    public void Command_OnOldSeq_IsStale()
    {
        var room = StartedRoom();
        var seq = room.Seq;

        Assert.Equal(CommandOutcome.Stale, room.Command(GuestId, new PartyCommand(PartyCommandKind.Pause, null, seq - 1), T0 + 1_000));
        Assert.Equal(CommandOutcome.Stale, room.Command(GuestId, new PartyCommand(PartyCommandKind.Pause, null, null), T0 + 1_000));
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Pause, null, seq), T0 + 1_000));
        Assert.Equal(CommandOutcome.Stale, room.Command(GuestId, new PartyCommand(PartyCommandKind.Seek, 5, seq), T0 + 1_000));
        Assert.Equal(seq + 1, room.Seq);
    }

    [Fact]
    public void HostOnly_GuestPause_IsRefused()
    {
        var room = StartedRoom();
        Assert.True(room.SetControl(HostId, PartyControl.HostOnly));
        var seq = room.Seq;

        foreach (var kind in new[] { PartyCommandKind.Play, PartyCommandKind.Pause, PartyCommandKind.Seek })
            Assert.Equal(CommandOutcome.Refused, Send(room, GuestId, kind, T0 + 1_000, 10));
        Assert.Equal(seq, room.Seq);
        Assert.True(Look(room, T0 + 1_000).Playing);

        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Pause, T0 + 1_000));
        Assert.False(Look(room, T0 + 1_000).Playing);
    }

    [Fact]
    public void Seek_MovesThePosition()
    {
        var room = StartedRoom();

        Assert.Equal(CommandOutcome.Applied, Send(room, GuestId, PartyCommandKind.Seek, T0 + 5_000, 600));

        var state = Look(room, T0 + 7_000);
        Assert.True(state.Playing);
        Assert.Equal(600, state.PositionS);
        Assert.Equal(T0 + 5_000, state.AtMs);
        Assert.Equal(602, Expected(state), 3);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    [InlineData(ProgressEntry.MaxSeconds + 1)]
    public void Seek_NaN_Negative_OrHuge_IsRefused(double positionS)
    {
        var room = StartedRoom();
        var seq = room.Seq;

        Assert.Equal(CommandOutcome.Refused, Send(room, GuestId, PartyCommandKind.Seek, T0 + 1_000, positionS));
        Assert.Equal(CommandOutcome.Refused, room.Command(GuestId, new PartyCommand(PartyCommandKind.Seek, null, seq), T0 + 1_000));
        Assert.Equal(seq, room.Seq);
        Assert.Equal(CommandOutcome.Applied, Send(room, GuestId, PartyCommandKind.Seek, T0 + 1_000, ProgressEntry.MaxSeconds));
    }

    [Fact]
    public void NextAndUnknownCommands_AreRefused()
    {
        var room = StartedRoom();
        var seq = room.Seq;

        Assert.Equal(CommandOutcome.Refused, room.Command(HostId, new PartyCommand(PartyCommandKind.Next, null, seq), T0));
        Assert.Equal(CommandOutcome.Refused, room.Command(HostId, new PartyCommand(null, null, seq), T0));
        Assert.Equal(CommandOutcome.Refused, room.Command(HostId, new PartyCommand((PartyCommandKind)42, null, seq), T0));
        Assert.Equal(CommandOutcome.Refused, room.Command(99, new PartyCommand(PartyCommandKind.Pause, null, seq), T0));
        Assert.Equal(seq, room.Seq);
    }

    [Fact]
    public void Stall_Over3s_HoldsEveryone()
    {
        var room = StartedRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Playing, 100), T0);
        Assert.True(room.Report(GuestId, new PartyStatus(MemberState.Buffering, 101), T0 + 1_000));

        Assert.False(room.Tick(T0 + 1_000 + Ms(PartyRules.StallAfter) - 1));
        Assert.True(Look(room, T0).Playing);

        var heldAt = T0 + 1_000 + Ms(PartyRules.StallAfter);
        Assert.True(room.Tick(heldAt));
        var state = Look(room, heldAt + 10_000);
        Assert.False(state.Playing);
        Assert.Equal("Anna", state.WaitingFor);
        Assert.Equal(100 + (heldAt - T0) / 1000.0, state.PositionS, 3);
        Assert.Equal(heldAt, state.AtMs);
    }

    // A player inside the app knows that it waits for data, and that it has enough again.
    [Fact]
    public void ExactStall_HoldsAndEnds_AfterExactStallAfter()
    {
        var room = StartedRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100, Exact: true), T0);

        Assert.False(room.Tick(T0 + Ms(PartyRules.ExactStallAfter) - 1));
        var heldAt = T0 + Ms(PartyRules.ExactStallAfter);
        Assert.True(room.Tick(heldAt));
        Assert.Equal("Anna", Look(room, heldAt).WaitingFor);

        room.Report(GuestId, new PartyStatus(MemberState.Ready, 100, Exact: true), heldAt + 1_000);
        Assert.False(room.Tick(heldAt + 1_000 + Ms(PartyRules.ExactStallAfter) - 1));
        Assert.True(room.Tick(heldAt + 1_000 + Ms(PartyRules.ExactStallAfter)));
        Assert.True(Look(room, heldAt).Playing);
    }

    [Fact]
    public void ExactStall_LeavesTheOthersTheirTime()
    {
        var room = StartedRoomWithKim();
        room.Report(KimId, new PartyStatus(MemberState.Playing, 100, Exact: true), T0);
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);

        Assert.False(room.Tick(T0 + Ms(PartyRules.StallAfter) - 1));
        Assert.True(room.Tick(T0 + Ms(PartyRules.StallAfter)));
    }

    [Fact]
    public void Stall_IsSeenOnTheReport_ThatCrossesStallAfter()
    {
        var room = StartedRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);

        Assert.True(room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0 + Ms(PartyRules.StallAfter)));

        Assert.Equal("Anna", Look(room, T0 + Ms(PartyRules.StallAfter)).WaitingFor);
    }

    [Fact]
    public void Play_DuringAHold_IsRefused()
    {
        var room = HeldForGuest(out var heldAt);

        Assert.Equal(CommandOutcome.Refused, Send(room, HostId, PartyCommandKind.Play, heldAt + 1_000));
        Assert.False(Look(room, heldAt + 1_000).Playing);
    }

    [Fact]
    public void Hold_EndsOnCatchUp_OnlyAfterSittingInPlaceForStallAfter()
    {
        var room = HeldForGuest(out var heldAt);
        var frozen = Look(room, heldAt).PositionS;

        // Out of the buffer, but too far from the frozen position.
        room.Report(GuestId, new PartyStatus(MemberState.Ready, frozen - 10), heldAt + 2_000);
        Assert.Equal("Anna", Look(room, heldAt + 2_000).WaitingFor);

        // In place, then buffering again before StallAfter has passed: the wait starts over.
        room.Report(GuestId, new PartyStatus(MemberState.Ready, frozen - 1.5), heldAt + 4_000);
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, frozen - 1.5), heldAt + 6_000);
        room.Tick(heldAt + 7_000);
        Assert.Equal("Anna", Look(room, heldAt + 7_000).WaitingFor);

        var inPlaceAt = heldAt + 8_000;
        room.Report(GuestId, new PartyStatus(MemberState.Ready, frozen - 1.5), inPlaceAt);
        Assert.False(room.Tick(inPlaceAt + Ms(PartyRules.StallAfter) - 1));
        Assert.Equal("Anna", Look(room, inPlaceAt + Ms(PartyRules.StallAfter) - 1).WaitingFor);

        var resumedAt = inPlaceAt + Ms(PartyRules.StallAfter);
        Assert.True(room.Tick(resumedAt));
        var state = Look(room, resumedAt);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(frozen, state.PositionS);
        Assert.Equal(resumedAt, state.AtMs);
    }

    [Fact]
    public void StallAgainSoonAfterAHold_IsLeftBehind_WithoutAnotherHold()
    {
        var room = HeldForGuest(out var heldAt);
        var resumedAt = CatchUp(room, heldAt);
        InStep(room, resumedAt, resumedAt + 10_000);

        StallGuest(room, resumedAt + 10_000);
        Assert.True(Look(room, resumedAt + 14_000).Playing);
        Assert.Null(Look(room, resumedAt + 14_000).WaitingFor);

        // Left behind: a short run in step doesn't let the next stall hold either.
        InStep(room, resumedAt + 14_000, resumedAt + 24_000);
        StallGuest(room, resumedAt + 24_000);
        Assert.Null(Look(room, resumedAt + 28_000).WaitingFor);
    }

    [Fact]
    public void StallAfterSteadyPlay_HoldsAgain()
    {
        var room = HeldForGuest(out var heldAt);
        var resumedAt = CatchUp(room, heldAt);
        InStep(room, resumedAt, resumedAt + Ms(PartyRules.SteadyAfter));

        var stallAt = resumedAt + Ms(PartyRules.SteadyAfter) + 1_000;
        StallGuest(room, stallAt);

        Assert.Equal("Anna", Look(room, stallAt + Ms(PartyRules.StallAfter)).WaitingFor);
    }

    [Fact]
    public void Hold_EndsWhenTheyLeave()
    {
        var room = HeldForGuest(out var heldAt);

        Assert.True(room.Leave(GuestId, heldAt + 2_000));

        var state = Look(room, heldAt + 2_000);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(heldAt + 2_000, state.AtMs);
    }

    [Fact]
    public void Hold_EndsAfter30s_AndLeavesThemBehind()
    {
        var room = HeldForGuest(out var heldAt);
        var resumedAt = heldAt + Ms(PartyRules.HoldLimit);
        for (var t = heldAt; t < resumedAt; t += 5_000)
        {
            room.Report(HostId, new PartyStatus(MemberState.Ready, 100), t);
            room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), t);
        }

        Assert.False(room.Tick(resumedAt - 1));
        Assert.False(Look(room, resumedAt - 1).Playing);

        Assert.True(room.Tick(resumedAt));
        var state = Look(room, resumedAt);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(resumedAt, state.AtMs);

        // Still buffering, but left behind: no new hold.
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), resumedAt + 2_000);
        room.Report(HostId, new PartyStatus(MemberState.Playing, 100), resumedAt + 2_000);
        room.Tick(resumedAt + 2_000 + Ms(PartyRules.StallAfter));
        Assert.True(Look(room, resumedAt + 6_000).Playing);
    }

    [Fact]
    public void Hold_EndsAfter30s_AndLeavesEveryoneStalledBehind()
    {
        var room = StartedRoomWithKim();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        room.Report(KimId, new PartyStatus(MemberState.Buffering, 100), T0);
        var heldAt = T0 + Ms(PartyRules.StallAfter);
        var resumedAt = heldAt + Ms(PartyRules.HoldLimit);

        Run(room, heldAt, resumedAt, GuestId, KimId);
        Assert.Equal("Anna", Look(room, resumedAt).WaitingFor);

        Run(room, resumedAt, resumedAt + 60_000, GuestId, KimId);
        var state = Look(room, resumedAt + 60_000);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(resumedAt, state.AtMs);
    }

    [Fact]
    public void Continue_LeavesEveryoneStalledBehind()
    {
        var room = StartedRoomWithKim();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        room.Report(KimId, new PartyStatus(MemberState.Buffering, 100), T0);
        var heldAt = T0 + Ms(PartyRules.StallAfter);
        Assert.True(room.Tick(heldAt));

        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Continue, null, null), heldAt + 1_000));

        Run(room, heldAt + 1_000, heldAt + 61_000, GuestId, KimId);
        var state = Look(room, heldAt + 61_000);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(heldAt + 1_000, state.AtMs);
    }

    [Fact]
    public void HostLeaves_MidHold_TheNewHostCanContinue()
    {
        var room = StartedRoomWithKim();
        room.Report(KimId, new PartyStatus(MemberState.Buffering, 100), T0);
        var heldAt = T0 + Ms(PartyRules.StallAfter);
        Assert.True(room.Tick(heldAt));
        Assert.Equal("Kim", Look(room, heldAt).WaitingFor);

        Assert.True(room.Leave(HostId, heldAt + 1_000));
        Assert.Equal("Kim", Look(room, heldAt + 1_000).WaitingFor);
        Assert.Equal(CommandOutcome.Refused, room.Command(HostId, new PartyCommand(PartyCommandKind.Continue, null, null), heldAt + 2_000));
        Assert.Equal(CommandOutcome.Applied, room.Command(GuestId, new PartyCommand(PartyCommandKind.Continue, null, null), heldAt + 2_000));

        var state = Look(room, heldAt + 2_000);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(heldAt + 2_000, state.AtMs);
    }

    [Fact]
    public void WaitedFor_GoingSilent_EndsTheHoldWhenTickRemovesThem()
    {
        var room = StartedRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        Assert.True(room.Tick(T0 + Ms(PartyRules.StallAfter)));
        for (var t = T0 + Ms(PartyRules.StallAfter); t < T0 + Ms(PartyRules.SilentAfter); t += Ms(PartyRules.StatusEvery))
            room.Report(HostId, new PartyStatus(MemberState.Ready, 100), t);

        var goneAt = T0 + Ms(PartyRules.SilentAfter);
        Assert.False(room.Tick(goneAt - 1));
        Assert.Equal("Anna", Look(room, goneAt - 1).WaitingFor);

        Assert.True(room.Tick(goneAt));
        var state = Look(room, goneAt);
        Assert.Equal([HostId], room.Seats.Select(s => s.Id));
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(goneAt, state.AtMs);
    }

    [Fact]
    public void BufferingThatStartsDuringAHold_IsJudgedOnItsOwn()
    {
        var room = StartedRoomWithKim();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        var heldAt = T0 + Ms(PartyRules.StallAfter);
        var resumedAt = heldAt + Ms(PartyRules.HoldLimit);
        var kimBuffersAt = resumedAt - 2_000;

        Run(room, heldAt, kimBuffersAt, GuestId);
        Run(room, kimBuffersAt, resumedAt, GuestId, KimId);

        // Released with Kim 2 s into a stall: Anna is left behind, Kim is not.
        Run(room, resumedAt, kimBuffersAt + Ms(PartyRules.StallAfter), GuestId, KimId);
        var released = Look(room, resumedAt);
        Assert.True(released.Playing);
        Assert.Equal(resumedAt, released.AtMs);

        Assert.True(room.Tick(kimBuffersAt + Ms(PartyRules.StallAfter)));
        Assert.Equal("Kim", Look(room, kimBuffersAt + Ms(PartyRules.StallAfter)).WaitingFor);
    }

    [Fact]
    public void LeftBehind_DoesNotHoldAgain_UntilCaughtUp()
    {
        var room = HeldForGuest(out var heldAt);

        Assert.Equal(CommandOutcome.Refused, room.Command(GuestId, new PartyCommand(PartyCommandKind.Continue, null, room.Seq), heldAt + 1_000));
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Continue, null, null), heldAt + 1_000));
        var resumed = Look(room, heldAt + 1_000);
        Assert.True(resumed.Playing);
        Assert.Null(resumed.WaitingFor);
        Assert.Equal(heldAt + 1_000, resumed.AtMs);

        var now = heldAt + 1_000;
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), now);
        room.Report(HostId, new PartyStatus(MemberState.Playing, 100), now);
        room.Tick(now + Ms(PartyRules.StallAfter) * 3);
        Assert.True(Look(room, now).Playing);

        // A report far from the expected position is not caught up.
        now += 10_000;
        room.Report(HostId, new PartyStatus(MemberState.Playing, 100), now);
        var expected = Expected(Look(room, now));
        room.Report(GuestId, new PartyStatus(MemberState.Playing, expected - 20), now);
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, expected), now + 500);
        room.Tick(now + 500 + Ms(PartyRules.StallAfter));
        Assert.True(Look(room, now).Playing);

        // Playing within DriftLimit of the expected position for SteadyAfter: caught up, and the next stall holds.
        now += 6_000;
        InStep(room, now, now + Ms(PartyRules.SteadyAfter));
        StallGuest(room, now + Ms(PartyRules.SteadyAfter) + 1_000);
        Assert.Equal("Anna", Look(room, now + Ms(PartyRules.SteadyAfter) + 1_000 + Ms(PartyRules.StallAfter)).WaitingFor);
    }

    [Fact]
    public void LeftBehind_StallingAgainSoonAfterCatchingUp_DoesNotHoldAgain()
    {
        var room = HeldForGuest(out var heldAt);
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Continue, null, null), heldAt + 1_000));

        // Anna catches up and plays in step for ten seconds, then stalls.
        InStep(room, heldAt + 1_000, heldAt + 11_000);
        StallGuest(room, heldAt + 12_000);

        var state = Look(room, heldAt + 12_000 + Ms(PartyRules.StallAfter));
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
    }

    [Fact]
    public void LeftBehind_ClearsAfterSteadyPlay()
    {
        var room = HeldForGuest(out var heldAt);
        Assert.Equal(CommandOutcome.Applied, room.Command(HostId, new PartyCommand(PartyCommandKind.Continue, null, null), heldAt + 1_000));
        var t = heldAt + 1_000;

        // 20 s in step, a minute paused, 4 s in step: the time paused doesn't count, so a stall still doesn't hold.
        InStep(room, t, t + 20_000);
        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Pause, t + 20_000));
        InStep(room, t + 20_000, t + 80_000);
        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Play, t + 80_000));
        InStep(room, t + 80_000, t + 84_000);
        StallGuest(room, t + 85_000);
        Assert.Null(Look(room, t + 88_000).WaitingFor);

        // That stall started the count over. 20 s in step, a minute paused, 10 s in step: the pause didn't start it over
        // again, so the next stall holds.
        t += 90_000;
        InStep(room, t, t + 20_000);
        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Pause, t + 20_000));
        InStep(room, t + 20_000, t + 80_000);
        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Play, t + 80_000));
        InStep(room, t + 80_000, t + 90_000);
        StallGuest(room, t + 91_000);
        Assert.Equal("Anna", Look(room, t + 94_000).WaitingFor);
    }

    [Fact]
    public void Continue_WithoutAHold_IsRefused()
    {
        var room = StartedRoom();

        Assert.Equal(CommandOutcome.Refused, room.Command(HostId, new PartyCommand(PartyCommandKind.Continue, null, room.Seq), T0 + 1_000));
    }

    [Fact]
    public void Pause_DuringAHold_EndsItAndStaysPaused()
    {
        var room = HeldForGuest(out var heldAt);
        var frozen = Look(room, heldAt).PositionS;

        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Pause, heldAt + 2_000));

        var state = Look(room, heldAt + 2_000);
        Assert.False(state.Playing);
        Assert.Null(state.WaitingFor);
        Assert.Equal(frozen, state.PositionS);
        Assert.Equal(heldAt + 2_000, state.AtMs);
    }

    [Fact]
    public void Seek_DuringAHold_KeepsWaiting_ForTheNewPosition()
    {
        var room = HeldForGuest(out var heldAt);

        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Seek, heldAt + 1_000, 900));
        var state = Look(room, heldAt + 1_000);
        Assert.Equal("Anna", state.WaitingFor);
        Assert.False(state.Playing);
        Assert.Equal(900, state.PositionS);

        room.Report(GuestId, new PartyStatus(MemberState.Ready, 899), heldAt + 2_000);
        Assert.Equal("Anna", Look(room, heldAt + 2_000).WaitingFor);
        Assert.True(room.Tick(heldAt + 2_000 + Ms(PartyRules.StallAfter)));
        Assert.True(Look(room, heldAt + 2_000 + Ms(PartyRules.StallAfter)).Playing);
    }

    [Fact]
    public void LateJoiner_NeverHolds()
    {
        var room = new PartyRoom("r1", Film, Host, 100, T0);
        room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0);

        Assert.True(room.Join(Guest, T0 + 5_000));
        Assert.Equal(MemberState.Loading, Look(room, T0 + 5_000).Members.Single(m => m.Id == GuestId).State);

        // Loading at the right place is not caught up: the player has not got the file yet.
        room.Report(GuestId, new PartyStatus(MemberState.Loading, 105), T0 + 5_000);
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 105), T0 + 6_000);
        room.Report(HostId, new PartyStatus(MemberState.Playing, 110), T0 + 10_000);
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 105), T0 + 10_000);
        room.Tick(T0 + 14_000);

        var state = Look(room, T0 + 14_000);
        Assert.True(state.Playing);
        Assert.Null(state.WaitingFor);
    }

    [Fact]
    public void JoinBeforeStart_IsNotLeftBehind()
    {
        var room = NewRoom();
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        room.Command(HostId, new PartyCommand(PartyCommandKind.Start, null, null), T0 + 1_000);

        Assert.True(room.Tick(T0 + 1_000 + Ms(PartyRules.StallAfter)));

        Assert.Equal("Anna", Look(room, T0 + 5_000).WaitingFor);
    }

    [Fact]
    public void Join_Twice_OrIntoAnEmptyRoom_IsRefused()
    {
        var room = NewRoom();
        var seq = room.Seq;

        Assert.False(room.Join(Guest with { Name = "Other" }, T0));
        Assert.Equal(seq, room.Seq);

        room.Leave(HostId, T0);
        room.Leave(GuestId, T0);
        Assert.False(room.Join(new PartySeat(3, 3, "Late"), T0));
        Assert.True(room.IsEmpty);
    }

    [Fact]
    public void Silent15s_Leaves()
    {
        var room = StartedRoom();
        var silentAt = T0 + Ms(PartyRules.SilentAfter);
        room.Report(HostId, new PartyStatus(MemberState.Playing, 100), silentAt - 1_000);

        Assert.False(room.Tick(silentAt - 1));
        Assert.Equal(2, room.Seats.Count);

        Assert.True(room.Tick(silentAt));
        Assert.Equal([HostId], room.Seats.Select(s => s.Id));
    }

    [Fact]
    public void HostLeaves_LongestPresentIsHost()
    {
        var room = NewRoom();
        Assert.True(room.Join(new PartySeat(2, 3, "Kim"), T0 + 1_000));

        Assert.True(room.Leave(HostId, T0 + 2_000));

        var members = Look(room, T0 + 2_000).Members;
        Assert.Equal([GuestId, 2], members.Select(m => m.Id));
        Assert.True(members[0].IsHost);
        Assert.False(members[1].IsHost);
        Assert.Equal("Anna", room.Summary().HostName);
        Assert.True(room.SetControl(GuestId, PartyControl.HostOnly));
    }

    [Fact]
    public void LastLeave_IsEmpty()
    {
        var room = NewRoom();

        Assert.True(room.Leave(HostId, T0));
        Assert.False(room.IsEmpty);
        Assert.False(room.Leave(HostId, T0));
        Assert.True(room.Leave(GuestId, T0));

        Assert.True(room.IsEmpty);
        Assert.Empty(room.Seats);
    }

    [Fact]
    public void Report_WithoutAKnownState_IsIgnored()
    {
        var room = StartedRoom();
        var seq = room.Seq;

        Assert.False(room.Report(GuestId, new PartyStatus(null, 100), T0 + 10_000));
        Assert.False(room.Report(GuestId, new PartyStatus((MemberState)9, 100), T0 + 10_000));
        Assert.False(room.Report(99, new PartyStatus(MemberState.Playing, 100), T0 + 10_000));
        Assert.Equal(seq, room.Seq);

        // Neither counts as a sign of life.
        room.Report(HostId, new PartyStatus(MemberState.Playing, 100), T0 + 10_000);
        Assert.True(room.Tick(T0 + Ms(PartyRules.SilentAfter)));
        Assert.Equal([HostId], room.Seats.Select(s => s.Id));
    }

    [Theory]
    [InlineData(1800.0)]
    [InlineData(null)]
    [InlineData(0.0)]
    public void Ended_NearTheEnd_StopsTheRoom(double? durationS)
    {
        var room = StartedRoom(startS: 1760, file: Film with { DurationS = durationS });

        Assert.True(room.Report(GuestId, new PartyStatus(MemberState.Ended, 1800), T0 + 10_000));

        var state = Look(room, T0 + 20_000);
        Assert.True(state.Ended);
        Assert.False(state.Playing);
        Assert.Equal(1770, state.PositionS, 3);
        Assert.Equal(MemberState.Ended, state.Members.Single(m => m.Id == GuestId).State);
    }

    [Fact]
    public void Ended_MidFile_IsIgnored()
    {
        var room = StartedRoom(startS: 1760);

        room.Report(GuestId, new PartyStatus(MemberState.Ended, 1800), T0 + 9_000);

        var state = Look(room, T0 + 9_000);
        Assert.False(state.Ended);
        Assert.True(state.Playing);
        Assert.Equal(MemberState.Ended, state.Members.Single(m => m.Id == GuestId).State);
    }

    [Fact]
    public void Ended_DuringAHold_EndsTheHold()
    {
        var room = StartedRoom(file: Film with { DurationS = null });
        room.Report(GuestId, new PartyStatus(MemberState.Buffering, 100), T0);
        room.Tick(T0 + Ms(PartyRules.StallAfter));
        Assert.Equal("Anna", Look(room, T0 + 3_000).WaitingFor);

        Assert.True(room.Report(HostId, new PartyStatus(MemberState.Ended, 103), T0 + 4_000));

        var state = Look(room, T0 + 4_000);
        Assert.True(state.Ended);
        Assert.Null(state.WaitingFor);
        Assert.False(state.Playing);
    }

    [Fact]
    public void Ended_BeforeStart_IsIgnored()
    {
        var room = NewRoom(file: Film with { DurationS = null });

        room.Report(GuestId, new PartyStatus(MemberState.Ended, 0), T0 + 1_000);

        Assert.False(Look(room, T0 + 1_000).Ended);
    }

    [Fact]
    public void PlayOrSeek_AfterTheEnd_ClearsEnded()
    {
        var room = StartedRoom(startS: 1790);
        room.Report(GuestId, new PartyStatus(MemberState.Ended, 1800), T0 + 1_000);
        Assert.True(Look(room, T0 + 1_000).Ended);

        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Seek, T0 + 2_000, 600));
        var state = Look(room, T0 + 2_000);
        Assert.False(state.Ended);
        Assert.False(state.Playing);

        room.Report(GuestId, new PartyStatus(MemberState.Ended, 1800), T0 + 3_000);
        Send(room, HostId, PartyCommandKind.Seek, T0 + 3_000, 1795);
        room.Report(GuestId, new PartyStatus(MemberState.Ended, 1800), T0 + 4_000);
        Assert.True(Look(room, T0 + 4_000).Ended);
        Assert.Equal(CommandOutcome.Applied, Send(room, HostId, PartyCommandKind.Play, T0 + 5_000));
        Assert.False(Look(room, T0 + 5_000).Ended);
    }

    [Fact]
    public void MoveTo_ResetsEveryone()
    {
        var room = StartedRoom(startS: 1790);
        room.SetControl(HostId, PartyControl.HostOnly);
        room.Report(GuestId, new PartyStatus(MemberState.Ended, 1800), T0 + 1_000);
        room.Report(HostId, new PartyStatus(MemberState.Ended, 1800), T0 + 1_000);
        var next = new PartyFile(11, 20, "The Film 2", 1500);

        Assert.False(room.MoveTo(GuestId, next, T0 + 2_000));
        Assert.Equal(10, Look(room, T0 + 2_000).FileId);

        Assert.True(room.MoveTo(HostId, next, T0 + 2_000));
        var state = Look(room, T0 + 2_000);
        Assert.Equal(next, room.File);
        Assert.Equal((11, 20, "The Film 2"), (state.FileId, state.TitleId, state.Title));
        Assert.False(state.Started);
        Assert.False(state.Playing);
        Assert.False(state.Ended);
        Assert.Equal(0, state.PositionS);
        Assert.Equal(T0 + 2_000, state.AtMs);
        Assert.Equal(PartyControl.HostOnly, state.Control);
        Assert.All(state.Members, m => Assert.Equal(MemberState.Loading, m.State));
    }

    [Fact]
    public void SetControl_ByGuest_IsRefused()
    {
        var room = NewRoom();
        var seq = room.Seq;

        Assert.False(room.SetControl(GuestId, PartyControl.HostOnly));
        Assert.False(room.SetControl(HostId, (PartyControl)9));
        Assert.Equal(PartyControl.Anyone, Look(room, T0).Control);
        Assert.Equal(seq, room.Seq);

        Assert.True(room.SetControl(HostId, PartyControl.HostOnly));
        Assert.Equal(PartyControl.HostOnly, Look(room, T0).Control);
        Assert.False(room.SetControl(HostId, PartyControl.HostOnly));
        Assert.Equal(seq + 1, room.Seq);
    }

    [Fact]
    public void State_NamesTheCaller_OrMinusOne()
    {
        var room = NewRoom();

        Assert.Equal(GuestId, room.State(GuestId, T0).You);
        Assert.Equal(HostId, room.State(HostId, T0).You);
        Assert.Equal(-1, room.State(-1, T0).You);
        Assert.Equal(-1, room.State(99, T0).You);
    }

    [Fact]
    public void Summary_NamesTheHostAndCountsPeople()
    {
        var room = NewRoom();

        Assert.Equal(new PartySummary("r1", 10, 20, "The Film", "Sam", 2), room.Summary());
    }

    [Fact]
    public void Models_RoundTripThroughApiJson()
    {
        var state = new PartyState(
            "r1", 10, 20, "The Film", PartyControl.HostOnly, true, false, 12.5, T0, 4, "Anna", false,
            [new PartyMember(7, "Anna", MemberState.Buffering, false), new PartyMember(0, "Sam", MemberState.Ready, true)],
            7, T0 + 100);

        var json = JsonSerializer.Serialize(state, ApiJson.Options);
        Assert.Contains("\"control\":\"HostOnly\"", json, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Buffering\"", json, StringComparison.Ordinal);
        var back = JsonSerializer.Deserialize<PartyState>(json, ApiJson.Options)!;
        Assert.Equal(state.Members, back.Members);
        Assert.Equal(state, back with { Members = state.Members });

        // CanMoveOn came later: a reply without it reads as false.
        var canMoveOn = JsonSerializer.Serialize(state with { CanMoveOn = true }, ApiJson.Options);
        Assert.Contains("\"canMoveOn\":true", canMoveOn, StringComparison.Ordinal);
        var older = JsonSerializer.Deserialize<PartyState>(canMoveOn.Replace(",\"canMoveOn\":true", "", StringComparison.Ordinal), ApiJson.Options)!;
        Assert.False(older.CanMoveOn);
        Assert.Equal(state, older with { Members = state.Members });

        AssertRoundTrips(new PartySummary("r1", 10, 20, "The Film", "Sam", 2));
        AssertRoundTrips(new PartyCommand(PartyCommandKind.Seek, 61.25, 4), "\"kind\":\"Seek\"");
        AssertRoundTrips(new PartyCommand(PartyCommandKind.Continue, null, null), "\"kind\":\"Continue\"");
        AssertRoundTrips(new PartyStatus(MemberState.Ended, 1799.5), "\"state\":\"Ended\"");
        AssertRoundTrips(new CreatePartyRequest(10));
        AssertRoundTrips(new PartyControlRequest(PartyControl.Anyone), "\"control\":\"Anyone\"");

        var missing = JsonSerializer.Deserialize<PartyCommand>("{}", ApiJson.Options)!;
        Assert.Equal(new PartyCommand(null, null, null), missing);
    }

    private static void AssertRoundTrips<T>(T value, string? contains = null)
    {
        var json = JsonSerializer.Serialize(value, ApiJson.Options);
        if (contains is not null)
            Assert.Contains(contains, json, StringComparison.Ordinal);
        Assert.Equal(value, JsonSerializer.Deserialize<T>(json, ApiJson.Options));
    }
}
