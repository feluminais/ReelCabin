using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Player.Panels;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

/// <summary>What opens above the player's row.</summary>
public sealed class PlayerPanelsTests
{
    private const string Chapters = """[{"title":"One","time":0},{"title":"Two","time":600},{"title":"Three","time":3000}]""";

    [AvaloniaFact]
    public async Task AButtonOpensItsPanel_AndClosesItAgain()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Click(rig.View.TracksButton);
        Assert.NotEmpty(Rows(rig));
        rig.Click(rig.View.SpeedButton); // one at a time
        Assert.Equal(["0.5×", "0.75×", "1×", "1.25×", "1.5×", "2×"], Rows(rig).Select(NameOf));
        rig.Click(rig.View.SpeedButton);
        Assert.Empty(rig.View.PanelLayer.Children);

        rig.Click(rig.View.SpeedButton);
        rig.Click(new Point(600, 200)); // beside it: that closes it and does no more
        Assert.Empty(rig.View.PanelLayer.Children);
        Assert.True(rig.Player.State.Playing);
        Assert.Same(rig.View, rig.Window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task APressBetweenTheButtons_ClosesThePanelToo()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Click(rig.View.SpeedButton);
        rig.Click(new Point(800, 732));
        Assert.Empty(rig.View.PanelLayer.Children);
        Assert.True(rig.Player.State.Playing);
        rig.Click(rig.View.SpeedButton);
        rig.Click(new Point(600, 20)); // the title strip
        Assert.Empty(rig.View.PanelLayer.Children);
    }

