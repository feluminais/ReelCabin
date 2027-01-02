using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The "More like this" row at the foot of a title's page.</summary>
public sealed class SimilarTitlesRowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-similar-").FullName;
    private readonly CardWorld _world = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private FakeLibrary Library => _world.Library;

    private TitleViewModel PageOf(int titleId, TitleServices? services = null) =>
        new(titleId, services ?? _world.Services(), new TitleNavigation(() => { }, () => { }, _ => { }, OpenTitle: _world.Opened.Add, Cards: _world.Menu));

    // Film 1, with the films of these ids like it.
    private async Task<TitleViewModel> FilmPage(params int[] similar)
    {
        if (Library.TitleCards.Count == 0) _world.AddFilms(30);
        Library.Details[1] = FakeLibrary.Movie(1, "Film 001");
        Library.Similar[1] = similar;
        var page = PageOf(1);
        await page.OpenAsync();
        return page;
    }

    private static string[] Names(TitleViewModel page) => page.Similar.Cards.Select(c => c.Name).ToArray();

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Ui.Flush();
            window.UpdateLayout();
        }
    }

    private static (TitleView View, Window Window) Shown(TitleViewModel page, double width = 1000, double height = 700)
    {
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = width, Height = height, Content = view };
        window.Resources["SmoothScrolling"] = false;
        window.Show();
        Settle(window);
        return (view, window);
    }

    private static T Named<T>(Visual view, string name)
        where T : Control =>
        view.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && c.FindAncestorOfType<SimilarTitlesView>() is not null);

    private static Button Poster(Visual view, string name) =>
        view.GetVisualDescendants().OfType<PosterCard>().Single(c => c.DataContext is PosterCardViewModel card && card.Name == name)
            .GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("card"));

    [AvaloniaFact]
    public async Task TheRow_KeepsTheLibrarysOrder_AndACardOpensItsTitle()
    {
        var page = await FilmPage(7, 3, 5);

        Assert.Equal(["Film 007", "Film 003", "Film 005"], Names(page));
        Assert.Contains((nameof(ILibrary.SimilarTo), HomeViewModel.RowLimit), Library.Limits);
        page.Similar.Cards[0].OpenCommand.Execute(null);
        page.Similar.Cards[1].OpenTitleCommand.Execute(null);
        Assert.Equal([7, 3], _world.Opened);
    }

    [AvaloniaFact]
    public async Task ACard_HasTheMenu_OfACardInMovies()
    {
        var page = await FilmPage(7);
        var grid = await _world.Grid();

        Assert.Equal(grid.Card("Film 007").MenuEntries().Headers(), page.Similar.Cards[0].MenuEntries().Headers());
    }

    [AvaloniaFact]
    public async Task ACardsRatings_FollowTheSwitchesForCards()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(new AppSettings { TmdbKey = "t", OmdbKey = "o", Ratings = new RatingVisibility { CardTmdb = false } });
        Library.TitleCards.Add(FakeLibrary.Card(2, "Heat") with { Rating = 7.9, TmdbRating = 7.9, ImdbRating = 8.3 });
        Library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        Library.Similar[1] = [2];
        var page = PageOf(1, _world.Services() with { Ratings = new RatingSwitches(store) });

        await page.RefreshAsync();
        await page.Similar.RefreshAsync();

        Assert.Equal([RatingSource.Imdb], page.Similar.Cards[0].Ratings.Select(r => r.Source));
    }

    [AvaloniaFact]
    public async Task AChangeInTheLibrary_UpdatesTheRow_AndKeepsTheCardsThatStay()
    {
        var page = await FilmPage(7, 3);
        var stays = page.Similar.Cards[1];

        Library.Similar[1] = [3, 9];
        await page.OpenAsync();

        Assert.Equal(["Film 003", "Film 009"], Names(page));
        Assert.Same(stays, page.Similar.Cards[0]);
    }

    [AvaloniaFact]
    public async Task ATitleGoneFromTheLibrary_LosesItsRow()
    {
        var page = await FilmPage(7, 3);

        Library.Details.Remove(1);
        Library.Similar.Remove(1);
        await page.OpenAsync();

        Assert.True(page.NotFound);
        Assert.False(page.Similar.HasCards);
    }

    [AvaloniaFact]
    public async Task APageThatCannotBeRead_IsReportedOnce()
    {
        Library.OnQuery = _ => throw new IOException("The drive is gone.");

        await PageOf(1).OpenAsync();

        Assert.Single(_world.Hub.Recent);
    }

    [AvaloniaFact]
    public async Task AnOnlineTitle_IsNotAskedAbout()
    {
        _world.Titles.Search.Details = new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, "x", 7.9, null, 170, []);
        var page = _world.Titles.OnlinePage(949, TitleKind.Movie);

        await page.OpenAsync();

        Assert.False(page.Similar.HasCards);
        Assert.DoesNotContain(Library.Limits, l => l.Query == nameof(ILibrary.SimilarTo));
    }

    // ---- On screen ----

    [AvaloniaFact]
    public async Task WithNothingSimilar_ThereIsNoHeadingAndNoRoomKept()
    {
        var (view, window) = Shown(await FilmPage());

        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "More like this" && t.IsEffectivelyVisible);
        Assert.Equal(0, view.GetVisualDescendants().OfType<SimilarTitlesView>().Single().Bounds.Height);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(TitleKind.Movie)]
    [InlineData(TitleKind.Show)]
    public async Task TheRow_IsUnderTheFilesOrEpisodes_AndScrollsWithThePage(TitleKind kind)
    {
        await FilmPage(7, 3, 5);
        if (kind == TitleKind.Show)
        {
            Library.Details[1] = FakeLibrary.Show(1, "Dark", FakeLibrary.Season(1, 1,
                [.. Enumerable.Range(1, 60).Select(e => FakeLibrary.Episode(100 + e, 1, e, $"Episode {e}", 200 + e))]));
        }

        var page = PageOf(1);
        await page.OpenAsync();
        var (view, window) = Shown(page);
        var scroller = view.FindControl<ScrollViewer>("PageScroller")!;
        var list = view.FindControl<ItemsControl>("List")!;
        var heading = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "More like this");

        scroller.ScrollToEnd();
        Settle(window);

        var top = heading.TranslatePoint(default, window)!.Value.Y;
        Assert.True(top >= list.TranslatePoint(new Point(0, list.Bounds.Height), window)!.Value.Y, "the row is above the end of the list");
        Assert.InRange(top, 0, window.Height);
        Assert.InRange(Poster(view, "Film 007").TranslatePoint(default, window)!.Value.Y, top, window.Height);
        // An episode's row ends in a line, so a second one under the last would show double.
        var rules = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("rule") && b.IsEffectivelyVisible);
        Assert.Equal(kind == TitleKind.Movie ? 1 : 0, rules.Count());
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheRow_PagesWithItsArrows_AndItsCardsAreNamedForANarrator()
    {
        var (view, window) = Shown(await FilmPage([.. Enumerable.Range(2, 20)]));
        var row = Named<ScrollViewer>(view, "Row");
        Assert.True(row.Extent.Width > row.Viewport.Width, "the row must overflow for this test");

        Named<Button>(view, "Next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(row.Offset.X > 0);
        Named<Button>(view, "Previous").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, row.Offset.X);

        Assert.Equal("Film 002", AutomationProperties.GetName(Poster(view, "Film 002")));
        Assert.All(["Previous", "Next"], name => Assert.Equal(name, AutomationProperties.GetName(Named<Button>(view, name))));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AShortRow_HasNoArrows()
    {
        var (view, window) = Shown(await FilmPage(7, 3));

        Assert.All(["Previous", "Next"], name => Assert.False(Named<Button>(view, name).IsVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Tab_ReachesACard_AndBringsItIntoView()
    {
        var (view, window) = Shown(await FilmPage(7, 3), height: 420);
        var scroller = view.FindControl<ScrollViewer>("PageScroller")!;
        Assert.Equal(0, scroller.Offset.Y);

        Poster(view, "Film 007").Focus(NavigationMethod.Tab);
        Settle(window);

        var top = Poster(view, "Film 007").TranslatePoint(default, window)!.Value.Y;
        Assert.True(scroller.Offset.Y > 0 && top >= 0 && top < window.Height, $"the card is at {top}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task HidingACard_TakesItOffTheRow_AndTheFocusStaysNearIt()
    {
        var page = await FilmPage(7, 3, 5);
        var (view, window) = Shown(page);
        Poster(view, "Film 003").Focus(NavigationMethod.Tab);
        Settle(window);

        await page.Similar.Cards[1].MenuEntries().Choose("Hide");
        Settle(window);

        Assert.Equal(["Film 007", "Film 005"], Names(page));
        Assert.Same(Poster(view, "Film 005"), window.FocusManager?.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public async Task HidingTheLastCard_TakesTheRowAway_AndKeepsTheFocusOnThePage()
    {
        var page = await FilmPage(7);
        var (view, window) = Shown(page);
        Poster(view, "Film 007").Focus(NavigationMethod.Tab);
        Settle(window);

        await page.Similar.Cards[0].MenuEntries().Choose("Hide");
        Settle(window);

        Assert.False(page.Similar.HasCards);
        Assert.True(view.IsKeyboardFocusWithin, $"the focus is on {window.FocusManager?.GetFocusedElement()}");
        window.Close();
    }

    // A title opened from the row takes over the view on screen, and Back gives it to the first page again.
    [AvaloniaFact]
    public async Task ATitleOpenedFromTheRow_StartsAtItsOwnPlace_AndBackFindsTheRowWhereItWas()
    {
        var first = await FilmPage([.. Enumerable.Range(2, 20)]);
        Library.Details[2] = FakeLibrary.Movie(2, "Film 002");
        Library.Similar[2] = [.. Enumerable.Range(3, 20)];
        var second = PageOf(2);
        await second.OpenAsync();
        var (view, window) = Shown(first, height: 480);
        var scroller = view.FindControl<ScrollViewer>("PageScroller")!;
        var row = Named<ScrollViewer>(view, "Row");
        scroller.ScrollToEnd();
        row.Offset = new Vector(600, 0);
        Settle(window);
        var left = scroller.Offset.Y;
        Assert.True(left > 0);

        view.DataContext = second;
        Ui.FirstFrame(window);
        Assert.Equal((0d, 0d), (scroller.Offset.Y, row.Offset.X));
        Settle(window);

        view.DataContext = first;
        Ui.FirstFrame(window);
        Assert.Equal((left, 600d), (scroller.Offset.Y, row.Offset.X));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InTheApp_ThePageArrivesWithItsRow_AndBackReturnsFromASimilarTitle()
    {
        using var world = new GoldenWorld();
        world.Library.Similar[GoldenWorld.FilmId] = [8, GoldenWorld.ShowId];
        world.Library.Details[8] = FakeLibrary.Movie(8, "Her");
        using var gate = new ManualResetEventSlim();
        world.Library.OnQuery = name =>
        {
            if (name == nameof(ILibrary.SimilarTo)) gate.Wait();
        };
        var shell = world.Shell();

        shell.OpenTitle(GoldenWorld.FilmId);
        Assert.IsNotType<TitleViewModel>(shell.ShownPage); // the row would come in under the reader's eyes
        gate.Set();
        await Ui.WaitUntil(() => shell.ShownPage is TitleViewModel);
        var film = (TitleViewModel)shell.ShownPage;
        Assert.Equal(["Her", "Brassic"], Names(film));
        Assert.Contains("Open", film.Similar.Cards[0].MenuEntries().Headers());

        film.Similar.Cards[0].OpenCommand.Execute(null);
        Ui.Arrive(shell);
        Assert.Equal("Her", Assert.IsType<TitleViewModel>(shell.ShownPage).Header.Name);
        Assert.True(shell.Back());
        Ui.Arrive(shell);
        Assert.Same(film, shell.ShownPage);
    }
}
