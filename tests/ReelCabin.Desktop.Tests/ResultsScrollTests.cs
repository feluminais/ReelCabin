using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// A results page keeps its place and its height wherever it is scrolled to, with its library titles in view or not, and
/// Back from a title lands where the viewer left without asking TMDB again.
/// </summary>
public sealed class ResultsScrollTests
{
    private const int Online = 118; // not a whole number of rows

    // At 1228 and 1420 the posters fill the width exactly, which is how the window sizes itself.
    [AvaloniaTheory]
    [InlineData(4, 1280, 800)]
    [InlineData(5, 1228, 800)]
    [InlineData(7, 1420, 900)]
    public async Task ScrollingAndComingBack_KeepThePlace(int held, int width, int height)
    {
        using var world = new GoldenWorld();
        world.Library.TitleCards.Clear();
        for (var i = 0; i < held; i++)
        {
            world.Library.TitleCards.Add(FakeLibrary.Card(1000 + i, $"Held {i:00}", TitleKind.Show) with
            {
                TmdbId = 5000 + i, Facts = new TitleFacts(["Crime"], [], []),
            });
        }

        world.Titles.Search.Discoveries = Enumerable.Range(1, Online)
            .Select(i => new SearchCandidate(i, TitleKind.Show, $"Online {i:000}", null, 2000, 200 - i, 7, null, null)).ToList();
        var shell = world.Shell();
        var window = new MainWindow { DataContext = shell, Width = width, Height = height };
        window.Show();
        shell.OpenBrowse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Crime", 1)));
        Ui.Arrive(shell);
        var page = (BrowseViewModel)shell.CurrentPage;
        await Ui.WaitUntil(() => page.MoreItems.Count == Online);
        Settle(window);
        var tall = Scroller(window).Extent.Height;
        var end = tall - Scroller(window).Viewport.Height;

        foreach (var place in new[] { 300, 800, 1203, 2500, 4000, 900, end })
        {
            Scroller(window).Offset = new Vector(0, place);
            Settle(window);
            Assert.Equal((place, tall), (Scroller(window).Offset.Y, Scroller(window).Extent.Height));

            shell.OpenOnlineTitle(7, TitleKind.Show);
            Ui.Arrive(shell);
            Settle(window);
            Assert.True(shell.Back());
            Ui.Arrive(shell);
            Ui.FirstFrame(window);
            Assert.Equal(place, Scroller(window).Offset.Y, 1.0);
            await page.DiscoveryTask;
            Settle(window);
            Assert.Equal((place, tall), (Scroller(window).Offset.Y, Scroller(window).Extent.Height));
        }

        Assert.Single(world.Titles.Search.Discovered);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(944, 5)] // five cells of 176 and the four gaps between them
    [InlineData(943, 4)]
    [InlineData(1135, 5)]
    public void AGridsHeight_IsThatOfItsRows(double width, int columns)
    {
        var cells = new ItemsRepeater
        {
            ItemsSource = Enumerable.Range(0, 23).ToList(),
            Layout = new PosterGridLayout { MinItemWidth = 176, MinItemHeight = 300, MinColumnSpacing = 16, MinRowSpacing = 10 },
        };
        var window = new Window { Width = 1400, Height = 500, Content = new ScrollViewer { Width = width, Content = cells } };
        window.Show();
        Settle(window);

        Assert.Equal(Math.Ceiling(23.0 / columns) * 310 - 10, cells.Bounds.Height);
        Assert.Equal(columns, cells.Children.Count(c => c.Bounds is { Y: 0, Width: 176, Height: 300 } && cells.GetElementIndex(c) >= 0));
        window.Close();
    }

    // As in the poster dialogs, which give no cell height.
    [AvaloniaFact]
    public void AGridWithoutACellHeight_IsAsHighAsItsContent()
    {
        var cells = new ItemsRepeater
        {
            ItemsSource = Enumerable.Range(0, 23).ToList(),
            ItemTemplate = new FuncDataTemplate<int>((_, _) => new Border { Height = 120 }),
            Layout = new PosterGridLayout { MinItemWidth = 176, MinColumnSpacing = 16, MinRowSpacing = 10 },
        };
        var window = new Window { Width = 1400, Height = 900, Content = new ScrollViewer { Width = 944, Content = cells } };
        window.Show();
        Settle(window);

        Assert.Equal(5 * 130 - 10, cells.DesiredSize.Height);
        window.Close();
    }

    // As a drag to the front moves it (see CardDrag).
    [AvaloniaFact]
    public void CardsThatMove_AreShownInTheirNewOrder()
    {
        var items = new BulkObservableCollection<string>();
        items.ReplaceAll(Enumerable.Range(0, 23).Select(i => $"Card {i}"));
        var cells = new ItemsRepeater { ItemsSource = items, Layout = new PosterGridLayout { MinItemWidth = 176, MinItemHeight = 300 } };
        var window = new Window { Width = 1000, Height = 500, Content = new ScrollViewer { Content = cells } };
        window.Show();
        Settle(window);

        items.Move(3, 1);
        items.Move(0, 1);
        Settle(window);

        var row = cells.Children.Where(c => cells.GetElementIndex(c) >= 0 && c.Bounds.Y == 0).OrderBy(c => c.Bounds.X).Select(c => c.DataContext);
        Assert.Equal(items.Take(5), row);
        window.Close();
    }

    private static ScrollViewer Scroller(Window window) =>
        window.GetVisualDescendants().OfType<CardPageView>().Single().FindControl<ScrollViewer>("Scroller")!;

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
