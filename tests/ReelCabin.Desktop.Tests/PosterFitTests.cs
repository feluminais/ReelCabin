using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class PosterFitTests
{
    [AvaloniaTheory]
    [InlineData("Movies")]
    [InlineData("Recently added")]
    [InlineData("Watchlist")]
    [InlineData("Collections")]
    [InlineData("Inside collection")]
    public async Task Tiles_FitWholeRowsAtTheHomeWidth(string page)
    {
        var world = new CardWorld();
        for (var i = 1; i <= 18; i++)
        {
            world.Library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i}"));
            world.Library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
            world.Watchlist.Listed.Add(FakeWatchlist.Entry(i, $"Film {i}"));
            world.AddCollection(i, $"Collection {i}", i);
        }
        world.AddCollection(19, "All", Enumerable.Range(1, 18).ToArray());

        Control view = page switch
        {
            "Movies" => new GridView { DataContext = await world.Grid() },
            "Collections" or "Inside collection" => new CollectionsView { DataContext = await world.Collections() },
            "Recently added" => new ListView { DataContext = await world.List(ListKind.RecentlyAdded) },
            _ => new CardPageView { DataContext = await Watchlist(world) },
        };
        if (view.DataContext is CollectionsViewModel collections && page == "Inside collection") collections.OpenCollection(19);
        if (view.DataContext is ListViewModel list) list.ShowAsTilesCommand.Execute(null);
        var scroll = view.FindControl<ScrollViewer>("Scroller")!;
        var cards = view.FindControl<ItemsRepeater>("Cards")!;
        var window = new Window { Width = 900, Height = 520, Content = view };
        window.Show();
        try
        {
            foreach (var (columns, percent, scale) in new[] { (6, 75, 1.5), (5, 100, 1.25) })
            {
                var sizes = UiSizes.For(new AppSettings { PosterSizePercent = percent }, 1100);
                window.SetRenderScaling(scale);
                sizes.Apply(window.Resources, scale);
                var width = columns * sizes.PosterWidth + (columns - 1) * sizes.PosterGap;
                foreach (var autoHide in new[] { false, true })
                {
                    scroll.AllowAutoHide = autoHide;
                    CheckRow(width - 4, columns - 1, sizes);
                    CheckRow(width, columns, sizes);
                    CheckRow(width + 4, columns, sizes);
                }
            }
        }
        finally
        {
            window.Close();
        }

        void CheckRow(double available, int expected, UiSizes sizes)
        {
            var pitch = sizes.PosterWidth + sizes.PosterGap;
            window.Width = available;
            Ui.Flush();
            window.UpdateLayout();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            var row = cards.Children.Where(c => c.Bounds.Y == 0 && c.Bounds.X >= 0)
                .OrderBy(c => c.Bounds.X).ToList();
            Assert.Equal(expected, row.Count);
            for (var i = 0; i < row.Count; i++)
                Assert.Equal(i * pitch, row[i].Bounds.Left, 0.5);
            Assert.True(row[^1].Bounds.Right <= available);
            Assert.Equal(sizes.PosterWidth, row[^1].Bounds.Width, 0.5);
        }
    }

    private static async Task<WatchlistViewModel> Watchlist(CardWorld world)
    {
        var page = new WatchlistViewModel(world.Watchlist, world.Hub, Posters.None(), _ => { }, (_, _) => { });
        await page.RefreshAsync();
        return page;
    }
}
