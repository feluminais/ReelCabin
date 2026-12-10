using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class ScrollingTextTests
{
    private const string Long = "Cloudy with a Chance of Meatballs 2";

    private static (Marquee Line, TextBlock Text, Window Window) Show(string text, bool scrolling, double width = 100)
    {
        var block = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new Marquee { Child = block, Tip = text, Width = width, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        line.IsScrolling = scrolling;
        var window = new Window { Width = 400, Height = 200, Content = new StackPanel { Children = { line } } };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        return (line, block, window);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1.9, 0)] // resting at the start
    [InlineData(3, 40)]
    [InlineData(4.5, 100)] // the end shows
    [InlineData(6.4, 100)] // resting there
    [InlineData(6.6, 0)] // and from the beginning again
    [InlineData(9.5, 40)]
    public void ALine_Rests_MovesToItsEnd_Rests_AndStartsAgain(double seconds, double offset) =>
        Assert.Equal(offset, Marquee.OffsetAt(TimeSpan.FromSeconds(seconds), overflow: 100, speed: 40), 3);

    [AvaloniaFact]
    public void ALongLine_ScrollsAtSixCharactersASecond_UntilItsEndShows()
    {
        var (line, text, window) = Show(Long, scrolling: true);
        var natural = text.Bounds.Width;
        Assert.True(natural > 100);
        Assert.Equal(natural - 100, line.Overflow, 0);
        Assert.Equal(6 * natural / Long.Length, line.Speed, 0);

        line.Step(TimeSpan.Zero);
        line.Step(TimeSpan.FromSeconds(3)); // two seconds of rest, one of scrolling
        Assert.Equal(line.Speed, line.Offset, 3);

        line.Step(TimeSpan.FromSeconds(2 + line.Overflow / line.Speed + 1));
        Assert.Equal(line.Overflow, line.Offset, 3);
        Assert.Equal(Long, ToolTip.GetTip(text));
        Assert.Equal(150, ToolTip.GetShowDelay(text));
        window.Close();
    }

    [AvaloniaFact]
    public void AShortLine_StandsStill_WithNoPopup()
    {
        foreach (var scrolling in new[] { true, false })
        {
            var (line, text, window) = Show("Heat", scrolling);

            line.Step(TimeSpan.Zero);
            line.Step(TimeSpan.FromSeconds(3));

            Assert.Equal((0d, 0d), (line.Overflow, line.Offset));
            Assert.Null(ToolTip.GetTip(text));
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACutLine_ThatDoesNotScroll_ShowsAllOfItSoonAfterPointingAtIt()
    {
        var (line, text, window) = Show(Long, scrolling: false);
        Assert.Equal(0, line.Overflow);
        Assert.True(text.Bounds.Width <= 100);
        Assert.Equal(Long, ToolTip.GetTip(text));
        Assert.Equal(150, ToolTip.GetShowDelay(text));

        AvaloniaHeadlessPlatform.ForceRenderTimerTick(); // the pointer finds only what has been drawn
        window.MouseMove(text.TranslatePoint(new Point(10, 8), window)!.Value);
        await Ui.WaitUntil(() => ToolTip.GetIsOpen(text));
        window.Close();
    }

    [AvaloniaFact]
    public void SwitchingScrollingOff_BringsALineBackToItsStart()
    {
        var (line, text, window) = Show(Long, scrolling: true);
        line.Step(TimeSpan.Zero);
        line.Step(TimeSpan.FromSeconds(3));
        Assert.True(line.Offset > 0);

        line.IsScrolling = false;
        window.UpdateLayout();

        Assert.Equal((0d, 0d), (line.Overflow, line.Offset));
        Assert.Equal(Long, ToolTip.GetTip(text));
        window.Close();
    }

    [AvaloniaFact]
    public void OtherText_StartsFromItsBeginning()
    {
        var (line, text, window) = Show(Long, scrolling: true);
        line.Step(TimeSpan.Zero);
        line.Step(TimeSpan.FromSeconds(3));

        text.Text = "The Lord of the Rings: The Fellowship of the Ring";
        window.UpdateLayout();

        Assert.Equal(0, line.Offset);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACardAndARow_ShowBothRatings(bool row)
    {
        var card = PosterCardViewModel.For(
            FakeLibrary.Card(1, "Heat") with { Rating = 8.3, RatingFrom = RatingSource.Imdb, TmdbRating = 7.9, ImdbRating = 8.3 },
            Posters.None(), _ => { });
        Control view = row ? new PosterRow { DataContext = card } : new PosterCard { DataContext = card };
        var window = new Window { Width = 600, Height = 500, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();

        var labels = view.GetVisualDescendants().OfType<RatingLabel>().ToList();

        Assert.Equal([(8.3, RatingSource.Imdb), (7.9, RatingSource.Tmdb)], labels.Select(l => (l.Value!.Value, l.Source!.Value)));
        window.Close();
    }

    [AvaloniaFact]
    public void TwoRatings_FitAMediumCard_WithoutScrolling()
    {
        var card = PosterCardViewModel.For(
            FakeLibrary.Card(1, "Heat") with { Rating = 8.8, RatingFrom = RatingSource.Imdb, TmdbRating = 8.8, ImdbRating = 8.8 },
            Posters.None(), _ => { });
        var view = new PosterCard { DataContext = card };
        var window = new Window { Width = 600, Height = 500, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();

        var ratings = view.GetVisualDescendants().OfType<Marquee>().Single(line => line.Child is RatingLine);

        Assert.Equal(0, ratings.Overflow);
        window.Close();
    }

    [Fact]
    public void Sizes_ScrollText_WhileTheSwitchAndWindowsBothAllowIt()
    {
        Assert.True(UiSizes.For(new AppSettings(), 1200).ScrollText);
        Assert.False(UiSizes.For(new AppSettings(), 1200, animations: false).ScrollText);
        Assert.False(UiSizes.For(new AppSettings { ScrollLongText = false }, 1200).ScrollText);
    }

    [Fact]
    public void GridCells_HoldAThirdLine_AndAFourthWhereRatingsWrap()
    {
        var medium = UiSizes.For(new AppSettings { ScrollLongText = false }, 1200);
        var smallScrolling = UiSizes.For(new AppSettings { PosterSize = PosterSize.Small }, 1200);
        var smallStill = UiSizes.For(new AppSettings { PosterSize = PosterSize.Small, ScrollLongText = false }, 1200);

        Assert.Equal(medium.PosterHeight + 86, medium.PosterCellHeight); // two ratings fit a medium card
        Assert.Equal(smallScrolling.PosterHeight + 86, smallScrolling.PosterCellHeight);
        Assert.Equal(smallStill.PosterHeight + 106, smallStill.PosterCellHeight);
    }

    // The headless render timer hands out frame times from a real stopwatch, which a test cannot move, so the line's
    // 2 s rest is waited out.
    [Collection(RealTime.Name)]
    public sealed class RealFrames
    {
        [AvaloniaFact]
        public async Task AnimationFrames_MoveALongLine_AfterItsRest()
        {
            var (line, _, window) = Show(Long, scrolling: true);
            var shown = DateTime.UtcNow;

            await Ui.WaitUntil(() =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                return line.Offset > 0;
            });

            Assert.True(DateTime.UtcNow - shown > TimeSpan.FromSeconds(1.5));
            window.Close();
        }
    }
}
