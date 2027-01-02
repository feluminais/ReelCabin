using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// What a page shows in the first frame it is drawn in. A page that is put right by a job that runs after that frame
/// (a saved scroll position, data that loads once the page is open) is seen wrong first and then jumps.
/// </summary>
public sealed class FirstFrameTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-first-frame-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static Window ShownEmpty(double height = 700)
    {
        var window = new Window { Width = 1000, Height = height, Content = new Border() };
        window.Show();
        Settle(window);
        return window;
    }

    private static ScrollViewer Scroller(Control view, string name = "Scroller") => view.FindControl<ScrollViewer>(name)!;

    [AvaloniaFact]
    public async Task Grid_ComingBack_IsDrawnWhereTheViewerLeft()
    {
        for (var i = 0; i < 600; i++) _library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i:0000}"));
        var grid = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(), new PageActions(_ => { }, _ => { }, _ => { }));
        await grid.RefreshAsync();
        var window = ShownEmpty();
        var first = new GridView { DataContext = grid };
        window.Content = first;
        Settle(window);
        Scroller(first).Offset = new Vector(0, 3000);
        Settle(window);
        Assert.Equal(3000, grid.ScrollOffset, 1.0);
        window.Content = new Border(); // a title page takes its place
        Settle(window);

        var back = new GridView { DataContext = grid }; // Back builds a new view
        window.Content = back;
        Ui.FirstFrame(window);

        Assert.Equal(3000, Scroller(back).Offset.Y, 1.0);
        window.Close();
    }

    // One title's page opened from another's is drawn in the same view.
    [AvaloniaFact]
    public async Task ATitleOpenedFromAnother_IsDrawnFromItsTop_AndBackWhereTheViewerLeft()
    {
        using var world = new GoldenWorld();
        var shell = world.Shell();
        var window = new MainWindow { DataContext = shell, Width = 1280, Height = 400 };
        window.Show();
        await OpenTitle(shell, GoldenWorld.ShowId);
        Settle(window);
        PageScroller().Offset = new Vector(0, 150);
        Settle(window);

        await OpenTitle(shell, GoldenWorld.FilmId);
        Ui.FirstFrame(window);
        Assert.Equal(0, PageScroller().Offset.Y, 1.0);

        Assert.True(shell.Back());
        Ui.Arrive(shell);
        Ui.FirstFrame(window);
        Assert.Equal(150, PageScroller().Offset.Y, 1.0);
        window.Close();

        ScrollViewer PageScroller() => Scroller(window.GetVisualDescendants().OfType<TitleView>().Single(), "PageScroller");
    }

    private static async Task OpenTitle(MainWindowViewModel shell, int id)
    {
        shell.OpenTitle(id);
        Ui.Arrive(shell);
        await Ui.WaitUntil(() => shell.CurrentPage is TitleViewModel { IsLoaded: true });
    }

    // So are Movies and Shows.
    [AvaloniaFact]
    public async Task TwoGridsInOneView_AreEachDrawnWhereTheViewerLeft()
    {
        for (var i = 0; i < 600; i++)
        {
            _library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i:0000}"));
            _library.TitleCards.Add(FakeLibrary.Card(1000 + i, $"Show {i:0000}", TitleKind.Show));
        }

        var actions = new PageActions(_ => { }, _ => { }, _ => { });
        var movies = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(), actions);
        var shows = new TitleGridViewModel(TitleKind.Show, _library, _hub, Posters.None(), actions);
        await movies.RefreshAsync();
        await shows.RefreshAsync();
        var window = ShownEmpty();
        var view = new GridView { DataContext = movies };
        window.Content = view;
        Settle(window);
        Scroller(view).Offset = new Vector(0, 3000);
        Settle(window);

        view.DataContext = shows;
        Ui.FirstFrame(window);
        Assert.Equal(0, Scroller(view).Offset.Y, 1.0);

        view.DataContext = movies;
        Ui.FirstFrame(window);
        Assert.Equal(3000, Scroller(view).Offset.Y, 1.0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Settings_ComingBack_IsDrawnWhereTheViewerLeft()
    {
        var clock = new ManualClock();
        var settings = new SettingsViewModel(
            new SettingsStore(Path.Combine(_dir, "settings.json")), new PlayerDetector(_ => false, () => [], _hub), _hub,
            browsePlayer: () => Task.FromResult<string?>(null), openUrl: _ => { }, timeProvider: clock);
        var window = ShownEmpty(640);
        var first = new SettingsView { DataContext = settings };
        window.Content = first;
        Settle(window);
        settings.JumpToSectionCommand.Execute(settings.VisibleOutlineItems.Single(i => i.Id == SettingsSectionId.TitleCards));
        Settle(window);
        var left = Scroller(first, "SettingsScroller").Offset.Y;
        Assert.True(left > 100, $"left at {left}");
        window.Content = new Border();
        settings.Closed();
        Settle(window);
        clock.Advance(TimeSpan.FromMinutes(1));

        settings.Opened();
        var second = new SettingsView { DataContext = settings };
        window.Content = second;
        Ui.FirstFrame(window);

        Assert.Equal(left, Scroller(second, "SettingsScroller").Offset.Y, 1.0);
        Assert.Equal(SettingsSectionId.TitleCards, settings.ActiveOutlineSection);
        await settings.LoadPlayersAsync();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Collections_OpeningAndLeavingACollection_AreDrawnAtTheirOwnPlace()
    {
        var world = new CardWorld();
        for (var i = 1; i <= 40; i++) world.Library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i:00}"));
        for (var i = 1; i <= 80; i++) world.AddCollection(i, $"Collection {i:00}", Enumerable.Range(1, 40).ToArray());
        var page = await world.Collections();
        var window = ShownEmpty();
        var view = new CollectionsView { DataContext = page };
        window.Content = view;
        Settle(window);
        Scroller(view).Offset = new Vector(0, 900);
        Settle(window);
        Assert.Equal(900, page.ScrollOffset, 1.0);

        page.OpenCollection(1);
        Ui.FirstFrame(window);
        Assert.Equal(0, Scroller(view).Offset.Y, 1.0);

        Settle(window);
        page.CloseCollectionCommand.Execute(null);
        Ui.FirstFrame(window);
        Assert.Equal(900, Scroller(view).Offset.Y, 1.0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Home_BackFromATitle_IsDrawnWhereTheViewerLeft_ItsRowsToo()
    {
        _library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Films"));
        for (var i = 1; i <= 20; i++)
        {
            _library.Continue.Add(FakeLibrary.Resume(i, $"Film {i:00}"));
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i:00}"));
        }

        var home = new HomeViewModel(_library, _hub, Posters.None(), new PageActions(_ => { }, _ => { }, _ => { }), () => { }, () => { });
        await home.RefreshAsync();
        var window = ShownEmpty(height: 420);
        var first = new HomeView { DataContext = home };
        window.Content = first;
        Settle(window);
        Scroller(first, "Page").Offset = new Vector(0, 200);
        Scroller(first, "ContinueRow").Offset = new Vector(600, 0);
        Scroller(first, "RecentRow").Offset = new Vector(900, 0);
        Settle(window);
        Assert.Equal((200, 600, 900), Places(first));
        window.Content = new Border();
        Settle(window);

        var back = new HomeView { DataContext = home };
        window.Content = back;
        Ui.FirstFrame(window);

        Assert.Equal((200, 600, 900), Places(back));
        window.Close();
    }

    private static (double Page, double Continue, double Recent) Places(HomeView view) =>
        (Scroller(view, "Page").Offset.Y, Scroller(view, "ContinueRow").Offset.X, Scroller(view, "RecentRow").Offset.X);

    // The window also moves the focus, and the switches above the rows select an item. Neither may scroll the page.
    [AvaloniaFact]
    public async Task Home_BackFromATitle_InTheWindow_KeepsItsPlaceToo()
    {
        using var world = new GoldenWorld();
        for (var i = 1; i <= 20; i++)
        {
            world.Library.Continue.Add(FakeLibrary.Resume(1000 + i, $"Film {i:00}"));
            world.Library.Recent.Add(FakeLibrary.Card(1000 + i, $"Film {i:00}"));
        }

        var shell = world.Shell();
        var window = new MainWindow { DataContext = shell, Width = 1100, Height = 480 };
        window.Show();
        world.Library.RaiseChanged(); // startup: the database is open and the pages can read it
        await Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
        Settle(window);
        Scroller(Home(), "Page").Offset = new Vector(0, 100);
        Scroller(Home(), "ContinueRow").Offset = new Vector(900, 0);
        Scroller(Home(), "RecentRow").Offset = new Vector(900, 0);
        Settle(window);
        Assert.Equal((100, 900, 900), Places(Home()));

        shell.OpenTitle(GoldenWorld.FilmId);
        Ui.Arrive(shell);
        Settle(window);
        Assert.True(shell.Back());
        Ui.Arrive(shell);
        Settle(window);

        Assert.Equal((100, 900, 900), Places(Home()));
        window.Close();

        HomeView Home() => window.GetVisualDescendants().OfType<HomeView>().Single();
    }

    [AvaloniaFact]
    public async Task Review_ComingBack_IsDrawnWhereTheViewerLeft()
    {
        // Only the rows on screen are built, and a file with matches to pick from is taller than one without.
        for (var i = 1; i <= 90; i++)
        {
            ReviewCandidate[] matches = i % 3 == 0 ? [new(i, TitleKind.Movie, $"Film {i}", 2000), new(i + 1000, TitleKind.Movie, $"Other {i}", 2001)] : [];
            _library.Review.Add(new ReviewItem(i, $"F{i}.mkv", $"F{i}.mkv", $"F{i}", null, Core.Parsing.MediaKind.Movie, null, [], false, matches));
        }

        var page = new ReviewViewModel(new Titles(_library, _hub).Services());
        await page.RefreshAsync();

        AssertKeepsItsPlace(() => new ReviewView { DataContext = page }, 3000);
    }

    [AvaloniaFact]
    public async Task Folders_ComingBack_IsDrawnWhereTheViewerLeft()
    {
        for (var i = 1; i <= 30; i++) _library.FolderRows.Add(FakeLibrary.Folder(i, $@"D:\Folder {i}"));
        var page = new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true));
        await page.RefreshAsync();

        AssertKeepsItsPlace(() => new FoldersView { DataContext = page }, 700);
    }

    private static void AssertKeepsItsPlace(Func<Control> build, double place, double height = 700)
    {
        var window = ShownEmpty(height);
        var first = build();
        window.Content = first;
        Settle(window);
        Scroller(first).Offset = new Vector(0, place);
        Settle(window);
        Assert.Equal(place, Scroller(first).Offset.Y, 1.0);
        var atTop = RowAtTop(first);
        window.Content = new Border();
        Settle(window);

        var back = build();
        window.Content = back;
        Ui.FirstFrame(window);

        Assert.Equal(place, Scroller(back).Offset.Y, 1.0);
        Assert.Same(atTop, RowAtTop(back));
        window.Close();
    }

    // The item of the row the top edge of the list runs through.
    private static object? RowAtTop(Control view)
    {
        var scroller = Scroller(view);
        var list = scroller.GetVisualDescendants().OfType<ItemsControl>().First();
        return list.GetRealizedContainers()
            .First(row => row.TranslatePoint(new Point(0, row.Bounds.Height), scroller) is { Y: > 0 }).DataContext;
    }

    private MainWindowViewModel Shell(SharingWorld world, SharingViewModel page) => new(
        _library,
        new StatusBarViewModel(world.Hub),
        new ActivityPanelViewModel(world.Hub),
        world.Hub,
        new FoldersViewModel(_library, world.Services.GetRequiredService<IFolderActions>(), world.Hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
        new SettingsViewModel(world.Settings, new PlayerDetector(_ => false, () => [], world.Hub), world.Hub, () => Task.FromResult<string?>(null), _ => { }),
        Posters.None(),
        new Titles(_library, world.Hub).Services(),
        sharing: page);

    [AvaloniaFact]
    public async Task Sharing_IsLoaded_BeforeItIsFirstOpened()
    {
        await using var world = new SharingWorld();
        var page = SharingViewModelTests.Build(world);
        var shell = Shell(world, page);

        _library.RaiseChanged(); // startup: the database is open and the pages can read it

        await Ui.WaitUntil(() => page.IsLoaded, TimeSpan.FromSeconds(3));
        Assert.NotSame(page, shell.CurrentPage);
    }

    [AvaloniaFact]
    public async Task Sharing_ALogLineAddedWhileClosed_IsThereBeforeThePageOpens()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var anna = world.Accounts.AddPerson("Anna", null);
        var page = SharingViewModelTests.Build(world);
        await page.LoadAheadAsync();
        Assert.Empty(page.Activity);

        world.Services.GetRequiredService<SharingLog>().Add(SharingEvent.Joined, anna.Id, "Pixel 9");

        await Ui.WaitUntil(() => page.Activity.Count == 1, TimeSpan.FromSeconds(3));
    }

    [AvaloniaFact]
    public async Task Sharing_APersonAddedWhileClosed_IsThereWhenThePageTakesTheScreen()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var page = SharingViewModelTests.Build(world);
        var shell = Shell(world, page);
        await page.LoadAheadAsync();
        var before = page.People.Count;

        world.Accounts.AddPerson("Anna", null); // no library change says so
        shell.NavigateCommand.Execute(MainWindowViewModel.SharingPage);

        Assert.NotSame(page, shell.ShownPage);
        Ui.Arrive(shell);
        Assert.Equal(before + 1, page.People.Count);
    }

    [AvaloniaFact]
    public async Task Sharing_OpenedAfterItsLoad_DrawsPeopleAndLogInTheFirstFrame()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var anna = world.Accounts.AddPerson("Anna", null);
        world.Services.GetRequiredService<SharingLog>().Add(SharingEvent.Joined, anna.Id, "Pixel 9");
        var page = SharingViewModelTests.Build(world);
        await page.RefreshAsync();
        var window = ShownEmpty();

        window.Content = new SharingView { DataContext = page };
        page.Opened();
        Ui.FirstFrame(window);

        var shown = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("Anna", shown);
        Assert.Contains(shown, text => text?.Contains("Anna joined on Pixel 9", StringComparison.Ordinal) == true);
        window.Close();
        await page.RefreshAsync();
    }
}
