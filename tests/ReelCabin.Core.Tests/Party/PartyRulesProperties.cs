using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// How far a player is from the room decides what <see cref="PartyReconciler"/> does about it, by
/// <see cref="PartyRules.DriftLimit"/>. Its verdicts on drift, mildest first: leave the position alone, then move the
/// player (a seek to the room, or, for a move of the person's own, a seek sent to the room or undone). Play and pause
/// follow whether the room plays and never depend on drift. The rule checked: all else equal, a larger drift never gets
/// a milder verdict. It holds for a player the app has not just moved. While the app's own seek is on its way
/// (<see cref="PartyRules.SeekGap"/>), or the player is buffering, a large drift is left alone on purpose, so those
/// states are not generated.
/// </summary>
[Properties(Replay = PropertySeed.Replay)]
public sealed class PartyRulesProperties
{
    private const long T0 = 1_800_000_000_000;
    private const int HostId = 0;
    private const int GuestId = 7;

    private static readonly long Tick = (long)PartyRules.TickEvery.TotalMilliseconds;

    // The first look at a player: nothing earlier can make its position a person's move.
    [Property]
    public Property FirstLook_LargerDrift_NeverGetsAMilderVerdict() => Prop.ForAll(Drifts.Arbitrary, drifts =>
    {
        var (near, far) = drifts.Ordered;
        var room = drifts.Room(T0);
        var now = T0 + drifts.ElapsedMs;
        var nearActions = new PartyReconciler().Step(room, drifts.Player(room, now, near), now);
        var farActions = new PartyReconciler().Step(room, drifts.Player(room, now, far), now);

        AssertNoMilder(near, nearActions, far, farActions);
    });

    // A player followed in step for a few looks, then seen off by a drift: past the limit that is a person's move.
    [Property]
    public Property AfterFollowing_LargerDrift_NeverGetsAMilderVerdict() => Prop.ForAll(Drifts.Arbitrary, drifts =>
    {
        var (near, far) = drifts.Ordered;
        var room = drifts.Room(T0) with { Started = true, Ended = false };
        var nearOne = new PartyReconciler();
        var farOne = new PartyReconciler();
        var looks = 1 + drifts.ElapsedMs / Tick % 8;
        for (var look = 0; look < looks; look++)
        {
            var at = T0 + look * Tick;
            var inStep = new PlayerSnapshot(room.Playing, TimeSpan.FromSeconds(PartyReconciler.ExpectedS(room, at)));
            Assert.Empty(nearOne.Step(room, inStep, at));
            Assert.Empty(farOne.Step(room, inStep, at));
        }

        var now = T0 + looks * Tick;
        var nearActions = nearOne.Step(room, drifts.Player(room, now, near) with { Playing = room.Playing }, now);
        var farActions = farOne.Step(room, drifts.Player(room, now, far) with { Playing = room.Playing }, now);

        AssertNoMilder(near, nearActions, far, farActions);
    });

    private static void AssertNoMilder(int nearMs, IReadOnlyList<PartyAction> near, int farMs, IReadOnlyList<PartyAction> far)
    {
        var said = $"{nearMs} ms off: [{string.Join(", ", near)}], {farMs} ms off: [{string.Join(", ", far)}]";
        Assert.True(Severity(near) <= Severity(far), "The larger drift got the milder verdict. " + said);
        if (Math.Abs(nearMs) == Math.Abs(farMs))
            Assert.True(Severity(near) == Severity(far), "Equal drifts either side of the room got different verdicts. " + said);
        Assert.True(PlayOrPause(near).SequenceEqual(PlayOrPause(far)), "Play or pause changed with the drift. " + said);
    }

    private static int Severity(IReadOnlyList<PartyAction> actions) =>
        actions.Any(a => a is PartyAction.Seek or PartyAction.Send { Command.Kind: PartyCommandKind.Seek }) ? 1 : 0;

    private static IEnumerable<PartyAction> PlayOrPause(IReadOnlyList<PartyAction> actions) =>
        actions.Where(a => a is PartyAction.Play or PartyAction.Pause or PartyAction.Send { Command.Kind: not PartyCommandKind.Seek });

