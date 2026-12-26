using System.Text.Json;
using ReelCabin.Core.Party;
using ReelCabin.Core.Tests.Support;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Party;

/// <summary>What each member's session hears of the room's chat.</summary>
public sealed class PartyChatTests : IAsyncDisposable
{
    private readonly PartyTable _table = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A room whose chat is Server when this device comes in, and what its steps tell the device.</summary>
    private sealed record Case(string Name, IReadOnlyList<PartyMessage> Server, IReadOnlyList<Step> Steps);

    /// <summary>The server pushes Push, with Server being its chat from then on. Shown and Asked: ids, and requests so far.</summary>
    private sealed record Step(IReadOnlyList<PartyMessage> Push, IReadOnlyList<long> Shown, int Asked, IReadOnlyList<PartyMessage>? Server);

    // The Android app's PartyChatTest runs the same cases.
    [Fact]
    public async Task EverySharedCasePasses()
    {
        var path = Path.GetFullPath(Path.Combine(SourceTree.ProjectDirectory, "..", "fixtures", "party-chat", "catching-up.json"));
        var cases = JsonElement.Parse(await File.ReadAllTextAsync(path, Ct)).GetProperty("cases")
            .Deserialize<List<Case>>(JsonSerializerOptions.Web)!;
        Assert.NotEmpty(cases);

        foreach (var (name, atFirst, steps) in cases)
        {
            var server = atFirst;
            var asked = 0;
            var chat = new PartyChat((_, after, _) =>
            {
                Interlocked.Increment(ref asked);
                return Task.FromResult<IReadOnlyList<PartyMessage>?>([.. server.Where(line => line.Id > after)]);
            }, TimeProvider.System);
            chat.Open(Room(atFirst[^1].Id), Ct);
            await ShowsAsync(chat, [.. atFirst.Select(line => line.Id)], name);

            for (var i = 0; i < steps.Count; i++)
            {
                server = steps[i].Server ?? server;
                chat.Take(new PartyLines("r1", steps[i].Push), Ct);
                await ShowsAsync(chat, steps[i].Shown, $"{name}, step {i}");
                Assert.True(steps[i].Asked == Volatile.Read(ref asked), $"{name}, step {i}: asked {asked} times");
            }
        }
    }

    private static PartyState Room(long lastMessageId) =>
        new PartyRoom("r1", new PartyFile(10, 20, "The Film", 6000), new PartySeat(1, 1, "Sam"), 0, 0).State(1, 0) with { LastMessageId = lastMessageId };

    private static Task ShowsAsync(PartyChat chat, IReadOnlyList<long> ids, string where) =>
        Wait.UntilAsync(() => chat.State!.Messages.Select(line => line.Id).SequenceEqual(ids), because: $"{where} shows {string.Join(", ", ids)}");

    public ValueTask DisposeAsync() => _table.DisposeAsync();

    [Fact]
    public async Task EveryoneHasTheSameLines_InTheSameOrder()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);

        Assert.Equal(SayOutcome.Said, await anna.Session.SayAsync("Hi", Ct));
        await anna.Session.PressAsync(PartyCommandKind.Pause, null, Ct);
        await _table.SettleAsync();
        Assert.Equal(SayOutcome.Said, await sam.Session.SayAsync("Wait", Ct));

        await HasAllAsync(sam);
        await HasAllAsync(anna);
        Assert.Equal(["Hi", "Anna paused", "Wait"], anna.Session.Chat.State!.Messages.TakeLast(3).Select(line => line.Text));
    }

    // Anna joins later: what was said before is there, once.
    [Fact]
    public async Task SomeoneWhoJoins_GetsWhatWasSaid()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        await places[1].Session.LeaveAsync();
        Assert.Null(places[1].Session.Chat.State);
        await places[0].Session.SayAsync("Where is Anna?", Ct);

        Assert.Null(await places[1].Session.JoinAsync(_table.Room!.Id, Ct));

        await HasAllAsync(places[1]);
        Assert.Equal(_table.Room!.LastMessageId, places[1].Session.Chat.State!.HistoryEnd);
        Assert.Contains(places[1].Session.Chat.State!.Messages, line => line.Text == "Where is Anna?");
    }

    [Fact]
    public async Task LinesThatGotLost_AreCaughtUpWith_WithNoGapsOrRepeats()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);
        await HasAllAsync(anna);

        // The next line shows the gap.
        anna.Deaf = true;
        await sam.Session.SayAsync("One", Ct);
        await sam.Session.SayAsync("Two", Ct);
        anna.Deaf = false;
        await sam.Session.SayAsync("Three", Ct);
        await HasAllAsync(anna);

        // With no next line, the room's state does.
        anna.Deaf = true;
        await sam.Session.SayAsync("Four", Ct);
        anna.Deaf = false;
        await _table.PassAsync(PartyRules.StatusEvery + TimeSpan.FromSeconds(2));
        await HasAllAsync(anna);
    }

    [Fact]
    public async Task ServerOutOfReach_IsCaughtUpWithAfterwards()
    {
        var places = await _table.StartedAsync("Sam", "Anna");
        var (sam, anna) = (places[0], places[1]);
        anna.Unreachable = true;
        await _table.PassAsync(PartyRules.StatusEvery);
        Assert.Equal(SayOutcome.Unreachable, await anna.Session.SayAsync("Hello?", Ct));
        await sam.Session.SayAsync("Anna is gone", Ct);

        anna.Unreachable = false;
        await _table.PassAsync(PartyRules.StatusEvery + TimeSpan.FromSeconds(2));

        await HasAllAsync(anna);
    }

    [Fact]
    public async Task OutsideARoom_ThereIsNoChat()
    {
        var sam = Assert.Single(await _table.StartedAsync("Sam"));
        await HasAllAsync(sam);

        await sam.Session.LeaveAsync();

        Assert.Null(sam.Session.Chat.State);
        Assert.Equal(SayOutcome.NotSeated, await sam.Session.SayAsync("Hi", Ct));
    }

    private Task HasAllAsync(PartyPlace place) =>
        Wait.UntilAsync(() => place.Session.Chat.State?.Messages.SequenceEqual(_table.Room!.Messages(0)) == true);
}
