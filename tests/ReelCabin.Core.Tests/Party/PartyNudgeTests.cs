using ReelCabin.Core.Party;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Party;

/// <summary>Players inside the app falling in step with their room, and the room waiting for them.</summary>
public sealed class PartyNudgeTests : IAsyncDisposable
{
    private readonly PartyTable _table = new();

    public ValueTask DisposeAsync() => _table.DisposeAsync();

    [Theory]
    [InlineData(-0.8, "nudge 1.05")]
    [InlineData(-0.3, "nudge 1.03")]
    [InlineData(0.8, "nudge 0.95")]
    public async Task SmallDrift_IsClosedBySpeedAlone(double slipS, string nudge)
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        sam.Player.Slip(slipS);

        await _table.PassAsync(PartyRules.TickEvery * 4);
        Assert.Equal([nudge], sam.Player.Commands);

        await _table.PassAsync(TimeSpan.FromSeconds(60));
        Assert.Equal([nudge, "nudge 1"], sam.Player.Commands);
        Assert.Equal(RoomS(), sam.Player.Now!.Value.Position.TotalSeconds, tolerance: PartyRules.InStep.TotalSeconds);
    }

    [Fact]
    public async Task LargerDrift_IsClosedByASeek()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        sam.Player.Slip(-4);

        await _table.PassAsync(TimeSpan.FromSeconds(10));

        Assert.StartsWith("seek ", Assert.Single(sam.Player.Commands), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeftToItself_ThePlayerIsAtItsOwnSpeedAgain(bool leaves)
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        sam.Player.Slip(-1);
        await _table.PassAsync(PartyRules.TickEvery * 4);

        if (leaves)
        {
            await sam.Session.LeaveAsync();
        }
        else
        {
            sam.Unreachable = true;
            await _table.PassAsync(PartyRules.StatusEvery);
        }

        Assert.Equal(["nudge 1.05", "nudge 1"], sam.Player.Commands);
    }

    [Fact]
    public async Task ShortOfData_TheRoomWaitsWithinASecond_AndGoesOnOnceThereIsEnough()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);

        anna.Player.Starve(true);
        await PassInTheRoomAsync(TimeSpan.FromSeconds(1));
        Assert.Equal("Anna", _table.Room!.State(-1, 0).WaitingFor);
        Assert.Equal(["pause"], sam.Player.Commands);

        anna.Player.Starve(false);
        await PassInTheRoomAsync(TimeSpan.FromSeconds(1));
        Assert.Null(_table.Room.State(-1, 0).WaitingFor);
        Assert.Equal(["pause", "play"], sam.Player.Commands);
    }

    private double RoomS() => PartyFollower.ExpectedS(_table.Room!.State(-1, 0), _table.NowMs);

    // The server looks at the room every tick too.
    private async Task PassInTheRoomAsync(TimeSpan time)
    {
        for (var gone = TimeSpan.Zero; gone < time; gone += PartyRules.TickEvery)
        {
            await _table.PassAsync(PartyRules.TickEvery);
            _table.Change(-1, room => room.Tick(_table.NowMs));
            await _table.SettleAsync();
        }
    }
}
