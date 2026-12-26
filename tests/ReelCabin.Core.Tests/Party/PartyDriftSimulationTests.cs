using ReelCabin.Core.Party;
using ReelCabin.Core.Players;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// A follower and a player on a simulated clock: positions are read with an error, commands arrive late, seeks take their
/// time and the player's own clock runs a little fast or slow. It has to come into step, stay there, and not swing.
/// </summary>
public sealed class PartyDriftSimulationTests
{
    private const long T0 = 1_800_000_000_000;
    private const int StepMs = 10;

    // How far off the player may be once it has had time to come into step.
    private const double SettledS = 0.25;
    private static readonly TimeSpan Settles = TimeSpan.FromSeconds(50);

    public static TheoryData<double, double, int, int, double> Cases()
    {
        var cases = new TheoryData<double, double, int, int, double>();
        foreach (var startS in (double[])[0, -0.3, 0.6, -1.4, 1.4, -8, 30])
        {
            cases.Add(startS, 0, 0, 100, 0);
            cases.Add(startS, 0.03, 80, 600, 0.0005);
            cases.Add(startS, 0.06, 250, 1500, -0.001);
        }

        return cases;
    }

    /// <param name="startS">How far the player is from the room at first.</param>
    /// <param name="jitterS">The most a read position is off by.</param>
    /// <param name="lagMs">How long a command takes to reach the player.</param>
    /// <param name="seekMs">How long a seek takes to play on.</param>
    /// <param name="rate">How much faster the player's clock runs than the room's.</param>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ComesIntoStep_AndStaysThere(double startS, double jitterS, int lagMs, int seekMs, double rate)
    {
        var random = new Random(7);
        var follower = new PartyFollower();
        var room = new PartyState("r1", 10, 20, "The Film", PartyControl.Anyone, true, true, 100, T0, 2, null, false,
            [new PartyMember(1, "Sam", MemberState.Playing, true)], 1, T0);
        var atS = 100 + startS;
        var speed = 1.0;
        var stuckUntilMs = 0L;
        var onTheWay = new Queue<(long AtMs, PartyAction Action)>();
        var nudges = new List<(long AtMs, double Factor)>();
        var seeks = new List<long>();
        var worstS = 0.0;
        var nextLookMs = 0L;
        for (long ms = 0; ms < 600_000; ms += StepMs)
        {
            while (onTheWay.TryPeek(out var next) && next.AtMs <= ms)
            {
                switch (onTheWay.Dequeue().Action)
                {
                    case PartyAction.Seek seek:
                        atS = seek.PositionS;
                        stuckUntilMs = ms + seekMs;
                        break;
                    case PartyAction.Nudge nudge:
                        speed = nudge.Factor;
                        break;
                }
            }

            if (ms >= nextLookMs)
            {
                // A tick, or a wake between two.
                nextLookMs = ms + random.Next(100, 501);
                var stuck = ms < stuckUntilMs;
                var read = TimeSpan.FromSeconds(atS + (stuck ? 0 : (random.NextDouble() * 2 - 1) * jitterS));
                foreach (var action in follower.Step(room, new PlayerSnapshot(true, read), new PlayerFeed(stuck, 60, 0), T0 + ms))
                {
                    onTheWay.Enqueue((ms + lagMs, action));
                    if (action is PartyAction.Nudge nudge)
                        nudges.Add((ms, nudge.Factor));
                    else if (action is PartyAction.Seek)
                        seeks.Add(ms);
                    else
                        Assert.Fail($"{action} at {ms} ms");
                }
            }

            if (ms >= stuckUntilMs)
                atS += StepMs / 1000.0 * speed * (1 + rate);
            if (ms > Settles.TotalMilliseconds)
                worstS = Math.Max(worstS, Math.Abs(atS - PartyFollower.ExpectedS(room, T0 + ms)));
        }

        Assert.InRange(worstS, 0, SettledS);
        Assert.InRange(seeks.Count, 0, Math.Abs(startS) > PartyRules.OwnDriftLimit.TotalSeconds ? 2 : 0);

        // From one correction to the opposite one within half a minute would be swinging.
        var on = nudges.Where(n => n.Factor != 1).ToList();
        foreach (var (first, second) in on.Zip(on.Skip(1)))
            Assert.True(first.Factor > 1 == second.Factor > 1 || second.AtMs - first.AtMs > 30_000, $"{first} then {second}");

        // The fastest clock drifts 0.6 s in the ten minutes, which these close bit by bit.
        Assert.InRange(nudges.Count(n => n.Factor == 1), 0, 10);
    }
}
