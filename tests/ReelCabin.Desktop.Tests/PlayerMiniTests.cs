using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

public sealed class PlayerMiniTests
{
    [Theory]
    [InlineData(null, 1, 400, 225)]
    [InlineData(16.0 / 9, 1.5, 600, 338)]
    [InlineData(2.4, 1, 480, 200)]
    [InlineData(4.0 / 3, 1, 300, 225)]
    public void ItHasTheFilmsShape(double? shape, double scale, double width, double height) =>
        Assert.Equal(new Size(width, height), MiniPlace.SizeOf(shape, scale));

    [Theory]
    [InlineData(100, 100, ScreenCorner.TopLeft, 16, 56)]
    [InlineData(1800, 100, ScreenCorner.TopRight, 1504, 56)]
    [InlineData(100, 900, ScreenCorner.BottomLeft, 16, 799)]
    [InlineData(1800, 900, ScreenCorner.BottomRight, 1504, 799)]
    public void ItKeepsToTheNearestCorner_ClearOfTheTaskbar(int x, int y, ScreenCorner corner, int left, int top)
    {
        var area = new PixelRect(0, 40, 1920, 1000);
        Assert.Equal(corner, MiniPlace.Nearest(area, new PixelPoint(x, y)));
        Assert.Equal(new PixelPoint(left, top), MiniPlace.At(area, new PixelSize(400, 225), 16, corner));
    }

    [AvaloniaFact]
    public async Task ItStaysOnTop_TakesNoFocus_AndShowsItsButtonsUnderThePointer()
    {
        using var rig = await OpenAsync();
        var mini = rig.Mini;
        Assert.True(mini.Topmost);
        Assert.False(mini.ShowActivated);
        Assert.False(mini.Overlay.IsVisible);

        mini.MouseMove(new Point(200, 60));
        rig.Film.Settle();
        Assert.True(mini.Overlay.IsVisible);
        Assert.Equal(["Back to ReelCabin", "Close", "Pause"], new Control[] { mini.BackButton, mini.CloseButton, mini.PlayButton }.Select(AutomationProperties.GetName));
        Click(mini, mini.PlayButton);
        Assert.False(rig.Film.Player.State.Playing);
        rig.Film.Settle();
        Assert.Equal("Play", AutomationProperties.GetName(mini.PlayButton));
    }

    [AvaloniaFact]
    public async Task EveryIcon_IsInTheMiddleOfItsButton()
    {
        using var rig = await OpenAsync();
        rig.Mini.MouseMove(new Point(200, 60));
        rig.Film.Settle();

        var icons = FilmRig.CentredIcons(rig.Mini);
        Assert.Equal(3, icons.Count);
        Assert.Empty(icons.Where(icon => !icon.Value).Select(icon => icon.Key));
    }

    [AvaloniaFact]
    public async Task ADoubleClickAndTheFirstButton_AskForTheMainWindow_AndEscapeDoesNothing()
    {
        using var rig = await OpenAsync();
        var (mini, asked) = (rig.Mini, 0);
        mini.ReturnRequested += () => asked++;
        for (var i = 0; i < 2; i++)
        {
            mini.MouseDown(new Point(80, 100), MouseButton.Left);
            mini.MouseUp(new Point(80, 100), MouseButton.Left);
        }

        Assert.Equal(1, asked);
        Click(mini, mini.BackButton);
        Assert.Equal(2, asked);
        mini.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal(2, asked);
        Assert.True(mini.IsVisible);
        mini.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert.Equal(3, asked);
    }

    [AvaloniaFact]
    public async Task TheWheelAndTheKeys_WorkOnTheFilm()
    {
        using var rig = await OpenAsync();
        rig.Mini.MouseWheel(new Point(200, 60), new Vector(0, -2));
        rig.Film.Settle();
        Assert.Equal(90, rig.Film.Model.Volume);
        Assert.Equal("90%", rig.Mini.News.Text);
        Assert.True(rig.Mini.News.IsVisible);
        rig.Mini.Focus();
        rig.Mini.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Assert.False(rig.Film.Player.State.Playing);
    }

