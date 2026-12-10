using ReelCabin.Core.Party;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Party;

public sealed class ServerClockTests
{
    private const long ServerMs = 1_800_000_000_000;

    private static long Stamp(SteppedClock clock, TimeSpan at) => clock.GetTimestamp() + at.Ticks;

    [Fact]
    public void BeforeASample_ItIsTheLocalClock()
    {
        var time = new SteppedClock();

        Assert.Equal(time.GetUtcNow().ToUnixTimeMilliseconds(), new ServerClock(time).NowMs);
    }

    [Fact]
    public void KeepsTheFastestSample()
    {
        var time = new SteppedClock();
        var clock = new ServerClock(time);

        // 400 ms there and back: the server's time is taken as of the middle, 200 ms in.
        clock.Sample(Stamp(time, TimeSpan.Zero), Stamp(time, TimeSpan.FromMilliseconds(400)), ServerMs);
        time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Equal(ServerMs + 200, clock.NowMs);

        // 100 ms is faster, so it wins.
        clock.Sample(Stamp(time, TimeSpan.FromMilliseconds(600)), Stamp(time, TimeSpan.FromMilliseconds(700)), ServerMs + 5_000);

        // 600 ms is slower, whatever it says.
        clock.Sample(Stamp(time, TimeSpan.FromMilliseconds(1_600)), Stamp(time, TimeSpan.FromMilliseconds(2_200)), ServerMs + 99_000);

        time.Advance(TimeSpan.FromMilliseconds(2_600));
        Assert.Equal(ServerMs + 5_000 + 3_000 - 1_050, clock.NowMs);
    }

    [Fact]
    public void LocalClockJump_DoesNotMoveServerTime()
    {
        var time = new SteppedClock();
        var clock = new ServerClock(time);
        clock.Sample(Stamp(time, TimeSpan.Zero), Stamp(time, TimeSpan.FromMilliseconds(100)), ServerMs);
        time.Advance(TimeSpan.FromSeconds(10));

        // Someone sets this PC's clock three hours on. The timestamps don't move, and nor does the server's time.
        time.SetWallClock(time.GetUtcNow().AddHours(3));
        clock.Sample(Stamp(time, TimeSpan.Zero), Stamp(time, TimeSpan.FromMilliseconds(300)), ServerMs + 10_000);
        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(ServerMs + 20_000 - 50, clock.NowMs);
    }
}
