using System.Globalization;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Party;

/// <summary>What people press in players inside the app, in sessions that share one room.</summary>
public sealed class PartyPressTests : IAsyncDisposable
{
    private readonly PartyTable _table = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _table.DisposeAsync();

    [Fact]
    public async Task Press_MovesThePlayer_BeforeTheRoomAnswers()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        var way = new TaskCompletionSource();
        sam.Way = way.Task;

        await sam.Session.PressAsync(PartyCommandKind.Pause, null, Ct);

        Assert.Equal(["pause"], sam.Player.Commands);
        Assert.True(_table.Room!.State(sam.Id, 0).Playing);

        // The room still plays as far as this seat knows, which must not start the player again.
        _table.Clock.Advance(PartyRules.TickEvery * 2);
        Assert.Equal(["pause"], sam.Player.Commands);

        way.SetResult();
        await _table.SettleAsync();

        Assert.False(_table.Room.State(sam.Id, 0).Playing);
        Assert.Equal(["pause"], sam.Player.Commands);
    }

    [Fact]
    public async Task Press_ReachesTheOtherPlayers_WithoutATick()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);

        await anna.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        await _table.SettleAsync();
        Assert.Equal(["pause"], sam.Player.Commands);

        await sam.Session.PressAsync(PartyCommandKind.Seek, TimeSpan.FromSeconds(900), Ct);
        await _table.SettleAsync();
        Assert.Equal(["pause", "seek 900"], anna.Player.Commands);

        await anna.Session.PressAsync(PartyCommandKind.Play, null, Ct);
        await _table.SettleAsync();
        Assert.Equal(["pause", "seek 900", "play"], sam.Player.Commands);
        Assert.Equal(["pause", "seek 900", "play"], anna.Player.Commands);
    }

    [Theory]
    [InlineData("pause", "seek 900")]
    [InlineData("seek 900", "pause")]
    [InlineData("seek 500", "seek 900")]
    [InlineData("pause", "pause")]
    public async Task TwoPeoplePressingAtOnce_EndInTheSameState(string first, string second)
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var ways = places.Select(_ => new TaskCompletionSource()).ToArray();
        for (var i = 0; i < places.Length; i++) places[i].Way = ways[i].Task;

        // Neither knows of the other's press.
        await PressAsync(places[0], first);
        await PressAsync(places[1], second);
        await Wait.UntilAsync(() => places.All(place => place.Commands.Count == 1));
        var known = _table.Room!.Seq;
        ways[0].SetResult();
        await Wait.UntilAsync(() => _table.Room.Seq > known);
        ways[1].SetResult();
        await _table.PassAsync(TimeSpan.FromSeconds(2));

        // The room took the first one, and both players do what it says.
        var room = _table.Room.State(-1, _table.NowMs);
        Assert.Equal(first != "pause", room.Playing);
        foreach (var place in places)
        {
            var now = place.Player.Now!.Value;
            Assert.Equal(room.Playing, now.Playing);
            Assert.Equal(PartyFollower.ExpectedS(room, _table.NowMs), now.Position.TotalSeconds, tolerance: 0.5);
        }
    }

    // Dragging along the seek bar: the room gets the first place and the last, not each one between.
    [Fact]
    public async Task ManyPressesInARow_SendTheLastPlaceAlone()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        var way = new TaskCompletionSource();
        sam.Way = way.Task;

        for (var i = 1; i <= 10; i++)
            await sam.Session.PressAsync(PartyCommandKind.Seek, TimeSpan.FromSeconds(100 * i), Ct);
        await sam.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        way.SetResult();
        await _table.SettleAsync();

        Assert.Equal(1000, _table.Room!.State(-1, 0).PositionS);
        Assert.False(_table.Room.State(-1, 0).Playing);
        Assert.InRange(sam.Commands.Count, 2, 3);
        Assert.Equal(PartyCommandKind.Pause, sam.Commands[^1].Kind);
        Assert.Equal(11, sam.Player.Commands.Count);
    }

    [Fact]
    public async Task RefusedPause_IsUndone_WithNoSeek()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);
        var way = new TaskCompletionSource();
        anna.Way = way.Task;

        // The host takes the controls while the guest's press is on its way.
        await anna.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        await sam.Session.SetControlAsync(PartyControl.HostOnly);
        _table.Clock.Advance(TimeSpan.FromMilliseconds(80));
        way.SetResult();
        await _table.SettleAsync();

        Assert.True(_table.Room!.State(-1, 0).Playing);
        Assert.Equal(["pause", "play"], anna.Player.Commands);
        Assert.Empty(sam.Player.Commands);
    }

    // The sharing PC looks each press up in its own library, which can fail to be read.
    [Fact]
    public async Task PressThatBreaksOnItsWay_IsUndone_AndTheNextOneReachesTheRoom()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        sam.Way = Task.FromException(new IOException("The library can't be read."));

        await sam.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        await _table.SettleAsync();

        Assert.True(_table.Room!.State(sam.Id, 0).Playing);
        Assert.Equal(["pause", "play"], sam.Player.Commands);

        sam.Way = Task.CompletedTask;
        await sam.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        await _table.SettleAsync();

        Assert.False(_table.Room.State(sam.Id, 0).Playing);
        Assert.Equal(["pause", "play", "pause"], sam.Player.Commands);
    }

    [Fact]
    public async Task HostInControl_GuestCantSteer_AndAPressDoesNothing()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);
        Assert.True(anna.Session.CanSteer);
        await sam.Session.SetControlAsync(PartyControl.HostOnly);
        await _table.SettleAsync();

        Assert.True(sam.Session.CanSteer);
        Assert.False(anna.Session.CanSteer);
        await PressAsync(anna, "pause");
        await PressAsync(anna, "seek 900");
        await _table.SettleAsync();

        Assert.Empty(anna.Player.Commands);
        Assert.Empty(anna.Commands);
        Assert.Equal(PartyReconciler.HostOnlyNotice, anna.Session.Notice);
    }

    [Fact]
    public async Task BeforeStart_AndOutsideARoom_NobodySteers()
    {
        var sam = new PartyPlace(_table, 1, "Sam");
        Assert.False(sam.Session.CanSteer);
        await PressAsync(sam, "pause");

        Assert.Null(await sam.Session.StartAsync(PartyTable.FileId, Ct));
        Assert.False(sam.Session.CanSteer);
        await PressAsync(sam, "play");

        Assert.Empty(sam.Player.Commands);
        Assert.Null(sam.Session.Notice);
        await sam.Session.DisposeAsync();
    }

    [Fact]
    public async Task OutOfReach_ThePlayerIsThePersonsOwn_UntilTheRoomAnswers()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        sam.Unreachable = true;
        _table.Clock.Advance(PartyRules.StatusEvery);
        await _table.SettleAsync();
        Assert.True(sam.Session.OutOfSync);
        Assert.True(sam.Session.CanSteer);

        await PressAsync(sam, "pause");
        await _table.PassAsync(PartyRules.TickEvery * 2);
        Assert.Equal(["pause"], sam.Player.Commands);
        Assert.DoesNotContain(sam.Commands, c => c.Kind == PartyCommandKind.Pause);

        sam.Unreachable = false;
        await _table.PassAsync(PartyRules.TickEvery * 2);
        Assert.False(sam.Session.OutOfSync);
        Assert.Contains("play", sam.Player.Commands);
    }

    [Fact]
    public async Task WhileTheRoomWaits_PlayDoesNothing_AndPauseStillWorks()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var sam = places[0];
        _table.Change(places[1].Id, room =>
        {
            room.Report(places[1].Id, new PartyStatus(MemberState.Buffering, null), _table.NowMs - 4_000);
            room.Tick(_table.NowMs);
        });
        await _table.SettleAsync();
        Assert.Equal("Anna", sam.Session.State!.WaitingFor);
        sam.Player.Forget();

        await PressAsync(sam, "play");
        Assert.Empty(sam.Player.Commands);

        await PressAsync(sam, "pause");
        await _table.SettleAsync();
        Assert.Null(_table.Room!.State(-1, 0).WaitingFor);
    }

    // A seek in a stream can take the player seconds. The session goes on reporting, and the next press isn't kept waiting.
    [Fact]
    public async Task SlowPlayer_HoldsUpNothing()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        var never = new TaskCompletionSource();
        sam.Player.Taking = () => never.Task;
        var seek = sam.Session.PressAsync(PartyCommandKind.Seek, TimeSpan.FromSeconds(900), Ct);
        await _table.SettleAsync();
        var reports = sam.Reports.Count;

        await _table.PassAsync(PartyRules.StatusEvery);
        _ = sam.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        await _table.SettleAsync();

        Assert.False(seek.IsCompleted);
        Assert.True(sam.Reports.Count > reports);
        Assert.Equal(["seek 900", "pause"], sam.Player.Commands);
        Assert.False(_table.Room!.State(-1, 0).Playing);
        never.SetResult();
    }

    [Fact]
    public async Task TheBarsPlayAndPause_MoveThePlayerAsAPressDoes()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        var way = new TaskCompletionSource();
        sam.Way = way.Task;

        await sam.Session.SetPlayingAsync(false);

        Assert.Equal(["pause"], sam.Player.Commands);
        way.SetResult();
    }

    [Fact]
    public async Task ShortOfData_IsReportedAtOnce()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));

        sam.Player.Starve(true);
        await _table.SettleAsync();
        Assert.Equal(MemberState.Buffering, sam.Reports[^1].State);

        sam.Player.Starve(false);
        await _table.SettleAsync();
        Assert.Equal(MemberState.Playing, sam.Reports[^1].State);
    }

    [Fact]
    public async Task EndOfTheFile_EndsTheRoomAtOnce()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        await PressAsync(sam, "seek 5999");
        await _table.SettleAsync();

        sam.Player.Raise(new PlaybackEvent.Ended());
        await _table.SettleAsync();

        Assert.True(_table.Room!.State(-1, 0).Ended);
    }

    [Fact]
    public async Task OtherKinds_AreNoPresses()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sam.Session.PressAsync(PartyCommandKind.Next, null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => sam.Session.PressAsync(PartyCommandKind.Seek, null, Ct));
    }

    private static Task PressAsync(PartyPlace place, string what) => what switch
    {
        "play" => place.Session.PressAsync(PartyCommandKind.Play, null, Ct),
        "pause" => place.Session.PressAsync(PartyCommandKind.Pause, null, Ct),
        _ => place.Session.PressAsync(
            PartyCommandKind.Seek, TimeSpan.FromSeconds(double.Parse(what["seek ".Length..], CultureInfo.InvariantCulture)), Ct),
    };
}