    [AvaloniaFact]
    public async Task WithTheKeyboard_EveryButtonIsReached()
    {
        using var rig = await OpenAsync();
        var mini = rig.Mini;
        mini.Focus(); // as Windows does with a click on it
        foreach (var button in new[] { mini.PlayButton, mini.BackButton, mini.CloseButton, mini.PlayButton })
        {
            mini.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            rig.Film.Settle();
            Assert.True(button.IsFocused);
            Assert.True(mini.Overlay.IsVisible);
        }
    }

    [AvaloniaFact]
    public async Task WhileItJustPlays_NothingIsLaidOut()
    {
        using var rig = await OpenAsync();
        rig.Film.Pass(5);
        rig.Film.Pass(1);
        var layouts = 0;
        rig.Mini.LayoutUpdated += (_, _) => layouts++;
        for (var i = 1; i <= 100; i++)
        {
            rig.Film.Clock.Advance(TimeSpan.FromSeconds(0.25));
            rig.Film.Mpv.Listener.Number(MpvProperty.TimePos, 100 + i * 0.25);
            Ui.Flush();
        }

        Assert.Equal(0, layouts);
        Assert.Equal(0, rig.Film.Clock.PendingTimers);
        Assert.Equal(125.0 / 6000, rig.Mini.Line.Value, 4);
    }

    [AvaloniaFact]
    public async Task AProblem_IsNamedInIt()
    {
        using var rig = await OpenAsync();
        rig.Film.Model.Lose(ApiErrorCode.StreamStopped);
        rig.Film.Settle();
        Assert.Equal("The owner stopped this stream", rig.Mini.NoteText.Text);
        Assert.False(rig.Mini.PlayButton.IsVisible);
        await rig.Film.SaveAsync("mini-problem", rig.Mini);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1.5)]
    public async Task Frames(double scale)
    {
        using var rig = await OpenAsync(scale);
        rig.Film.PlayTo(2200);
        var picture = new Border { IsHitTestVisible = false };
        ((Panel)rig.Mini.Surface.Parent!).Children.Insert(1, picture);
        foreach (var (name, film) in new[] { ("bright", PlayerFramesTests.Bright), ("dark", PlayerFramesTests.Dark) })
        {
            picture.Background = film;
            rig.Mini.MouseMove(new Point(-5, -5));
            await rig.Film.SaveAsync($"mini-{scale * 100}-{name}", rig.Mini);
            rig.Mini.MouseMove(new Point(rig.Mini.Width / 2, 60));
            await rig.Film.SaveAsync($"mini-{scale * 100}-{name}-pointed-at", rig.Mini);
        }

        rig.Mini.MouseWheel(new Point(rig.Mini.Width / 2, 60), new Vector(0, -1));
        await rig.Film.SaveAsync($"mini-{scale * 100}-volume", rig.Mini);
    }

    private static void Click(MiniPlayer mini, Control button)
    {
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), mini)!.Value;
        mini.MouseMove(at);
        mini.MouseDown(at, MouseButton.Left);
        mini.MouseUp(at, MouseButton.Left);
        Ui.Flush();
    }

    private static async Task<Rig> OpenAsync(double scale = 1)
    {
        var film = await new FilmRig().OpenAsync();
        film.PlayTo(100);
        film.View.Hide();
        var mini = new MiniPlayer(film.Model);
        mini.Resources["UiScale"] = scale;
        mini.ShowBeside(film.Window);
        film.Settle();
        mini.UpdateLayout();
        return new Rig(film, mini);
    }

    private sealed record Rig(FilmRig Film, MiniPlayer Mini) : IDisposable
    {
        public void Dispose()
        {
            Mini.Close();
            Film.Dispose();
        }
    }
}