    [AvaloniaFact]
    public async Task AfterAPanelClosedUnderAStillPointer_TheControlsHide()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Click(rig.View.MoreButton);
        var row = rig.Centre(Row(rig, "Picture"));
        rig.MoveTo(row.X, row.Y);
        rig.Press(PhysicalKey.Escape);
        rig.LetControlsGo();
        Assert.False(rig.View.Overlay.IsVisible);
    }

    [AvaloniaFact]
    public async Task ChoosingASpeed_ClosesThePanel_AndATrackLeavesItOpen()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Click(rig.View.SpeedButton);
        rig.Click(Row(rig, "1.5×"));
        Assert.Empty(rig.View.PanelLayer.Children);
        Assert.Equal(1.5, rig.Player.Tuning.Speed);
        Assert.Equal("1.5×", rig.View.SpeedButton.Content);

        rig.Click(rig.View.TracksButton);
        Assert.True(Row(rig, "Off").IsChecked);
        rig.Click(Row(rig, "Spanish"));
        rig.PlayTracks(1, 3);
        Assert.Contains("sid=3", rig.Mpv.Sent);
        Assert.True(Row(rig, "Spanish").IsChecked);
        Assert.False(Row(rig, "Off").IsChecked);

        // The steppers are there while there is something to step.
        Assert.Contains(Steppers(rig), name => name == "Increase subtitle delay");
        rig.Click(Row(rig, "Off"));
        rig.PlayTracks(1, null);
        Assert.DoesNotContain(Steppers(rig), name => name == "Increase subtitle delay");
        Assert.Contains(Rows(rig), row => NameOf(row) == "Show after skipping back");
    }

    [AvaloniaFact]
    public async Task AStepperMovesByItsStep_AndGoesBackToItsDefault()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Click(rig.View.TracksButton);
        var reset = Button(rig, "Reset volume boost");
        Assert.False(reset.IsEnabled);
        for (var i = 0; i < 12; i++) rig.Click(Button(rig, "Increase volume boost"));
        Assert.Equal(200, rig.Model.Settings.VolumeBoost); // and no further
        Assert.Equal(200, rig.Player.Tuning.Volume);
        Assert.True(reset.IsEnabled);
        rig.Click(reset);
        Assert.Equal(100, rig.Model.Settings.VolumeBoost);

        rig.Click(Button(rig, "Decrease audio delay"));
        Assert.Equal(-0.1, rig.Player.Tuning.AudioDelayS, 0.001);
    }

    [AvaloniaFact]
    public async Task WithTheKeyboard_AListIsWalkedChosenFromAndLeft()
    {
        using var rig = await new FilmRig { Chapters = Chapters }.OpenAsync();
        rig.PlayTo(700);
        rig.Press(PhysicalKey.A);
        Assert.Equal("English 5.1", NameOf(Focused(rig)));
        rig.Press(PhysicalKey.ArrowDown);
        Assert.Equal("German 2.0", NameOf(Focused(rig)));
        rig.Press(PhysicalKey.End);
        rig.Press(PhysicalKey.Tab); // stays inside
        Assert.Equal("English 5.1", NameOf(Focused(rig)));
        rig.Press(PhysicalKey.ArrowDown);
        rig.Press(PhysicalKey.Enter);
        Assert.Contains("aid=2", rig.Mpv.Sent);
        rig.Press(PhysicalKey.Escape);
        Assert.Same(rig.View, rig.Window.FocusManager!.GetFocusedElement());
        Assert.Empty(rig.View.PanelLayer.Children);

        // From the button with the keyboard on it, and back to it.
        rig.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        rig.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        rig.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        rig.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(rig.View.MoreButton, rig.Window.FocusManager!.GetFocusedElement());
        rig.Press(PhysicalKey.Enter);
        Assert.Equal("Audio, English 5.1", NameOf(Focused(rig)));
        rig.Press(PhysicalKey.ArrowDown);
        rig.Press(PhysicalKey.ArrowDown);
        Assert.Equal("Chapters", NameOf(Focused(rig)));
        rig.Press(PhysicalKey.Enter);
        Assert.Equal("Two, 0:10:00", NameOf(Focused(rig))); // what plays
        rig.Press(PhysicalKey.Escape);
        Assert.Contains("Chapters", Rows(rig).Select(NameOf));
        rig.Press(PhysicalKey.Escape);
        Assert.Same(rig.View.MoreButton, rig.Window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task ALongList_OpensAtWhatPlays_AndMakesOnlyTheRowsInView()
    {
        var episodes = Enumerable.Range(1, 300).Select(n => new FilmEpisode(n, $"Season {(n - 1) / 30 + 1}", (n - 1) % 30 + 1, $"E{n}", $"Name {n}", n < 200)).ToList();
        using var rig = new FilmRig { Facts = new FilmFacts(200, "Show") { TitleId = 1, EpisodeLine = "E200", Episodes = episodes, Current = 199 } };
        await rig.OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Click(rig.View.EpisodesButton);
        var rows = Rows(rig);
        Assert.InRange(rows.Count, 10, 60);
        var current = Row(rig, "Name 200");
        Assert.True(current.IsChecked);
        var frame = rig.View.PanelLayer.Children[0];
        var at = current.TranslatePoint(default, frame)!.Value.Y;
        Assert.InRange(at, frame.Bounds.Height * 0.3, frame.Bounds.Height * 0.7);

        rig.Click(Row(rig, "Name 201"));
        await Ui.WaitUntil(() => rig.Playback.Played.Count == 1);
        Assert.Equal((201, PlayerDetector.BuiltInId), (rig.Playback.Played[0].FileId, rig.Playback.Players[0]));
    }

    [AvaloniaFact]
    public async Task MoreHasWhatFoundNoRoom_InTheOrderItLeft()
    {
        var episodes = Enumerable.Range(1, 3).Select(n => new FilmEpisode(n, "Season 1", n, $"S1 E{n}", $"Name {n}", false)).ToList();
        using var rig = new FilmRig(720, 480) { Chapters = Chapters, Facts = new FilmFacts(1, "Show") { TitleId = 1, EpisodeLine = "S1 E1", Episodes = episodes, Current = 0, Next = episodes[1] } };
        await rig.OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(300, 200);
        rig.Click(rig.View.MoreButton);
        Assert.DoesNotContain(Rows(rig), row => NameOf(row).StartsWith("Speed", StringComparison.Ordinal));
        rig.Press(PhysicalKey.Escape);

        rig.View.Resources["UiScale"] = 1.5;
        rig.Settle();
        rig.Click(rig.View.MoreButton);
        Assert.Contains("Speed, 1×", Rows(rig).Select(NameOf));
        Assert.Contains("Episodes", Rows(rig).Select(NameOf));
        Assert.True(rig.View.Row.IsDropped(rig.View.SpeedButton));

        rig.Click(Row(rig, "Speed, 1×"));
        rig.Click(Row(rig, "0.5×"));
        Assert.Equal(0.5, rig.Player.Tuning.Speed);
    }

    [AvaloniaFact]
    public async Task TheRightButton_OpensMoreAtThePointer_InsideTheWindow()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        foreach (var at in (Point[])[new(300, 100), new(1190, 600), new(4, 60), new(1190, 500)])
        {
            rig.Click(at, MouseButton.Right);
            var frame = rig.View.PanelLayer.Children[0];
            var place = new Rect(frame.TranslatePoint(default, rig.View)!.Value, frame.Bounds.Size);
            Assert.True(new Rect(rig.View.Bounds.Size).Contains(place), $"{at}: {place}");
            Assert.True(place.Top >= 40);
            rig.Press(PhysicalKey.Escape);
        }
    }

    [AvaloniaFact]
    public async Task TheRightButton_ChangesAudioAndSubtitles()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        var at = new Point(300, 100);
        rig.Click(at, MouseButton.Right);
        Assert.Equal(["Audio, English 5.1", "Subtitles, Off"], Rows(rig).Take(2).Select(NameOf));

        rig.Click(Row(rig, "Audio, English 5.1"));
        Assert.Equal(["English 5.1", "German 2.0"], Rows(rig).Select(NameOf));
        Assert.True(Row(rig, "English 5.1").IsChecked);
        rig.Click(Row(rig, "German 2.0"));
        Assert.Contains("aid=2", rig.Mpv.Sent);
        Assert.Empty(rig.View.PanelLayer.Children);
        rig.PlayTracks(2, null);

        rig.Click(at, MouseButton.Right);
        rig.Click(Row(rig, "Subtitles, Off"));
        Assert.Equal(["Off", "English", "English (SDH)", "Spanish", "Add file…"], Rows(rig).Select(NameOf));
        Assert.True(Row(rig, "Off").IsChecked);
        rig.Click(Row(rig, "Spanish"));
        Assert.Contains("sid=3", rig.Mpv.Sent);
        rig.PlayTracks(2, 3);

        rig.Click(at, MouseButton.Right);
        Assert.Equal(["Audio, German 2.0", "Subtitles, Spanish"], Rows(rig).Take(2).Select(NameOf));
        rig.Click(Row(rig, "Subtitles, Spanish"));
        rig.Press(PhysicalKey.Escape); // back to the menu
        Assert.Equal("Audio, German 2.0", NameOf(Rows(rig)[0]));
    }

    [AvaloniaFact]
    public async Task WithoutSubtitles_TheRightButtonStillAddsAFile()
    {
        using var rig = await new FilmRig { HasSubtitles = false }.OpenAsync();
        rig.PlayTo(10);
        rig.Click(new Point(300, 100), MouseButton.Right);
        rig.Click(Row(rig, "Subtitles, None"));
        Assert.Equal(["Add file…"], Rows(rig).Select(NameOf));
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1.5)]
    public async Task ALongTrackTitle_LeavesTheLanguageReadable(double scale)
    {
        using var rig = new FilmRig(720, 480);
        rig.View.Resources["UiScale"] = scale;
        await rig.OpenAsync();
        rig.PlayTo(10);
        rig.Mpv.TrackList = """
            [{"type":"video","id":1,"selected":true,"codec":"hevc"},
             {"type":"audio","id":1,"selected":true,"lang":"eng","title":"Commentary by the director, the writers and everyone else who worked on the film","codec":"ac3","demux-channel-count":2},
             {"type":"audio","id":2,"lang":"ukr","codec":"ac3","demux-channel-count":6}]
            """;
        rig.Mpv.Listener.Text(MpvProperty.TrackList, rig.Mpv.TrackList);
        rig.Settle();
        rig.Click(new Point(300, 100), MouseButton.Right);
        rig.Click(Row(rig, "Audio, English 2.0"));
        await rig.SaveAsync($"menu-long-title-{scale * 100}");

        var frame = rig.View.PanelLayer.Children[0];
        Assert.Empty(Overflow.In(frame));
        var language = Rows(rig)[0].GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "English 2.0");
        Assert.True(language.Bounds.Width >= language.DesiredSize.Width);
        Assert.False(language.TextLayout.TextLines[0].HasCollapsed);
    }

    [AvaloniaTheory]
    [InlineData(720, 480, 1)]
    [InlineData(720, 480, 1.5)]
    [InlineData(1200, 760, 1.5)]
    [InlineData(400, 300, 1)]
    public async Task EveryPanel_StaysInTheWindow_AndCutsNothingOff(double width, double height, double scale)
    {
        var episodes = Enumerable.Range(1, 30).Select(n => new FilmEpisode(n, "Season 1", n, $"S1 E{n}", $"An episode with a name that goes on for longer than a row has room for {n}", n % 2 == 0)).ToList();
        using var rig = new FilmRig(width, height, parts => parts with { OtherPlayers = () => [new("vlc", "VLC", false)] })
        {
            Chapters = Chapters,
            Facts = new FilmFacts(1, "Show") { TitleId = 1, EpisodeLine = "S1 E1", Episodes = episodes, Current = 0, Next = episodes[1] },
        };
        rig.View.Resources["UiScale"] = scale;
        await rig.OpenAsync();
        rig.PlayTracks(1, 1);
        rig.PlayTo(10);
        rig.MoveTo(width / 2, height / 3);
        foreach (var button in rig.View.Row.InView.OfType<Button>().Where(b => b.IsVisible).ToList())
        {
            if (button == rig.View.FullScreenButton || button == rig.View.PlayButton) continue;
            rig.Click(button);
            if (rig.View.PanelLayer.Children is not [var frame]) continue;
            var place = new Rect(frame.TranslatePoint(default, rig.View)!.Value, frame.Bounds.Size * scale);
            Assert.True(new Rect(rig.View.Bounds.Size).Inflate(0.5).Contains(place), $"{button.Name}: {place}");
            Assert.Empty(Overflow.In(frame));
            rig.Press(PhysicalKey.Escape);
        }
    }

    [AvaloniaFact]
    public async Task APick_IsKeptForTheTitle_OnlyWhereItDiffers()
    {
        var kept = new List<PlaybackTracks?>();
        using var rig = new FilmRig(change: parts => parts with { KeepTracks = (_, tracks) => { lock (kept) kept.Add(tracks); } })
        {
            Facts = new FilmFacts(7, "Film") { TitleId = 3 },
        };
        await rig.OpenAsync();
        rig.PlayTo(10);
        rig.Model.PickAudio(rig.Model.AudioTracks[1]);
        await Ui.WaitUntil(() => kept.Count == 1);
        Assert.Equal("de", kept[0]?.AudioLanguage);
        rig.Model.PickAudio(rig.Model.AudioTracks[0]); // what plays anyway
        await Ui.WaitUntil(() => kept.Count == 2);
        Assert.Null(kept[1]);
    }

    [AvaloniaFact]
    public async Task AShortWayBack_ShowsSubtitlesUntilTheFilmIsWhereItWas()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Press(PhysicalKey.ArrowLeft);
        Assert.Contains("sid=1", rig.Mpv.Sent);
        rig.PlayTracks(1, 1);
        Assert.True(rig.Model.ShowsMissedLine);
        Assert.Null(rig.Model.Subtitle); // the viewer has them off
        rig.Mpv.FinishSeek(90);
        rig.PlayTo(95);
        Assert.True(rig.Model.ShowsMissedLine);
        rig.PlayTo(100, tookS: 11);
        Assert.False(rig.Model.ShowsMissedLine);
        Assert.Equal("sid=no", rig.Mpv.Sent.FindLast(sent => sent.StartsWith("sid=", StringComparison.Ordinal)));

        rig.Model.SetSubtitlesAfterSkip(false);
        rig.Mpv.Clear();
        rig.Press(PhysicalKey.ArrowLeft);
        Assert.DoesNotContain(rig.Mpv.Sent, sent => sent.StartsWith("sid=", StringComparison.Ordinal));
    }

    private static List<PanelRow> Rows(FilmRig rig) => rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().ToList();

    private static PanelRow Row(FilmRig rig, string name) => Rows(rig).Single(row => NameOf(row).Split(", ")[0] == name || NameOf(row) == name);

    private static string NameOf(Control control) => AutomationProperties.GetName(control) ?? "";

    private static Control Focused(FilmRig rig) => (Control)rig.Window.FocusManager!.GetFocusedElement()!;

    private static List<string> Steppers(FilmRig rig) =>
        rig.View.PanelLayer.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("filmStep")).Select(NameOf).ToList();

    private static Button Button(FilmRig rig, string name) =>
        rig.View.PanelLayer.GetVisualDescendants().OfType<Button>().Single(b => NameOf(b) == name);
}
