using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The buttons under a title's poster: Play takes the poster's width, and Watch together, the watched mark and the menu
/// share the line under it in equal parts. Resume's progress bar takes no height of its own.
/// </summary>
public class TitleActionsLayoutTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public TitleActionsLayoutTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub);
        var party = new PartyWorld(_hub, _t.Playback);
        _t.Party = party.Bar;
        party.Parties.Room = PartyWorld.Room();
    }

    private static void Settle(Window window)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private async Task<Window> Shown(int? position)
    {
        var cast = Enumerable.Range(1, 14).Select(i => new ReelCabin.Core.Metadata.CastMember(i, $"Actor {i}", $"Role {i}")).ToList();
        _library.Details[1] = FakeLibrary.Movie(1, "Bridge of Spies", position: position ?? 0) with
        {
            TmdbId = 1,
            Overview = "During the Cold War, an American lawyer is recruited to defend an arrested Soviet spy in court.",
            Facts = new ReelCabin.Core.Metadata.TitleFacts(["Drama", "Thriller", "History"], [], cast.Take(8).Select(c => new ReelCabin.Core.Metadata.PersonRef(c.Id, c.Name)).ToList()),
        };
        _library.Next[1] = 10;
        var page = _t.Page(1);
        await page.RefreshAsync();
        page.Facts.ShowCast(1, ReelCabin.Core.Metadata.TitleKind.Movie, cast);
        var window = new Window { Width = 1100, Height = 700, Content = new TitleView { DataContext = page } };
        window.Show();
        Settle(window);
        return window;
    }

    private static Button Named(Window window, string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static Rect In(Visual visual, Visual window) => new(visual.TranslatePoint(default, window)!.Value, visual.Bounds.Size);

    private static Point IconMiddle(Button button, Visual window) =>
        In(button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(p => p.IsEffectivelyVisible), window).Center;

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData(3730)]
    public async Task Play_TakesThePostersWidth_AndTheRestShareTheLineUnderItEqually(int? position)
    {
        var window = await Shown(position);
        try
        {
            var poster = In(window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Poster"), window);
            var play = In(Named(window, "PlayButton"), window);
            Assert.Equal(poster.Left, play.Left, 0.5);
            Assert.Equal(poster.Width, play.Width, 0.5);

            var buttons = new[] { "WatchTogetherButton", "WatchedButton", "MoreButton" }.Select(name => Named(window, name)).ToList();
            var first = In(buttons[0], window);
            Assert.Equal(poster.Left, first.Left, 0.5);
            Assert.Equal(poster.Right, In(buttons[^1], window).Right, 0.5);
            Assert.True(first.Top > play.Bottom);
            foreach (var button in buttons)
            {
                var at = In(button, window);
                Assert.Equal(first.Top, at.Top, 0.5);
                Assert.Equal(first.Size.Width, at.Size.Width, 0.5);
                Assert.Equal(first.Size.Height, at.Size.Height, 0.5);
                Assert.Equal(at.Center.X, IconMiddle(button, window).X, 0.5);
                Assert.Equal(IconMiddle(buttons[0], window).Y, IconMiddle(button, window).Y, 0.5);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Resume_IsNoTallerThanPlay()
    {
        var playWindow = await Shown(null);
        var playHeight = Named(playWindow, "PlayButton").Bounds.Height;
        playWindow.Close();

        var resumeWindow = await Shown(3730);
        try
        {
            var resume = Named(resumeWindow, "PlayButton");
            Assert.Equal(playHeight, resume.Bounds.Height, 0.5);
            var bar = resume.GetVisualDescendants().OfType<ProgressBar>().Single(p => p.Name == "PlayProgressBar");
            Assert.True(bar.IsEffectivelyVisible);
            // Inside the button, under its label.
            var label = In(resume.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Resume"), resumeWindow);
            Assert.True(In(bar, resumeWindow).Top >= label.Bottom - 1);
            Assert.True(In(bar, resumeWindow).Bottom < In(resume, resumeWindow).Bottom);

            var shot = Environment.GetEnvironmentVariable("REELCABIN_SHOT");
            if (shot is not null)
            {
                using var frame = Assert.IsAssignableFrom<Bitmap>(resumeWindow.CaptureRenderedFrame());
                frame.Save(shot, PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            resumeWindow.Close();
        }
    }
}
