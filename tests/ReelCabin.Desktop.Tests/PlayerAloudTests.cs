using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Player.Panels;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

/// <summary>The player for someone who uses the keyboard and hears the screen.</summary>
public sealed class PlayerAloudTests
{
    [AvaloniaFact]
    public async Task EveryButtonHasAName_InTheRowAndInEveryPanel()
    {
        FilmEpisode[] episodes = [new(7, "Season 1", 1, "S1 E1", "Pilot", false), new(8, "Season 1", 2, "S1 E2", "The Trap", false)];
        using var rig = new FilmRig(1200, 760)
        {
            Chapters = """[{"title":"One","time":0},{"title":"Two","time":600}]""",
            Facts = new FilmFacts(7, "Show") { TitleId = 1, EpisodeLine = "S1 E1", Episodes = episodes, Current = 0, Next = episodes[1] },
        };
        await rig.OpenAsync();
        rig.MoveTo(300, 300);
        AllNamed(rig.View);
        foreach (var button in new[] { rig.View.TracksButton, rig.View.SpeedButton, rig.View.EpisodesButton, rig.View.ChapterButton, rig.View.MoreButton })
        {
            rig.Click(button);
            Assert.NotEmpty(rig.View.PanelLayer.Children);
            AllNamed(rig.View);
            rig.Press(PhysicalKey.Escape);
        }

        static void AllNamed(Control part)
        {
            foreach (var button in part.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                Assert.False(string.IsNullOrWhiteSpace(Peer(button).GetName()), $"{button.GetType().Name} {button.Name}");
        }
    }

    [AvaloniaFact]
    public async Task ThePositionAndTheVolume_AreSliders_ThatSayWhereTheyAre()
    {
        using var rig = await OpenAsync();
        rig.PlayTo(4324);
        var seek = Peer(rig.View.Seek);
        Assert.Equal((AutomationControlType.Slider, "Position"), (seek.GetAutomationControlType(), seek.GetName()));
        Assert.Equal("1:12:04 of 1:40:00", seek.GetProvider<IValueProvider>()!.Value);

        var volume = Peer(rig.View.VolumeSlider);
        Assert.Equal((AutomationControlType.Slider, "Volume"), (volume.GetAutomationControlType(), volume.GetName()));
        Assert.Equal("100%", volume.GetProvider<IValueProvider>()!.Value);
    }

    [AvaloniaFact]
    public async Task ChoicesAndSwitches_SayWhatIsOn()
    {
        using var rig = await OpenAsync();
        rig.PlayTracks(1, 1);
        rig.Click(rig.View.TracksButton);
        var rows = Rows(rig);
        var on = rows.Where(row => row.GetAutomationControlType() == AutomationControlType.RadioButton
            && row.GetProvider<IToggleProvider>()?.ToggleState == ToggleState.On).ToList();
        Assert.Equal(2, on.Count); // one track of each kind
        Assert.Contains(rows, row => row.GetName() == "Reduce loud sounds" && row.GetProvider<IToggleProvider>()?.ToggleState == ToggleState.Off);

        var names = rig.View.PanelLayer.GetVisualDescendants().OfType<Button>().Select(b => Peer(b).GetName()).ToList();
        foreach (var name in new[] { "Decrease subtitle delay", "Increase subtitle delay", "Reset subtitle delay" }) Assert.Contains(name, names);
    }

    [AvaloniaFact]
    public async Task ANewValueOfAStepper_IsRead()
    {
        using var rig = await OpenAsync();
        rig.Click(rig.View.TracksButton);
        var more = rig.View.PanelLayer.GetVisualDescendants().OfType<Button>().First(b => Peer(b).GetName() == "Increase audio delay");
        var value = ((Panel)more.Parent!).Children.OfType<TextBlock>().Single();
        var heard = Listen(value);
        rig.Click(more);
        Assert.Equal(AutomationLiveSetting.Polite, Peer(value).GetLiveSetting());
        Assert.Equal([value.Text!], heard);
    }

    [AvaloniaFact]
    public async Task WhatThePlayerSays_IsRead_AlsoTheSecondTime()
    {
        using var rig = await OpenAsync();
        var heard = Listen(rig.View.Heard);
        rig.LetControlsGo();
        rig.Press(PhysicalKey.M);
        rig.Pass(2);
        rig.Press(PhysicalKey.M);
        rig.Pass(2);
        rig.Press(PhysicalKey.ArrowUp);
        rig.MoveTo(400, 400); // with the controls on screen nothing shows over the picture
        rig.Press(PhysicalKey.M);
        Assert.Equal(["Muted", "Volume 100%", "Volume 100%", "Muted"], heard.Select(h => h.TrimEnd()));
    }

    [AvaloniaFact]
    public async Task AProblem_IsReadAtOnce()
    {
        using var rig = await OpenAsync();
        var heard = Listen(rig.View.Heard);
        rig.Model.Lose(ApiErrorCode.DriveUnavailable);
        rig.Pass(1);
        Assert.Equal(["The drive with this file isn't connected. Ask the owner to connect it."], heard);
        Assert.Equal(AutomationLiveSetting.Assertive, Peer(rig.View.Heard).GetLiveSetting());
    }

    [AvaloniaFact]
    public async Task AWait_IsReadOnce_HoweverOftenTheFilmChanges()
    {
        using var room = new RoomRig();
        await room.JoinAsync(PartyWorld.Room() with { Started = true, Playing = true });
        await room.Film.LoadAsync();
        var news = room.Film.View.News;
        var heard = Listen(room.Film.View.Heard);
        await room.ChangeAsync(r => r with { WaitingFor = "Anna" });
        await room.UntilAsync(() => news.IsVisible);
        for (var i = 0; i < 3; i++)
        {
            room.Film.Model.ToggleTimeLeft();
            room.Film.Pass(0.1);
        }

        Assert.Equal(["Waiting for Anna"], heard);
    }

    [AvaloniaFact]
    public async Task TheFirstTab_LandsOnPlay_AndTheWayRoundEndsThere()
    {
        using var rig = await OpenAsync();
        rig.LetControlsGo();
        rig.Press(PhysicalKey.Tab);
        Assert.True(rig.View.Overlay.IsVisible);
        Assert.True(rig.View.PlayButton.IsFocused);
        rig.Pass(20);
        Assert.True(rig.View.Overlay.IsVisible); // it is in use

        var seen = new List<string?>();
        do
        {
            rig.Press(PhysicalKey.Tab);
            var focused = TopLevel.GetTopLevel(rig.View)!.FocusManager!.GetFocusedElement() as Control;
            seen.Add(focused?.Name);
            Assert.True(seen.Count < 40, string.Join(", ", seen));
        }
        while (!rig.View.PlayButton.IsFocused);
        Assert.Equal(["BackButton", "Seek", "PlayButton"], seen.TakeLast(3));
        Assert.Equal(seen.Count, seen.Distinct().Count());

        rig.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(rig.View.Seek.IsFocused);
    }

    [AvaloniaFact]
    public async Task AMessageOfSomeoneElse_IsRead_WithTheChatOpenOrClosed_AndEventsAreNot()
    {
        using var room = new RoomRig();
        await room.JoinAsync(PartyWorld.Room() with { Started = true, Playing = true });
        await room.Film.LoadAsync();
        var speaker = room.Film.View.Heard;
        var heard = Listen(speaker);
        await room.HearAsync("Is that the same bridge?");
        await room.HearAsync("Anna paused", isEvent: true);
        room.Film.Press(PhysicalKey.C);
        await room.HearAsync("ok");
        await room.HearAsync("ok");
        await room.World.Parties.WriteAsync("Mine", room.World.Parties.Room!.You, "Me");
        await room.UntilAsync(() => room.Chat.Lines[^1].Mine);
        Assert.Equal(AutomationLiveSetting.Polite, Peer(speaker).GetLiveSetting());
        Assert.Equal(["Anna: Is that the same bridge?", "Anna: ok", "Anna: ok"], heard.Select(h => h.TrimEnd()));
    }

    private static async Task<FilmRig> OpenAsync()
    {
        var rig = new FilmRig(1200, 760);
        await rig.OpenAsync();
        rig.MoveTo(300, 300);
        return rig;
    }

    private static AutomationPeer Peer(Control control) => ControlAutomationPeer.CreatePeerForElement(control);

    private static List<AutomationPeer> Rows(FilmRig rig) =>
        rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().Select(Peer).ToList();

    // Windows' live regions speak when the name of the part changes.
    private static List<string> Listen(Control part)
    {
        var heard = new List<string>();
        Peer(part).PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string { Length: > 0 } name) heard.Add(name);
        };
        return heard;
    }
}
