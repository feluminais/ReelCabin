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

    // The widest values, at every tile size, text size and window step, with and without vote counts.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoRatings_ShowWhole_AtEveryTileAndTextSize(bool votes)
    {
        var card = PosterCardViewModel.For(
            FakeLibrary.Card(1, "Heat") with
            {
                Rating = 10, RatingFrom = RatingSource.Imdb, TmdbRating = 10, ImdbRating = 10, TmdbVotes = 999_900, ImdbVotes = 999_900,
            },
            Posters.None(), _ => { }).Limit(new RatingVisibility { ShowVoteCounts = votes });
        var resume = PosterCardViewModel.For(
            FakeLibrary.Resume(2, "Arcane", episode: "S01E04", position: 600, duration: 2400) with
            {
                Kind = TitleKind.Show, Rating = 10, RatingFrom = RatingSource.Imdb, TmdbRating = 10, ImdbRating = 10,
                TmdbVotes = 999_900, ImdbVotes = 999_900,
            },
            Posters.None(), _ => { }).Limit(new RatingVisibility { ShowVoteCounts = votes });
        var view = new PosterCard { DataContext = card };
        var continueView = new PosterCard { DataContext = resume };
        continueView.Classes.Add("homeCard");
        var window = new Window
        {
            Width = 800,
            Height = 800,
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 16, Children = { view, continueView } },
        };
        window.Show();
        try
        {
            foreach (var width in new[] { 1200, 1500, 1800, 2400, 3200 })
            foreach (var text in UiSizes.UiSizeChoices)
            for (var tile = UiSizes.MinPosterSizePercent; tile <= UiSizes.MaxPosterSizePercent; tile += 5)
            {
                var sizes = UiSizes.For(new AppSettings
                {
                    UiSizePercent = text, PosterSizePercent = tile, Ratings = new RatingVisibility { ShowVoteCounts = votes },
                }, width);
                sizes.Apply(window.Resources, 1);
                Ui.Flush();
                window.UpdateLayout();

                var at = $"{sizes.CardRatings} at tile {tile}%, text {text}%, window {width}";
                var labels = view.GetVisualDescendants().OfType<RatingLabel>().ToList();
                Assert.Equal(2, labels.Count);
                foreach (var label in labels)
                {
                    // The last part's own width: the label's is cut to the room it was given.
                    var last = label.Children[^1];
                    var right = last.TranslatePoint(new Point(last.DesiredSize.Width, 0), view)!.Value.X;
                    Assert.True(right <= sizes.PosterWidth, $"{right} of {sizes.PosterWidth}: {at}");
                }

                var height = view.GetVisualDescendants().OfType<StackPanel>().First().DesiredSize.Height;
                Assert.True(height <= sizes.PosterCellHeight, $"{height} of {sizes.PosterCellHeight}: {at}");
                Assert.True(height <= sizes.RecentShelfHeight, $"{height} of {sizes.RecentShelfHeight}: {at}");
                var continueHeight = continueView.GetVisualDescendants().OfType<StackPanel>().First().DesiredSize.Height;
                Assert.True(continueHeight <= sizes.ContinueShelfHeight, $"{continueHeight} of {sizes.ContinueShelfHeight}: {at}");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Sizes_ScrollText_WhileTheSwitchAndWindowsBothAllowIt()
    {
        Assert.True(UiSizes.For(new AppSettings(), 1200).ScrollText);
        Assert.False(UiSizes.For(new AppSettings(), 1200, animations: false).ScrollText);
        Assert.False(UiSizes.For(new AppSettings { ScrollLongText = false }, 1200).ScrollText);
    }

    [Fact]
    public void GridCells_HoldAThirdLine_AndAFourthWhereRatingsStack()
    {
        var medium = UiSizes.For(new AppSettings(), 1200);
        var smallest = UiSizes.For(new AppSettings { PosterSizePercent = UiSizes.MinPosterSizePercent }, 1200);
        var votes = UiSizes.For(new AppSettings { Ratings = new RatingVisibility { ShowVoteCounts = true } }, 1200);
        var bigText = UiSizes.For(new AppSettings { PosterSizePercent = UiSizes.MinPosterSizePercent, UiSizePercent = 130 }, 1200);

        Assert.Equal((RatingLayout.Line, medium.PosterHeight + 86), (medium.CardRatings.Layout, medium.PosterCellHeight));
        Assert.Equal((medium.PosterHeight + 52, medium.PosterHeight + 74), (medium.ContinueShelfHeight, medium.RecentShelfHeight));
        Assert.Equal((RatingLayout.CompactLine, smallest.PosterHeight + 86), (smallest.CardRatings.Layout, smallest.PosterCellHeight));
        Assert.Equal((RatingLayout.Stacked, votes.PosterHeight + 106), (votes.CardRatings.Layout, votes.PosterCellHeight));
        Assert.Equal((votes.PosterHeight + 76, votes.PosterHeight + 98), (votes.ContinueShelfHeight, votes.RecentShelfHeight));
        Assert.Equal(RatingLayout.Stacked, bigText.CardRatings.Layout);
        Assert.Equal(Math.Ceiling(bigText.PosterHeight + 106 * bigText.TextScale), bigText.PosterCellHeight);
    }

    // The headless render timer hands out frame times from a real stopwatch, which a test cannot move, so the line's
    // 2 s rest is waited out.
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
