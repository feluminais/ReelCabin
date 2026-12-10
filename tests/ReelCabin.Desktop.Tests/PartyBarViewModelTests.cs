using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class PartyBarViewModelTests
{
    private readonly ActivityHub _hub = new();
    private readonly PartyWorld _w;

    public PartyBarViewModelTests() => _w = new PartyWorld(_hub);

    private PartyBarViewModel Bar => _w.Bar;

    private async Task HostAsync(Func<PartyState, PartyState>? state = null)
    {
        _w.Parties.Room = state is null ? PartyWorld.Room() : state(PartyWorld.Room());
        await Bar.StartRoomAsync(10);
        await Ui.WaitUntil(() => Bar.IsVisible);
    }

    private async Task GuestAsync(Func<PartyState, PartyState>? state = null)
    {
        _w.Parties.Room = state is null ? PartyWorld.Room(host: false) : state(PartyWorld.Room(host: false));
        await Bar.JoinRoomAsync("r1");
        await Ui.WaitUntil(() => Bar.IsVisible);
    }

    private async Task ChangeAsync(Func<PartyState, PartyState> change, Func<bool> until)
    {
        await _w.Parties.ChangeAsync(change);
        await Ui.WaitUntil(until);
    }

    private (bool Start, bool Continue, bool Next, bool Control) Buttons() =>
        (Bar.ShowStart, Bar.ShowContinue, Bar.ShowNextEpisode, Bar.CanChangeControl);

    [AvaloniaFact]
    public async Task Bar_ShowsOnlyInASession_WithTheTitleAndWhoIsIn()
    {
        Assert.False(Bar.IsVisible);

        await HostAsync();

        Assert.Equal("Dune", Bar.Title);
        Assert.Equal([("Owner", "Ready"), ("Anna", "Loading")], Bar.People.Select(p => (p.Name, p.StateText)));
        Assert.Null(Bar.StatusText);
        Assert.Contains("create 10", _w.Parties.Calls);
    }

    [AvaloniaTheory]
    [InlineData(MemberState.Loading, "Loading")]
    [InlineData(MemberState.Ready, "Ready")]
    [InlineData(MemberState.Playing, "Playing")]
    [InlineData(MemberState.Buffering, "Buffering")]
    [InlineData(MemberState.Ended, "Finished")]
    public async Task MemberStates_ReadAsWords(MemberState state, string text)
    {
        await HostAsync(s => s with { Members = [s.Members[0] with { State = state }] });

        Assert.Equal(text, Assert.Single(Bar.People).StateText);
    }

    [AvaloniaFact]
    public async Task Host_BeforeStart_HasStartAndTheControlButton()
    {
        await HostAsync();

        Assert.Equal((true, false, false, true), Buttons());
        Assert.Equal("Anyone", Bar.ControlText);
    }

    [AvaloniaFact]
    public async Task Host_DuringAHold_HasContinue()
    {
        await HostAsync(s => s with { Started = true, Playing = true });
        Assert.Equal((false, false, false, true), Buttons());

        await ChangeAsync(s => s with { Playing = false, WaitingFor = "Anna" }, () => Bar.ShowContinue);

        Assert.Equal((false, true, false, true), Buttons());
        Assert.Equal("Waiting for Anna", Bar.StatusText);
    }

    [AvaloniaFact]
    public async Task Host_AtTheEndOfAnEpisode_HasNextEpisode()
    {
        await HostAsync(s => s with { Started = true, Playing = true });

        await ChangeAsync(s => s with { Playing = false, Ended = true, CanMoveOn = true }, () => Bar.ShowNextEpisode);

        Assert.Equal((false, false, true, true), Buttons());
    }

    // The room says when there is nowhere to move on to: a film, the last episode, or a next one gone from disk.
    [AvaloniaFact]
    public async Task Next_OnTheLastEpisode_HidesTheButton()
    {
        await HostAsync(s => s with { Started = true, Playing = true });

        await ChangeAsync(s => s with { Playing = false, Ended = true, CanMoveOn = false, Members = [s.Members[0] with { State = MemberState.Ended }] },
            () => Bar.People[0].StateText == "Finished");

        Assert.Equal((false, false, false, true), Buttons());
    }

    [AvaloniaFact]
    public async Task GuestSeesControlAsText()
    {
        await GuestAsync(s => s with { Control = PartyControl.HostOnly });

        Assert.Equal((false, false, false, false), Buttons());
        Assert.Equal("Host only", Bar.ControlText);

        // Whatever the room does, a guest has no host button.
        await ChangeAsync(s => s with { Started = true, WaitingFor = "Anna" }, () => Bar.StatusText == "Waiting for Anna");
        Assert.Equal((false, false, false, false), Buttons());
        await ChangeAsync(s => s with { WaitingFor = null, Ended = true, CanMoveOn = true }, () => Bar.StatusText is null);
        Assert.Equal((false, false, false, false), Buttons());
    }

    [AvaloniaFact]
    public async Task TheHostRoleComingHere_BringsTheHostsButtons()
    {
        await GuestAsync();

        // Anna left, and this device was in longest.
        await ChangeAsync(s => s with { Members = [s.Members[0] with { IsHost = true }] }, () => Bar.CanChangeControl);

        Assert.Equal((true, false, false, true), Buttons());
        Assert.Equal(("Owner", "Ready"), Bar.People.Select(p => (p.Name, p.StateText)).Single());
    }

    [AvaloniaFact]
    public async Task Leave_HidesTheBar()
    {
        await HostAsync();

        await Bar.LeaveCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => !Bar.IsVisible);

        Assert.Contains("leave r1", _w.Parties.Calls);
        Assert.Null(_w.Session.State);
        Assert.Empty(Bar.People);
        Assert.Equal((false, false, false, false), Buttons());
    }

    [AvaloniaFact]
    public async Task TheRoomGoing_HidesTheBar()
    {
        await HostAsync();

        _w.Parties.Room = null;
        await _w.Parties.RaiseChangedAsync();

        await Ui.WaitUntil(() => !Bar.IsVisible);
    }

    [Fact]
    public void StatusText_PrefersOutOfSync_ThenWaiting_ThenTheNotice()
    {
        const string Notice = "Only the host can control playback";
        var waiting = PartyWorld.Room() with { WaitingFor = "Anna" };
        var calm = PartyWorld.Room();

        Assert.Equal("Out of sync. Reconnecting.", PartyBarViewModel.StatusOf(waiting, Notice, outOfSync: true));
        Assert.Equal("Waiting for Anna", PartyBarViewModel.StatusOf(waiting, Notice, outOfSync: false));
        Assert.Equal(Notice, PartyBarViewModel.StatusOf(calm, Notice, outOfSync: false));
        Assert.Null(PartyBarViewModel.StatusOf(calm, null, outOfSync: false));
    }

    [AvaloniaFact]
    public async Task OutOfSync_SaysSo_AndTheHostsButtonsWait()
    {
        await HostAsync();
        Assert.True(Bar.StartCommand.CanExecute(null));

        _w.Parties.Unreachable = true;
        await _w.Parties.RaiseChangedAsync();
        await Ui.WaitUntil(() => Bar.StatusText == "Out of sync. Reconnecting.");

        Assert.True(Bar.IsVisible);
        Assert.False(Bar.StartCommand.CanExecute(null));
        Assert.False(Bar.ToggleControlCommand.CanExecute(null));
        Assert.True(Bar.LeaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task HostButtons_SendTheirCommands()
    {
        await HostAsync();

        await Bar.StartCommand.ExecuteAsync(null);
        await Bar.ContinueCommand.ExecuteAsync(null);
        await Bar.NextEpisodeCommand.ExecuteAsync(null);
        await Bar.ToggleControlCommand.ExecuteAsync(null);

        Assert.Equal(["command Start", "command Continue", "command Next", "control HostOnly"],
            _w.Parties.Calls.Where(c => c.StartsWith("command", StringComparison.Ordinal) || c.StartsWith("control", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task ToggleControl_SwitchesToTheOtherOne()
    {
        await HostAsync(s => s with { Control = PartyControl.HostOnly });
        Assert.Equal("Host only", Bar.ControlText);

        await Bar.ToggleControlCommand.ExecuteAsync(null);

        Assert.Contains("control Anyone", _w.Parties.Calls);
    }

    [AvaloniaFact]
    public async Task ACommandThatCantReachTheServer_LeavesTheBarOutOfSync()
    {
        await HostAsync();
        _w.Parties.Unreachable = true;

        await Bar.StartCommand.ExecuteAsync(null);

        await Ui.WaitUntil(() => Bar.StatusText == "Out of sync. Reconnecting.");
        Assert.True(Bar.IsVisible);
    }

    [AvaloniaFact]
    public async Task Refused_LogsTheReasonAsAWarning_AndShowsNoBar()
    {
        _w.Playback.CanControlChosenPlayer = false;

        await Bar.StartRoomAsync(10);
        Ui.Flush();

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal((ActivityLevel.Warning, PartySession.ChoosePlayerReason), (entry.Level, entry.Message));
        Assert.False(Bar.IsVisible);
    }

    [AvaloniaFact]
    public async Task ARoomThatIsGone_ShowsAWarningAndNoBar()
    {
        _w.Parties.Room = null;

        await Bar.JoinRoomAsync("r1");
        Ui.Flush();

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal((ActivityLevel.Warning, "This room is no longer available."), (entry.Level, entry.Message));
        Assert.False(Bar.IsVisible);
    }

    [AvaloniaFact]
    public async Task ASecondStart_WhileTheFirstIsEntering_IsIgnored()
    {
        _w.Parties.Room = PartyWorld.Room();
        var gate = new TaskCompletionSource<Core.Players.IControllablePlayer?>();
        _w.Playback.ControlledGate = gate.Task;

        var first = Bar.StartRoomAsync(10);
        await Ui.WaitUntil(() => _w.Playback.ControlledPlays.Count == 1);
        await Bar.StartRoomAsync(10);
        gate.SetResult(_w.Playback.ControlledPlayer);
        await first;

        Assert.Single(_w.Parties.Calls, c => c.StartsWith("create", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Changed_AfterTheBarIsDisposed_ChangesNothing()
    {
        await HostAsync();
        Bar.Dispose();

        await _w.Session.LeaveAsync();
        await Task.Delay(50);
        Ui.Flush();

        Assert.True(Bar.IsVisible);
    }

    [AvaloniaFact]
    public async Task View_TakesNoSpaceWhenHidden()
    {
        var view = new PartyBar { DataContext = Bar };
        var window = new Window { Width = 500, Height = 300, Content = new DockPanel { LastChildFill = false, Children = { view } } };
        DockPanel.SetDock(view, Dock.Top);
        window.Show();
        Ui.Flush();
        Assert.Equal(0, view.Bounds.Height);

        await HostAsync();
        Ui.Flush();

        Assert.True(view.Bounds.Height > 0);
        var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content).ToList();
        Assert.Equal(["Watch together"], buttons);
        window.Close();
    }

    [AvaloniaFact]
    public async Task View_AGuestsControlIsALabel()
    {
        var window = new PartyWindow { DataContext = Bar };
        window.Show();

        await GuestAsync();
        Ui.Flush();

        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content);
        Assert.Contains("Leave", buttons);
        Assert.DoesNotContain("Playback controls: Anyone", buttons);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Playback controls: Anyone");
        window.CloseWithLibrary();
    }

    [AvaloniaFact]
    public async Task RoomWindowOpensIndependentlyAndLoadsDetailsOnDemand()
    {
        var now = PartyWorld.Room().NowMs;
        _w.Parties.Details = new PartyDetails(6840, [new PartyMemberStats(5, 129.3, -2.4, now, "Phone")],
            3, [new PartyActivity(now, "Anna started buffering"), new PartyActivity(now, "Owner started playback")], [5], []);
        await HostAsync(s => s with { Started = true, Playing = true, PositionS = 132, WaitingFor = null });
        Assert.Empty(Bar.Activity);

        var library = new Window { Content = new PartyBar { DataContext = Bar } };
        var room = new PartyWindow { DataContext = Bar };
        Bar.OpenWindowRequested += () => room.Present(activate: true);
        library.Show();

        try
        {
            Bar.OpenWindowCommand.Execute(null);
            await Ui.WaitUntil(() => Bar.HasActivity);
            library.Hide();
            Assert.True(room.IsVisible);
            Assert.Equal("Playing", Bar.PlaybackState);
            Assert.True(Bar.HasDuration);
            var anna = Assert.Single(Bar.People, person => person.Name == "Anna");
            Assert.Contains("behind", anna.Stats, StringComparison.Ordinal);
            Assert.True(anna.CanModerate);

            Ui.Flush();
            if (Environment.GetEnvironmentVariable("REELCABIN_PARTY_SCREENSHOT") is { } path)
            {
                var variant = room.RequestedThemeVariant;
                try
                {
                    room.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                    Ui.Flush();
                    using var frame = Assert.IsAssignableFrom<Bitmap>(room.CaptureRenderedFrame());
                    frame.Save(path, PngBitmapEncoderOptions.Default);
                }
                finally
                {
                    room.RequestedThemeVariant = variant;
                }
            }
            var manage = Assert.Single(room.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Equals(b.Content, "⋯"));
            manage.Flyout!.ShowAt(manage);
            Ui.Flush();
            var block = Assert.Single(((MenuFlyout)manage.Flyout).Items.OfType<MenuItem>(), m => Equals(m.Header, "Block from room"));
            Assert.Same(anna.BlockCommand, block.Command);
            manage.Flyout.Hide();
            await anna.TogglePlaybackCommand.ExecuteAsync(null);
            Assert.Contains($"moderate {anna.Id} RestrictPlayback", _w.Parties.Calls);

            room.Close();
            Assert.False(room.IsVisible);
            Assert.True(Bar.IsVisible);
        }
        finally
        {
            room.CloseWithLibrary();
            library.Close();
        }
    }

    [AvaloniaFact]
    public void View_WithNoBar_TakesNoSpace()
    {
        var view = new PartyBar { DataContext = null };
        var window = new Window { Width = 500, Height = 300, Content = new DockPanel { LastChildFill = false, Children = { view } } };
        DockPanel.SetDock(view, Dock.Top);
        window.Show();
        Ui.Flush();

        Assert.Equal(0, view.Bounds.Height);
        window.Close();
    }
}