    /// <summary>A room, one member's player, and two drifts of that player from the room, in whole milliseconds.</summary>
    private sealed record Drifts(
        bool Started, bool RoomPlays, bool PlayerPlays, bool Ended, bool Guest, PartyControl Control, int PositionMs,
        int ElapsedMs, int FirstMs, int SecondMs)
    {
        private const int Limit = 2_000;

        public static Arbitrary<Drifts> Arbitrary { get; } = Arb.From(Generate(), Shrink);

        /// <summary>The smaller drift first, by size.</summary>
        public (int Near, int Far) Ordered => Math.Abs(FirstMs) <= Math.Abs(SecondMs) ? (FirstMs, SecondMs) : (SecondMs, FirstMs);

        public PartyState Room(long atMs) =>
            new("r1", 10, 20, "The Film", Control, Started, RoomPlays, PositionMs / 1000.0, atMs, 42, null, Ended,
                [new PartyMember(HostId, "Sam", MemberState.Playing, IsHost: true), new PartyMember(GuestId, "Anna", MemberState.Playing, IsHost: false)],
                Guest ? GuestId : HostId, atMs);

        public PlayerSnapshot Player(PartyState room, long nowMs, int offsetMs) =>
            new(PlayerPlays, TimeSpan.FromMilliseconds(Math.Round(PartyReconciler.ExpectedS(room, nowMs) * 1000) + offsetMs));

        public override string ToString() =>
            $"started {Started}, room plays {RoomPlays}, player plays {PlayerPlays}, ended {Ended}, " +
            $"{(Guest ? "guest" : "host")}, {Control}, room at {PositionMs} ms, {ElapsedMs} ms later, drifts {FirstMs} and {SecondMs} ms";

        private static Gen<Drifts> Generate()
        {
            // Most drifts near the limit, where a verdict changes, the rest anywhere up to two minutes either way.
            var drift = Gen.Frequency(
                (3, Gen.Choose(-120_000, 120_000)),
                (3, Gen.Choose(-3 * Limit, 3 * Limit)),
                (2, Gen.Elements(0, Limit, -Limit, Limit + 1, -Limit - 1, Limit - 1, -(Limit - 1))));
            var flag = Gen.Elements(true, false);
            return
                from started in flag
                from roomPlays in flag
                from playerPlays in flag
                from ended in Gen.Frequency((9, Gen.Constant(false)), (1, Gen.Constant(true)))
                from guest in flag
                from control in Gen.Elements(PartyControl.Anyone, PartyControl.HostOnly)
                from position in Gen.Choose(150_000, 7_200_000)
                from elapsed in Gen.Choose(0, 60_000)
                from first in drift
                from second in drift
                select new Drifts(started, roomPlays, playerPlays, ended, guest, control, position, elapsed, first, second);
        }

        private static IEnumerable<Drifts> Shrink(Drifts d)
        {
            IEnumerable<Drifts> Candidates()
            {
                yield return d with { Ended = false };
                yield return d with { Guest = false };
                yield return d with { Control = PartyControl.Anyone };
                yield return d with { Started = true };
                yield return d with { RoomPlays = true };
                yield return d with { PlayerPlays = d.RoomPlays };
                yield return d with { PositionMs = 150_000 };
                yield return d with { ElapsedMs = 0 };
                foreach (var first in Toward(d.FirstMs)) yield return d with { FirstMs = first };
                foreach (var second in Toward(d.SecondMs)) yield return d with { SecondMs = second };
            }

            return Candidates().Where(c => c != d).Distinct();
        }

        // Smaller drifts, and the drifts around the limit, which a verdict turns on.
        private static IEnumerable<int> Toward(int ms)
        {
            var sign = Math.Sign(ms);
            foreach (var candidate in new[] { 0, ms / 2, sign * Limit, sign * (Limit + 1), (ms + sign * Limit) / 2, ms * 3 / 4, ms * 7 / 8, -ms, ms - sign })
                if (Math.Abs(candidate) < Math.Abs(ms) || (candidate == -ms && ms > 0)) yield return candidate;
        }
    }
}
