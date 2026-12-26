using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Player.Panels;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

/// <summary>What the keys and the mouse do in the player.</summary>
public sealed class PlayerInputTests
{
    private const string Chapters = """[{"title":"One","time":0},{"title":"Two","time":600},{"title":"Three","time":3000}]""";

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Space, RawInputModifiers.None, "pause=yes")]
    [InlineData(PhysicalKey.K, RawInputModifiers.None, "pause=yes")]
    [InlineData(PhysicalKey.ArrowLeft, RawInputModifiers.None, "seek 990")]
    [InlineData(PhysicalKey.J, RawInputModifiers.None, "seek 990")]
    [InlineData(PhysicalKey.ArrowRight, RawInputModifiers.None, "seek 1010")]
    [InlineData(PhysicalKey.L, RawInputModifiers.None, "seek 1010")]
    [InlineData(PhysicalKey.ArrowLeft, RawInputModifiers.Control, "seek 600")]
    [InlineData(PhysicalKey.ArrowRight, RawInputModifiers.Control, "seek 3000")]
    [InlineData(PhysicalKey.M, RawInputModifiers.None, "mute=yes")]
    [InlineData(PhysicalKey.S, RawInputModifiers.None, "sid=1")]
    [InlineData(PhysicalKey.BracketRight, RawInputModifiers.None, "speed=1.25")]
    [InlineData(PhysicalKey.BracketLeft, RawInputModifiers.None, "speed=0.75")]
    public async Task AKey_DoesWhatTheGuideSays(PhysicalKey key, RawInputModifiers with, string sent)
    {
        using var rig = await new FilmRig { Chapters = Chapters }.OpenAsync();
        rig.PlayTo(1000);
        rig.Mpv.Clear();
        rig.Press(key, with);
        await Ui.WaitUntil(() => rig.Mpv.Sent.Exists(line => line.StartsWith(sent, StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task Escape_TakesOneLayerAtATime()
    {
        using var rig = await new FilmRig().OpenAsync();
        var left = 0;
        rig.View.CloseRequested += () => left++;
        rig.Window.WindowState = WindowState.Maximized;
        rig.Press(PhysicalKey.F);
        Assert.Equal(WindowState.FullScreen, rig.Window.WindowState);
        Assert.False(rig.View.WindowButtons.IsVisible);

        rig.Click(rig.View.MoreButton);
        rig.Click(Rows(rig).Single(row => Text(row) == "Sleep timer"));
        Assert.True(rig.View.IsFocused); // so Space pauses
        Assert.Contains("15 min", Rows(rig).Select(Text));
        rig.Press(PhysicalKey.Escape);
        Assert.Contains("Sleep timer", Rows(rig).Select(Text));
        rig.Press(PhysicalKey.Escape);
        Assert.Empty(Rows(rig));
        Assert.Equal(WindowState.FullScreen, rig.Window.WindowState);
        rig.Press(PhysicalKey.Escape);
        Assert.Equal(WindowState.Maximized, rig.Window.WindowState); // what it was
        Assert.Equal(0, left);
        rig.Press(PhysicalKey.Escape);
        Assert.Equal(1, left);
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Backspace, RawInputModifiers.None)]
    [InlineData(PhysicalKey.ArrowLeft, RawInputModifiers.Alt)]
    public async Task TheWayBack_LeavesAtOnce(PhysicalKey key, RawInputModifiers with)
    {
        using var rig = await new FilmRig().OpenAsync();
        var left = 0;
        rig.View.CloseRequested += () => left++;
        rig.Press(PhysicalKey.F);
        rig.Click(rig.View.MoreButton);
        rig.Press(key, with);
        Assert.Equal(1, left);
    }

    [AvaloniaFact]
    public async Task AClickPauses_AndTheSecondOfADoubleClickTakesItBack()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        var at = new Point(600, 300);
        rig.Window.MouseMove(at);
        rig.Window.MouseDown(at, MouseButton.Left);
        rig.Window.MouseUp(at, MouseButton.Left);
        Ui.Flush();
        Assert.False(rig.Player.State.Playing);
        rig.Window.MouseDown(at, MouseButton.Left);
        rig.Window.MouseUp(at, MouseButton.Left);
        Ui.Flush();
        Assert.True(rig.Player.State.Playing);
        Assert.Equal(WindowState.FullScreen, rig.Window.WindowState);
    }

    [AvaloniaFact]
    public async Task HoldingTheButton_PlaysTwiceAsFastUntilItIsLetGo()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        var at = new Point(600, 300);
        rig.Window.MouseMove(at);
        rig.Window.MouseDown(at, MouseButton.Left);
        rig.Pass(0.6);
        Assert.Equal(2, rig.Player.Tuning.Speed);
        Assert.Equal("2×", rig.View.News.Text);
        rig.Window.MouseMove(new Point(700, 320)); // on its way, a hand moves
        rig.Settle();
        Assert.False(rig.View.Overlay.IsHitTestVisible);
        rig.Window.MouseUp(new Point(700, 320), MouseButton.Left);
        rig.Settle();
        Assert.Equal(1, rig.Player.Tuning.Speed);
        Assert.True(rig.Player.State.Playing); // it was no click

        rig.Window.MouseDown(at, MouseButton.Left);
        rig.Window.MouseMove(new Point(610, 300));
        rig.Pass(0.6);
        Assert.Equal(1, rig.Player.Tuning.Speed);
        rig.Window.MouseUp(new Point(610, 300), MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task TheWheel_IsTheVolume_AndTimeOnTheSeekBar()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Window.MouseWheel(new Point(600, 300), new Vector(0, -2));
        rig.Settle();
        Assert.Equal(90, rig.Model.Volume);
        rig.MoveTo(600, 320);
        rig.Mpv.Clear();
        rig.Window.MouseWheel(rig.Centre(rig.View.Seek), new Vector(0, 1));
        rig.Settle();
        await Ui.WaitUntil(() => rig.Mpv.Sent.Exists(sent => sent.StartsWith("seek 105", StringComparison.Ordinal)));
        Assert.Equal(90, rig.Model.Volume);
    }

    [AvaloniaFact]
    public async Task AClickOnAButton_LeavesTheKeyboardWithThePicture()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.MoveTo(600, 300);
        rig.Click(rig.View.VolumeButton);
        Assert.Equal(0, rig.Model.Volume);
        Assert.Same(rig.View, rig.Window.FocusManager!.GetFocusedElement());
        rig.Press(PhysicalKey.Space);
        Assert.False(rig.Player.State.Playing);
        Assert.Equal(0, rig.Model.Volume);
    }

    [AvaloniaFact]
    public async Task Tab_GoesAlongTheRow_ToBackAndTheSeekBar_AndAround()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.Pass(4);
        rig.Press(PhysicalKey.Tab);
        Assert.Same(rig.View.PlayButton, rig.Window.FocusManager!.GetFocusedElement());
        Assert.True(rig.View.Overlay.IsHitTestVisible);

        var stops = new List<object?> { rig.View.PlayButton };
        for (var i = 0; i < 30 && (stops.Count == 1 || stops[^1] != stops[0]); i++)
        {
            rig.Press(PhysicalKey.Tab);
            stops.Add(rig.Window.FocusManager!.GetFocusedElement());
        }

        Assert.Same(rig.View.PlayButton, stops[^1]);
        Assert.Equal([rig.View.FullScreenButton, rig.View.BackButton, rig.View.Seek, rig.View.PlayButton], stops[^4..]);
        rig.Press(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(rig.View.Seek, rig.Window.FocusManager!.GetFocusedElement());
        rig.Pass(20);
        Assert.True(rig.View.Overlay.IsHitTestVisible); // the keyboard is on one

        // The control with the keyboard on it gets Space.
        rig.Press(PhysicalKey.Tab);
        rig.Press(PhysicalKey.Tab);
        rig.Mpv.Clear();
        rig.Press(PhysicalKey.Space);
        Assert.True(rig.Player.State.Playing);
        await Ui.WaitUntil(() => rig.Mpv.Sent.Exists(sent => sent.StartsWith("seek 90", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task DraggingTheSeekBar_FollowsAtFullPictures_AndLandsWhereItIsLetGo()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(100);
        rig.MoveTo(600, 300);
        rig.Mpv.Clear();
        var bar = rig.View.Seek;
        Point At(double part) => bar.TranslatePoint(new Point(bar.Bounds.Width * part, bar.Bounds.Height / 2), rig.Window)!.Value;
        rig.Window.MouseMove(At(0.25));
        rig.Window.MouseDown(At(0.25), MouseButton.Left);
        for (var i = 0; i < 10; i++) rig.Window.MouseMove(At(0.26 + i / 1000.0)); // no time passes
        rig.Settle();
        Assert.Single(rig.Mpv.Sent, sent => sent.StartsWith("seek", StringComparison.Ordinal));
        rig.Pass(0.2);
        Assert.StartsWith("26:", FilmTime.Text(rig.View.Time.At, TimeSpan.FromMinutes(50)), StringComparison.Ordinal);
        rig.Window.MouseMove(At(0.5));
        rig.Window.MouseUp(At(0.5), MouseButton.Left);
        rig.Settle();
        Assert.InRange(rig.View.Seek.Value, 0.498, 0.502);
        Assert.Same(rig.View, rig.Window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task ThePreview_IsOverThePointer_WithAPictureAndWithout()
    {
        using var rig = await new FilmRig().OpenAsync();
        var bar = rig.View.Seek.TranslatePoint(new Point(rig.View.Seek.Bounds.Width / 2, rig.View.Seek.Bounds.Height / 2), rig.Window)!.Value;
        rig.MoveTo(bar.X, bar.Y);
        AssertOverThePointer();
        rig.View.Draw(new PreviewPicture(32, 18, new byte[32 * 18 * 4]));
        rig.Settle();
        Assert.True(rig.View.PreviewFrame.IsVisible);
        AssertOverThePointer();

        void AssertOverThePointer()
        {
            var preview = rig.View.Preview;
            Assert.Equal(bar.X, preview.TranslatePoint(new Point(preview.Bounds.Width / 2, 0), rig.Window)!.Value.X, 1.0);
        }
    }

    [AvaloniaFact]
    public async Task WhileAFilmOpens_ItsKeysDoNothing()
    {
        using var rig = new FilmRig();
        await rig.StartAsync();
        rig.Mpv.Clear();
        foreach (var key in (PhysicalKey[])[PhysicalKey.Space, PhysicalKey.ArrowLeft, PhysicalKey.S, PhysicalKey.A, PhysicalKey.BracketLeft, PhysicalKey.Period])
            rig.Press(key);
        Assert.DoesNotContain(rig.Mpv.Sent, sent => sent.StartsWith("seek", StringComparison.Ordinal) || sent.StartsWith("speed", StringComparison.Ordinal));
        Assert.Empty(Rows(rig));
    }

    private static List<PanelRow> Rows(FilmRig rig) => rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().ToList();

    private static string? Text(PanelRow row) => Avalonia.Automation.AutomationProperties.GetName(row)?.Split(", ")[0];
}
