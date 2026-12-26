using Avalonia.Headless.XUnit;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class PartyChatViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-chat-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly PartyWorld _w;
    private readonly SettingsStore _settings;
    private readonly PartyChatViewModel _chat;

    public PartyChatViewModelTests()
    {
        _w = new PartyWorld(_hub);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _chat = new PartyChatViewModel(_w.Session, _w.Bar, _settings, _hub, _w.Clock);
    }

    public void Dispose()
    {
        _chat.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task JoinAsync(params string[] saidBefore)
    {
        _w.Parties.Room = PartyWorld.Room(host: false);
        await _w.Parties.WriteAsync("Anna opened the room", from: 5);
        foreach (var text in saidBefore) await _w.Parties.WriteAsync(text, 5, "Anna");
        await _w.Bar.JoinRoomAsync("r1");
        await Ui.WaitUntil(() => _chat.Lines.Count == 1 + saidBefore.Length);
    }

    private async Task HearAsync(string text, int from = 5, string? name = "Anna", long? replaces = null)
    {
        await _w.Parties.WriteAsync(text, from, name, replaces);
        await Ui.WaitUntil(() => _chat.Lines is [.., var last] && last.Text == text);
    }

    private IEnumerable<string> Bubbles => _chat.Bubbles.Select(line => line.Text);

    [AvaloniaFact]
    public async Task Lines_AreTheRooms_AndGoWithIt()
    {
        Assert.False(_chat.IsAvailable);
        await JoinAsync("Hi");
        await HearAsync("Anna paused", name: null);

        Assert.True(_chat.IsAvailable);
        Assert.Equal([(null, "Anna opened the room"), ("Anna", "Hi"), (null, "Anna paused")], _chat.Lines.Select(line => (line.Name, line.Text)));
        Assert.Equal(["Anna opened the room", "Anna: Hi", "Anna paused"], _chat.Lines.Select(line => line.Spoken));
        Assert.Equal([true, false, true], _chat.Lines.Select(line => line.IsEvent));

        // The name goes above the first of a writer's lines in a row.
        await HearAsync("Back in a minute");
        await HearAsync("Or two");
        Assert.Equal([false, true, false, true, false], _chat.Lines.Select(line => line.ShowsName));

        await _w.Bar.LeaveCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => !_chat.IsAvailable);
        Assert.Empty(_chat.Lines);
        Assert.Empty(_chat.Bubbles);
        Assert.False(_chat.HasUnread);
    }

    // A server from before the chat numbers no lines.
    [AvaloniaFact]
    public async Task OlderServer_HasNoChat()
    {
        _w.Parties.Room = PartyWorld.Room(host: false);
        await _w.Bar.JoinRoomAsync("r1");
        await Ui.WaitUntil(() => _w.Bar.IsVisible);

        _chat.Draft = "Hi";
        Assert.False(_chat.IsAvailable);
        Assert.False(_chat.SendCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Unread_CountsWhatOthersWrote_SinceTheChatWasOpen()
    {
        await JoinAsync("Hi");
        Assert.Equal((0, "Chat"), (_chat.Unread, _chat.Label));

        await HearAsync("Anna paused", name: null);
        await HearAsync("Back in a minute");
        await HearAsync("Mine from before", from: PartyWorld.Me, name: "Owner");
        await HearAsync("Back");
        Assert.Equal((2, "Chat, 2 unread"), (_chat.Unread, _chat.Label));

        _chat.IsOpen = true;
        Assert.False(_chat.HasUnread);
        await HearAsync("Ready?");
        Assert.False(_chat.HasUnread);

        _chat.IsOpen = false;
        Assert.False(_chat.HasUnread);
        await HearAsync("Go");
        Assert.Equal(1, _chat.Unread);
    }

    [AvaloniaFact]
    public async Task Bubbles_AreTheNewestThree_ForAFewSeconds()
    {
        await JoinAsync("Hi");
        Assert.Empty(_chat.Bubbles);

        await HearAsync("One");
        await HearAsync("Two");
        await HearAsync("Anna paused", name: null);
        await HearAsync("Owner resumed", from: PartyWorld.Me, name: null);
        Assert.Equal(["One", "Two", "Anna paused"], Bubbles);

        _w.Clock.Advance(TimeSpan.FromSeconds(4));
        await HearAsync("Four");
        Assert.Equal(["Two", "Anna paused", "Four"], Bubbles);

        _w.Clock.Advance(TimeSpan.FromSeconds(3));
        await Ui.WaitUntil(() => Bubbles.SequenceEqual(["Four"]));
        _w.Clock.Advance(TimeSpan.FromSeconds(4));
        await Ui.WaitUntil(() => _chat.Bubbles.Count == 0);
    }

    [AvaloniaFact]
    public async Task Bubble_OfAReplacedLine_GoesWithIt()
    {
        await JoinAsync();
        await HearAsync("Anna went to 10:00", name: null);
        await HearAsync("Anna went to 10:10", name: null, replaces: _chat.Lines[^1].Id);

        Assert.Equal(["Anna went to 10:10"], Bubbles);
        Assert.Equal(["Anna opened the room", "Anna went to 10:10"], _chat.Lines.Select(line => line.Text));
    }

    [AvaloniaFact]
    public async Task Bubbles_StayAway_WhileTheChatIsOpenOrTheyAreOff()
    {
        await JoinAsync();
        await HearAsync("One");
        _chat.IsOpen = true;
        Assert.Empty(_chat.Bubbles);
        await HearAsync("Two");
        Assert.Empty(_chat.Bubbles);

        _chat.IsOpen = false;
        await HearAsync("Three");
        Assert.Equal(["Three"], Bubbles);

        await _chat.ToggleBubblesCommand.ExecuteAsync(null);
        Assert.Empty(_chat.Bubbles);
        Assert.False(_settings.Load().ChatBubbles);
        await HearAsync("Four");
        Assert.Empty(_chat.Bubbles);

        // A change made elsewhere counts too, and what came meanwhile stays unseen.
        _settings.Update(s => s with { ChatBubbles = true });
        await Ui.WaitUntil(() => _chat.ShowBubbles);
        await HearAsync("Five");
        Assert.Equal(["Five"], Bubbles);
    }

    [AvaloniaFact]
    public async Task Send_EmptiesTheBox_AndTheLineIsThere()
    {
        await JoinAsync();
        Assert.False(_chat.SendCommand.CanExecute(null));
        _chat.Draft = "Hello";
        await _chat.SendCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => _chat.Lines.Count == 2);

        Assert.Equal("", _chat.Draft);
        Assert.Equal(("Hello", true), (_chat.Lines[^1].Text, _chat.Lines[^1].Mine));
        Assert.Empty(_chat.Bubbles);
        Assert.False(_chat.HasUnread);
        Assert.Contains("say Hello", _w.Parties.Calls);
    }

    [AvaloniaTheory]
    [InlineData(SayOutcome.TooFast, PartyChatViewModel.TooFastText)]
    [InlineData(SayOutcome.BadText, PartyChatViewModel.BadTextText)]
    [InlineData(SayOutcome.Unreachable, PartyChatViewModel.NotSentText)]
    public async Task Refused_TheTextComesBack_WithTheReason(SayOutcome refusal, string reason)
    {
        await JoinAsync();
        _w.Parties.Refusal = refusal;
        _chat.Draft = "Hello";
        await _chat.SendCommand.ExecuteAsync(null);

        Assert.Equal(("Hello", reason), (_chat.Draft, _chat.Problem));
        _chat.Draft = "Hello!";
        Assert.Null(_chat.Problem);
    }

    [AvaloniaFact]
    public async Task Room_SaysWhoIsBuffering()
    {
        await JoinAsync();
        await _w.Parties.ChangeAsync(s => s with { Members = [s.Members[0], s.Members[1] with { State = MemberState.Buffering }] });
        await Ui.WaitUntil(() => _chat.Room.People[1].IsBuffering);

        Assert.False(_chat.Room.People[0].IsBuffering);
    }
}
