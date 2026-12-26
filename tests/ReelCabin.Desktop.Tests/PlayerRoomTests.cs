using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>Watch together in the player: who may press what, the card before the start, the chat and its bubbles.</summary>
public sealed class PlayerRoomTests
{
    [AvaloniaFact]
    public async Task BeforeTheStart_TheHostStartsTheRoom_FromTheCardInTheMiddle()
    {
        using var room = await OpenAsync(host: true, started: false);
        var rig = room.Film;
        var card = Card(rig)!;
        Assert.False(rig.View.Bottom.IsVisible);
        Assert.Contains("Anna", Words(card));
        Assert.DoesNotContain("Waiting to start", Words(card));
        rig.Press(PhysicalKey.Tab);
        Assert.True(card.StartButton.IsFocused);

        rig.Click(card.StartButton);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("command Start"));
        await room.ChangeAsync(r => r with { Started = true, Playing = true });
        Assert.Null(Card(rig));
        Assert.True(rig.View.Bottom.IsVisible);
        Assert.True(rig.View.IsFocused);
    }

    [AvaloniaFact]
    public async Task BeforeTheStart_AGuestWaits_AndCanWrite()
    {
        using var room = await OpenAsync(host: false, started: false);
        var rig = room.Film;
        var card = Card(rig)!;
        Assert.False(card.StartButton.IsVisible);
        Assert.Contains("Waiting to start", Words(card));
        rig.Click(card.ChatButton);
        Assert.NotNull(room.Pane);
        Assert.NotNull(Card(rig));
    }

    [AvaloniaFact]
    public async Task EveryPressGoesThroughTheRoom()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.Press(PhysicalKey.Space);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("command Pause"));
        rig.Press(PhysicalKey.ArrowRight);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("command Seek"));

        // One pace and one episode for everyone.
        Assert.False(rig.View.SpeedButton.IsVisible);
        Assert.False(rig.View.EpisodesButton.IsVisible);
        Assert.False(rig.View.NextButton.IsVisible);
        Assert.Null(rig.Model.HoldFast() ? "held" : null);
    }

    [AvaloniaFact]
    public async Task LockedByTheHost_APressSaysWhy_AndTheRestStillWorks()
    {
        using var room = await OpenAsync(host: false, change: r => r with { Control = PartyControl.HostOnly });
        var rig = room.Film;
        rig.MoveTo(300, 300);
        Assert.Contains("locked", rig.View.PlayButton.Classes);
        Assert.Equal(new TipText(PartyReconciler.HostOnlyNotice), ToolTip.GetTip(rig.View.PlayButton));
        foreach (var press in new Action[] { () => rig.Press(PhysicalKey.Space), () => rig.Click(rig.View.SkipBackButton), () => rig.Click(rig.View.Seek) })
        {
            press();
            Assert.Equal(PartyReconciler.HostOnlyNotice, rig.View.News.Text);
            Assert.True(rig.View.News.IsVisible);
            rig.Pass(2);
            rig.Pass(0.4);
            Assert.False(rig.View.News.IsVisible);
        }

        Assert.DoesNotContain(room.World.Parties.Calls, call => call.StartsWith("command", StringComparison.Ordinal));
        rig.Press(PhysicalKey.ArrowDown);
        Assert.Equal(95, rig.Model.Volume);
        Assert.True(rig.View.TracksButton.IsEnabled);
    }

    [AvaloniaFact]
    public async Task WaitingForSomeone_IsSaidUntilItIsOver()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.LetControlsGo();
        await room.ChangeAsync(r => r with { WaitingFor = "Anna" });
        await room.UntilAsync(() => rig.View.News.IsVisible);
        Assert.Equal("Waiting for Anna", rig.View.News.Text);
        rig.Pass(20);
        Assert.True(rig.View.News.IsVisible);
        await room.ChangeAsync(r => r with { WaitingFor = null });
        await room.UntilAsync(() =>
        {
            rig.Pass(0.4);
            return !rig.View.News.IsVisible;
        });
    }

    [AvaloniaFact]
    public async Task TheChat_TakesItsPlaceFromThePicture_AndIsGoneWhenClosed()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        Assert.True(rig.View.ChatButton.IsVisible);
        rig.Click(rig.View.ChatButton);
        Assert.True(room.Chat.IsOpen);
        Assert.Equal(320, rig.View.Side.Bounds.Width);
        Assert.Equal(1200 - 320, rig.View.Surface.Bounds.Width);
        Assert.True(rig.View.IsFocused);
        Assert.True(rig.View.TitleLine.TranslatePoint(new Point(rig.View.TitleLine.Bounds.Width, 0), rig.Window)!.Value.X <= 1200 - 320);

        // The chat stays when the controls hide.
        rig.LetControlsGo();
        Assert.False(rig.View.Overlay.IsVisible);
        Assert.NotNull(room.Pane);

        rig.Press(PhysicalKey.C);
        Assert.False(room.Chat.IsOpen);
        Assert.Null(rig.View.Side.Child);
        Assert.Equal(1200, rig.View.Surface.Bounds.Width);
    }

    [AvaloniaTheory]
    [InlineData(720, 1, 280, false)]
    [InlineData(720, 1.5, 480, true)]
    [InlineData(899, 1, 280, false)]
    [InlineData(1200, 1.5, 280, false)]
    [InlineData(640, 1, 640, true)]
    public async Task InANarrowWindow_TheChatIsNarrower_ThenCoversThePlayer(double width, double scale, double chat, bool covers)
    {
        using var room = await OpenAsync(width: width, height: 480, scale: scale);
        var rig = room.Film;
        rig.Press(PhysicalKey.C);
        Assert.Equal(chat, rig.View.Side.Bounds.Width, 0.5);
        Assert.Equal(covers, !rig.View.Area.IsEffectivelyVisible);
        Assert.Empty(Overflow.In(rig.View.Side));
        if (!covers) return;

        // Back and Escape close it, and the player goes on.
        rig.LetControlsGo();
        Assert.True(rig.View.Strip.IsVisible);
        var left = false;
        rig.View.CloseRequested += () => left = true;
        rig.Click(rig.View.BackButton);
        Assert.Null(room.Pane);
        rig.Press(PhysicalKey.C);
        rig.Press(PhysicalKey.Escape);
        Assert.Null(room.Pane);
        Assert.True(rig.View.Area.IsEffectivelyVisible);
        Assert.False(left);

        // A panel needs the place too.
        rig.Press(PhysicalKey.C);
        rig.Press(PhysicalKey.A);
        Assert.Null(room.Pane);
        Assert.NotEmpty(rig.View.PanelLayer.Children);
    }

    [AvaloniaFact]
    public async Task WhileAMessageIsWritten_KeysAreLetters()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.Press(PhysicalKey.Enter);
        var box = room.Pane!.Box;
        Assert.True(box.IsFocused);
        foreach (var key in new[] { PhysicalKey.Space, PhysicalKey.M, PhysicalKey.C, PhysicalKey.F, PhysicalKey.ArrowUp }) rig.Press(key);
        rig.Window.KeyTextInput("mum, wait");
        rig.Settle();
        Assert.Equal("mum, wait", room.Chat.Draft);
        Assert.Equal(100, rig.Model.Volume);
        Assert.NotNull(room.Pane);

        rig.LetControlsGo(); // they aren't in use
        Assert.False(rig.View.Overlay.IsVisible);

        rig.Press(PhysicalKey.Enter);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("say mum, wait"));
        Assert.True(box.IsFocused);
        Assert.Equal("", room.Chat.Draft);
        Assert.DoesNotContain(room.World.Parties.Calls, call => call.StartsWith("command", StringComparison.Ordinal));

        rig.Window.KeyTextInput("no");
        rig.Press(PhysicalKey.Escape);
        Assert.Equal("", room.Chat.Draft);
        Assert.True(box.IsFocused);
        rig.Press(PhysicalKey.Escape);
        Assert.True(rig.View.IsFocused);
        Assert.NotNull(room.Pane);
        rig.Press(PhysicalKey.Space);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("command Pause"));
    }

    [AvaloniaFact]
    public async Task AMessageThatWasNotSent_ComesBack_WithTheReason()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.Press(PhysicalKey.Enter);
        room.World.Parties.Refusal = SayOutcome.TooFast;
        rig.Window.KeyTextInput("again");
        rig.Click(room.Pane!.SendButton);
        await room.UntilAsync(() => room.Chat.HasProblem);
        Assert.Equal("again", room.Pane!.Box.Text);
        rig.Settle();
        Assert.Equal(5, room.Pane.Box.CaretIndex);
        var drawn = room.Pane.Box.GetVisualDescendants().OfType<TextPresenter>().Single();
        Assert.Equal((5, "again"), (drawn.CaretIndex, drawn.Text));
        Assert.True(room.Pane!.Box.IsFocused);
        Assert.Contains(PartyChatViewModel.TooFastText, Words(room.Pane!));
    }

    [AvaloniaFact]
    public async Task TheChatFollowsTheNewestMessage_UnlessTheReaderWentUp()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        for (var i = 0; i < 40; i++) await room.World.Parties.WriteAsync($"Message {i}", 5, "Anna");
        await room.UntilAsync(() => room.Chat.Lines.Count == 41);
        rig.Press(PhysicalKey.C);
        var scroll = room.Pane!.Scroll;
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.Equal(End(scroll), scroll.Offset.Y, 1.0);

        await room.HearAsync("One more");
        Assert.Equal(End(scroll), scroll.Offset.Y, 1.0);
        rig.Window.Height = 600;
        rig.Settle();
        Assert.Equal(End(scroll), scroll.Offset.Y, 1.0);

        scroll.Offset = new Vector(0, 100);
        rig.Settle();
        await room.HearAsync("And another");
        Assert.Equal(100, scroll.Offset.Y, 1.0);

        static double End(ScrollViewer scroll) => scroll.Extent.Height - scroll.Viewport.Height;
    }

    [AvaloniaFact]
    public async Task Bubbles_ShowOverThePictureUntilTheirTimeIsOver_AndNotBesideTheOpenChat()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.LetControlsGo();
        await room.HearAsync("Is that the same bridge?");
        Assert.Equal(["Anna\u2002Is that the same bridge?"], Bubbles(rig));
        Assert.False(rig.View.Overlay.IsVisible);
        rig.MoveTo(300, 300);
        Assert.True(rig.View.ChatDot.IsVisible);
        Assert.Equal("Chat, 1 unread", AutomationProperties.GetName(rig.View.ChatButton));

        rig.Pass(10);
        rig.Pass(0.4);
        Assert.Empty(Bubbles(rig));

        await room.HearAsync("It is");
        rig.Press(PhysicalKey.C);
        Assert.Empty(Bubbles(rig));
        Assert.False(rig.View.ChatDot.IsVisible);
        await room.HearAsync("Look at the lamps");
        Assert.Empty(Bubbles(rig));
    }

    [AvaloniaFact]
    public async Task TheRoomsButtons_AreTheRooms()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.Press(PhysicalKey.C);
        var pane = room.Pane!;
        Assert.Contains("Playback: Anyone", Words(pane));
        rig.Click(pane.ControlButton);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("control HostOnly"));
        await room.ChangeAsync(r => r with { Control = PartyControl.HostOnly, WaitingFor = "Anna" });
        await room.UntilAsync(() => Words(pane).Contains("Playback: Host only"));
        Assert.Empty(Overflow.In(rig.View.Side));
        rig.Click(pane.ContinueButton);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("command Continue"));

        rig.Click(pane.LeaveButton);
        await room.UntilAsync(() => room.World.Parties.Calls.Contains("leave r1") && room.Pane is null);
        Assert.False(rig.View.ChatButton.IsVisible);
        Assert.Equal(1200, rig.View.Surface.Bounds.Width);
        Assert.True(rig.Model.IsOpen);
    }

    [AvaloniaFact]
    public async Task TheKeyboardGoesFromTheRow_ThroughTheChat_ToBack()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.Press(PhysicalKey.C);
        var pane = room.Pane!;
        rig.View.FullScreenButton.Focus(NavigationMethod.Tab);
        foreach (var next in new Control[] { pane.ControlButton, pane.LeaveButton, pane.Box, rig.View.BackButton })
        {
            rig.Press(PhysicalKey.Tab);
            Assert.True(next.IsFocused, next.Name);
        }
    }

    [AvaloniaFact]
    public async Task TheChatIsStillOpen_WhenTheFilmComesBackFromTheMiniPlayer()
    {
        using var room = await OpenAsync();
        var rig = room.Film;
        rig.Press(PhysicalKey.C);
        rig.View.Hide();
        rig.Settle();
        Assert.False(room.Chat.IsOpen);
        Assert.Null(rig.View.Side.Child);
        rig.View.Show(null);
        rig.Settle();
        Assert.True(room.Chat.IsOpen);
        Assert.NotNull(room.Pane);
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TheRoomWindow_OpensByItself_OnlyForAnotherPlayer(bool playsHere, bool opens)
    {
        var world = new PartyWorld(new ActivityHub());
        var opened = 0;
        var asked = 0;
        new RoomOpener(world.Bar, () =>
        {
            Interlocked.Increment(ref asked);
            return playsHere;
        }, () => opened++).Listen();
        world.Parties.Room = PartyWorld.Room();
        await world.Bar.JoinRoomAsync("r1");
        await Ui.WaitUntil(() => world.Bar.IsVisible && Volatile.Read(ref asked) == 1);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Ui.Flush();
        Assert.Equal(opens ? 1 : 0, opened);
    }

    private static async Task<RoomRig> OpenAsync(
        bool host = true, bool started = true, double width = 1200, double height = 760, double scale = 1, Func<PartyState, PartyState>? change = null)
    {
        var room = new RoomRig(width, height);
        room.Film.View.Resources["UiScale"] = scale;
        var state = PartyWorld.Room(host) with { Started = started, Playing = started };
        await room.JoinAsync(change?.Invoke(state) ?? state);
        await room.Film.LoadAsync();
        return room;
    }

    private static LobbyCard? Card(FilmRig rig) => rig.View.Centre.Children.OfType<LobbyCard>().SingleOrDefault();

    private static List<string?> Words(Control part) =>
        part.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();

    private static List<string> Bubbles(FilmRig rig) => rig.View.Area.Children.OfType<ChatBubbles>()
        .SelectMany(bubbles => bubbles.Children.OfType<Border>())
        .Select(b => (TextBlock)b.Child!).Select(t => t.Inlines is { Count: > 0 } parts ? parts.Text ?? "" : t.Text ?? "").ToList();
}
