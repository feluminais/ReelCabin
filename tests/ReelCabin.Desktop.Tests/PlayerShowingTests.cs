using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

/// <summary>When the player's controls are on the picture, and what they cost while they are not.</summary>
public sealed class PlayerShowingTests
{
    [AvaloniaFact]
    public async Task WithTheControlsHidden_NothingRunsForThem()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Pass(10);
        rig.Pass(1); // they have faded
        Assert.False(Shows(rig));
        Assert.Equal(0, rig.Clock.PendingTimers);

        var (layouts, changes) = (0, new List<string>());
        rig.Window.LayoutUpdated += (_, _) => layouts++;
        foreach (var visual in rig.View.GetSelfAndVisualDescendants())
            visual.PropertyChanged += (_, e) => changes.Add($"{visual.GetType().Name}.{e.Property.Name}");

        for (var i = 1; i <= 100; i++)
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(0.25));
            rig.Mpv.Listener.Number(MpvProperty.TimePos, 100 + i * 0.25);
            Ui.Flush();
        }

        Assert.Empty(changes);
        Assert.Equal(0, layouts);
        Assert.Equal(0, rig.Clock.PendingTimers);
    }

    [AvaloniaFact]
    public async Task WhileTheControlsShow_TheTimeMovesOnWithoutALayout()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.MoveTo(600, 300);
        rig.PlayTo(101);

        var layouts = 0;
        var moved = 0;
        rig.Window.LayoutUpdated += (_, _) => layouts++;
        rig.View.Seek.PropertyChanged += (_, e) => moved += e.Property == LineBar.ValueProperty ? 1 : 0;
        for (var i = 1; i <= 40; i++)
        {
            // mpv tells of every frame: 25 a second here.
            rig.Clock.Advance(TimeSpan.FromSeconds(0.04));
            rig.Mpv.Listener.Number(MpvProperty.TimePos, 101 + i * 0.04);
            Ui.Flush();
        }

        Assert.InRange(moved, 1, 7); // 1.6 s at four a second
        Assert.Equal(0, layouts);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1.5)]
    public async Task EveryIcon_IsInTheMiddleOfItsButton(double scale)
    {
        using var rig = new FilmRig(1900);
        rig.View.Resources["UiScale"] = scale;
        await rig.OpenAsync();
        rig.PlayTo(100);
        rig.MoveTo(600, 300);

        var icons = FilmRig.CentredIcons(rig.View);
        Assert.Contains("TracksButton", icons.Keys);
        Assert.Contains("BackButton", icons.Keys);
        Assert.Empty(icons.Where(icon => !icon.Value).Select(icon => icon.Key));
    }

    [AvaloniaFact]
    public async Task TheyHideThreeSecondsAfterTheLastMove()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Pass(2);
        rig.MoveTo(620, 300);
        rig.Pass(2);
        Assert.True(Shows(rig));
        rig.Pass(1.1);
        Assert.False(Shows(rig));
        Assert.NotNull(rig.View.Cursor); // the pointer goes with them

        rig.MoveTo(622, 300); // a bumped desk
        Assert.False(Shows(rig));
        rig.MoveTo(630, 300);
        Assert.True(Shows(rig));
        Assert.Null(rig.View.Cursor);
    }

    [AvaloniaFact]
    public async Task TheyStayWhileThePointerIsOnOne_AndWhileTheFilmIsPaused()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        var at = rig.Centre(rig.View.VolumeButton);
        rig.MoveTo(at.X, at.Y);
        rig.Pass(8);
        Assert.True(Shows(rig));

        rig.MoveTo(600, 300);
        rig.Pass(4);
        Assert.False(Shows(rig));
        rig.Press(PhysicalKey.Space);
        Assert.True(Shows(rig));
        rig.Pass(30);
        Assert.True(Shows(rig));
        rig.Press(PhysicalKey.Space);
        rig.Pass(4);
        Assert.False(Shows(rig));

        rig.Press(PhysicalKey.Space);
        rig.Pass(4);
        rig.Press(PhysicalKey.Comma); // a frame is there to be seen
        Assert.False(Shows(rig));
        Assert.Contains(rig.Mpv.Sent, sent => sent.StartsWith("frame-back-step", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task AKeySkip_ShowsOnlyTheLineAndTheTime()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Pass(4);
        rig.Press(PhysicalKey.ArrowRight);
        Assert.True(rig.View.Overlay.IsVisible);
        Assert.False(rig.View.TopShade.IsVisible);
        Assert.Equal(0, rig.View.Row.Opacity);
        Assert.False(rig.View.Row.IsHitTestVisible);
        Assert.True(rig.View.Preview.IsVisible);
        Assert.False(StripShows(rig));
        rig.Pass(1.1);
        rig.Pass(0.4);
        Assert.False(rig.View.Overlay.IsVisible);
        Assert.Equal(0, rig.Clock.PendingTimers);
    }

    [AvaloniaFact]
    public async Task AKeyThatShowsNothingElse_SaysWhatItDid()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Pass(4);
        rig.Press(PhysicalKey.ArrowDown);
        Assert.True(rig.View.News.IsVisible);
        Assert.Equal("95%", rig.View.News.Text);
        rig.Press(PhysicalKey.BracketRight);
        Assert.Equal("1.25×", rig.View.News.Text);
        rig.Press(PhysicalKey.S);
        Assert.Equal("English", rig.View.News.Text);
        rig.Pass(1);
        rig.Pass(0.4);
        Assert.False(rig.View.News.IsVisible);

        rig.MoveTo(600, 300);
        rig.Press(PhysicalKey.ArrowDown); // the slider shows it now
        Assert.False(rig.View.News.IsVisible);
    }

    [AvaloniaFact]
    public async Task AWaitShowsOnlyOnceItIsOne()
    {
        using var rig = new FilmRig();
        await rig.StartAsync();
        Assert.False(rig.View.Busy.IsVisible);
        rig.Pass(0.35);
        Assert.True(rig.View.Busy.IsVisible);
        Assert.False(rig.View.PlayButton.IsEnabled);
        Assert.Equal((0, 0), (rig.View.TimeButton.Opacity, rig.View.EndsButton.Opacity));
        await rig.LoadAsync();
        Assert.False(rig.View.Busy.IsVisible);
        Assert.True(rig.View.PlayButton.IsEnabled);

        rig.PlayTo(10);
        rig.Mpv.Listener.Flag(MpvProperty.PausedForCache, true);
        rig.Settle();
        rig.Pass(0.4);
        Assert.False(rig.View.Busy.IsVisible);
        rig.Pass(0.2);
        Assert.True(rig.View.Busy.IsVisible);
        rig.Mpv.Listener.Flag(MpvProperty.PausedForCache, false);
        rig.Settle();
        Assert.False(rig.View.Busy.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(480)]
    [InlineData(720)]
    [InlineData(900)]
    [InlineData(1200)]
    public async Task TheRow_IsTheSameWhileTheFilmOpens(double width)
    {
        using var rig = new FilmRig(width);
        await rig.StartAsync();
        await Ui.WaitUntil(() => rig.Model.Facts is not null);
        rig.Settle();
        var before = Row(rig);
        await rig.LoadAsync();
        Assert.Equal(before, Row(rig));
        Assert.Equal((1, 1), (rig.View.TimeButton.Opacity, rig.View.EndsButton.Opacity));

        static List<(string?, double)> Row(FilmRig rig) => [.. rig.View.Row.InView.Select(c => (c.Name, c.Bounds.X))];
    }

    [AvaloniaFact]
    public async Task WithoutAnimations_EverythingChangesAtOnce_AndAWaitIsAWord()
    {
        using var rig = new FilmRig();
        StillMotion.Set(true, [rig.Window]);
        try
        {
            await rig.StartAsync();
            rig.Pass(0.35);
            Assert.Equal(["Loading"], Waits());
            await rig.SaveAsync("1200x760-100-still-loading");
            await rig.LoadAsync();
            rig.PlayTo(10);
            rig.MoveTo(600, 300);
            Assert.Equal((true, 1), (rig.View.Overlay.IsVisible, rig.View.Overlay.Opacity));

            rig.Mpv.Listener.Flag(MpvProperty.PausedForCache, true);
            rig.Settle();
            rig.Pass(0.6);
            Assert.Equal(["Buffering"], Waits());
            rig.Click(rig.View.TracksButton);
            var panel = rig.View.PanelLayer.GetVisualDescendants().OfType<Border>().First(border => border.Classes.Contains("floating"));
            Assert.Equal((0, 1), (panel.BoxShadow.Count, panel.Opacity));
            await rig.SaveAsync("1200x760-100-still-buffering");
            rig.Press(PhysicalKey.Escape);
            rig.Mpv.Listener.Flag(MpvProperty.PausedForCache, false);
            rig.Settle();
            Assert.Empty(Waits());

            rig.MoveTo(620, 300);
            rig.Pass(3.1);
            Assert.False(rig.View.Overlay.IsVisible);
        }
        finally
        {
            StillMotion.Set(false, [rig.Window]);
        }

        IEnumerable<string?> Waits()
        {
            var shown = rig.View.Busy.GetVisualDescendants().Where(visual => visual.IsEffectivelyVisible).ToList();
            Assert.Empty(shown.OfType<Player.Spinner>());
            return shown.OfType<TextBlock>().Select(text => text.Text);
        }
    }

    [AvaloniaFact]
    public void LowSpecMode_HasNoPreviews()
    {
        using var rig = new FilmRig(change: parts => parts with { Previews = _ => throw new InvalidOperationException() });
        Assert.NotNull(rig.Model.Previews);
        rig.Settings.Update(s => s with { LowSpec = s.LowSpec with { On = true } });
        rig.Settle();
        Assert.Null(rig.Model.Previews);
    }

    [AvaloniaFact]
    public async Task TheSubtitlesStandClearOfTheControls()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(600, 300);
        rig.Pass(0.1);
        var raised = rig.Mpv.Sent.FindLast(sent => sent.StartsWith("sub-pos", StringComparison.Ordinal));
        rig.Pass(4);
        var rested = rig.Mpv.Sent.FindLast(sent => sent.StartsWith("sub-pos", StringComparison.Ordinal));
        Assert.NotNull(raised);
        Assert.NotEqual(raised, rested);
        Assert.Equal("sub-pos=100", rested);
    }

    [AvaloniaFact]
    public async Task AFilmThatEnds_KeepsItsControlsAndPlaysAgain()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(5999);
        rig.Pass(4);
        rig.Mpv.Listener.Flag(MpvProperty.EofReached, true);
        rig.Settle();
        Assert.True(Shows(rig));
        Assert.Same(FilmIcon.Replay, rig.View.PlayGlyph.Icon);
        Assert.Equal(new TipText("Play again", "Space"), ToolTip.GetTip(rig.View.PlayButton));
        Assert.False(rig.View.EndsButton.IsVisible);
        Assert.Equal((TimeSpan.FromSeconds(6000), 1), (rig.View.Time.At, rig.View.Seek.Value));
        rig.Pass(30);
        Assert.True(Shows(rig));
    }

    [AvaloniaFact]
    public async Task AProblem_TakesTheRowsPlaceAndOffersWhatHelps()
    {
        using var rig = await new FilmRig(change: parts => parts with
        {
            OtherPlayers = () => [new Desktop.ViewModels.PlayerChoice("vlc", "VLC", false)],
        }).OpenAsync();
        rig.PlayTo(10);
        rig.Model.Lose(ApiErrorCode.Unreachable);
        rig.Settle();
        Assert.False(rig.View.Bottom.IsVisible);
        Assert.True(StripShows(rig));
        var buttons = rig.View.Centre.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible).ToList();
        Assert.Equal(["Retry", "Open in another player"], buttons.Select(b => b.Content));

        rig.Click(buttons[0]);
        await Ui.WaitUntil(() => rig.Playback.Played.Count == 1);
        Assert.Equal((7, PlayerDetector.BuiltInId), (rig.Playback.Played[0].FileId, rig.Playback.Players[0]));

        rig.Click(buttons[1]);
        rig.Click(rig.View.PanelLayer.GetVisualDescendants().OfType<Player.Panels.PanelRow>().Single());
        await Ui.WaitUntil(() => rig.Playback.Played.Count == 2);
        Assert.Equal("vlc", rig.Playback.Players[1]);
    }

    private static bool Shows(FilmRig rig) => rig.View.Overlay is { IsVisible: true, IsHitTestVisible: true } && rig.View.Row.Opacity == 1;

    private static bool StripShows(FilmRig rig) => rig.View.Strip is { IsVisible: true, IsHitTestVisible: true };
}
