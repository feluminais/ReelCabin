using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// A page the person has left is let go. A page that stays reachable (held by an event of a long-lived service, a cache
/// or a timer) keeps its data and controls in memory for as long as the app runs, one more copy each time it is opened.
/// Each test opens a page in the shell over <see cref="GoldenWorld"/>, waits until it has loaded, leaves it, collects,
/// and checks through a <see cref="WeakReference"/> that the page is gone.
/// </summary>
/// <remarks>
/// Title, list and results pages are made for each visit, so their view model and view must both go. The sidebar's
/// pages are the shell's for its lifetime by design, so for them only the view built to show them must go. Leaving
/// means Back to Home and then a sidebar page, as the history keeps a page Back left for Forward until something else is
/// opened. The page is taken and dropped in <see cref="Leave"/>, a method of its own, so no local of the test holds it.
/// </remarks>
public sealed class PageLeakTests
{
    private const int Width = 1280;
    private const int Height = 800;

    public static TheoryData<string> SidebarPages => new()
    {
        MainWindowViewModel.HomePage,
        MainWindowViewModel.MoviesPage,
        MainWindowViewModel.ShowsPage,
        MainWindowViewModel.CollectionsPage,
        MainWindowViewModel.ArchivePage,
        MainWindowViewModel.WatchlistPage,
        MainWindowViewModel.ReviewPage,
        MainWindowViewModel.FoldersPage,
        MainWindowViewModel.SettingsPage,
    };

    [AvaloniaFact]
    public Task FilmPage_IsLetGo_OnceLeft() =>
        AssertLetGo(shell => shell.OpenTitle(GoldenWorld.FilmId), page => page is TitleViewModel { IsLoaded: true });

    [AvaloniaFact]
    public Task ShowPage_WithItsEpisodeGraph_IsLetGo_OnceLeft() =>
        AssertLetGo(shell => shell.OpenTitle(GoldenWorld.ShowId), page => page is TitleViewModel { IsLoaded: true, Graph.IsComplete: true });

    [AvaloniaFact]
    public Task OnlineTitlePage_IsLetGo_OnceLeft() =>
        AssertLetGo(shell => shell.OpenOnlineTitle(603, TitleKind.Movie), page => page is TitleViewModel { IsLoaded: true } or TitleViewModel { LoadFailed: true });

    [AvaloniaFact]
    public Task RecentlyAddedList_IsLetGo_OnceLeft() =>
        AssertLetGo(shell => ((HomeViewModel)shell.CurrentPage).OpenRecentAllCommand.Execute(null), page => page is ListViewModel { IsLoaded: true });

    [AvaloniaFact]
    public Task ContinueWatchingList_IsLetGo_OnceLeft() =>
        AssertLetGo(shell => ((HomeViewModel)shell.CurrentPage).OpenContinueAllCommand.Execute(null), page => page is ListViewModel { IsLoaded: true });

    [AvaloniaFact]
    public Task GenreResults_AreLetGo_OnceLeft() =>
        AssertLetGo(shell => shell.OpenBrowse(new BrowseTarget("Drama", [new TitleFilter(Genre: "Drama")])),
            page => page is BrowseViewModel { IsLoaded: true, DiscoveryTask.IsCompleted: true });

    // Back before the page has loaded: its load lands on a page that was already closed, and must not start the
    // "Updated ... ago" timer there, as nothing would stop it and the clock's timer would keep the page.
    [AvaloniaFact]
    public async Task FilmPage_LeftBeforeItLoaded_IsLetGo()
    {
        using var world = new GoldenWorld();
        var shell = world.Shell();
        var window = new MainWindow { DataContext = shell, Width = Width, Height = Height };
        window.Show();
        try
        {
            await OpenHome(world, shell);
            using var left = new ManualResetEventSlim(); // holds the load, which could otherwise end before Back
            world.Library.OnQuery = query =>
            {
                if (query == nameof(FakeLibrary.Title)) left.Wait(TimeSpan.FromSeconds(10));
            };
            var page = OpenAndLeaveAtOnce(shell, GoldenWorld.FilmId);
            left.Set();
            await Ui.WaitUntil(() => page.Target is TitleViewModel { IsLoaded: true } or null);
            Collect();

            Assert.False(page.IsAlive, "TitleViewModel stayed reachable after it was left before it loaded.");
        }
        finally
        {
            window.Close();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndLeaveAtOnce(MainWindowViewModel shell, int titleId)
    {
        shell.OpenTitle(titleId);
        var page = shell.CurrentPage;
        Assert.True(page is TitleViewModel { IsLoaded: false });
        shell.Back();
        shell.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(shell);
        return new WeakReference(page);
    }

    [AvaloniaTheory]
    [MemberData(nameof(SidebarPages))]
    public async Task SidebarPage_View_IsLetGo_OnceLeft(string key)
    {
        using var world = new GoldenWorld();
        var shell = world.Shell();
        var window = new MainWindow { DataContext = shell, Width = Width, Height = Height };
        window.Show();
        try
        {
            await OpenHome(world, shell);
            shell.NavigateCommand.Execute(key);
            Ui.Arrive(shell);
            await Ui.WaitUntil(() => Loaded(shell.CurrentPage));
            await Golden.Settle(window);

            var left = Leave(shell, window, then: key == MainWindowViewModel.SettingsPage ? MainWindowViewModel.HomePage : MainWindowViewModel.SettingsPage);
            Collect();

            Assert.False(left.View.IsAlive, $"The view of the {key} page ({left.ViewType}) stayed reachable after the page was left.");
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task AssertLetGo(Action<MainWindowViewModel> open, Func<object, bool> loaded)
    {
        using var world = new GoldenWorld();
        var shell = world.Shell();
        var window = new MainWindow { DataContext = shell, Width = Width, Height = Height };
        window.Show();
        try
        {
            await OpenHome(world, shell);
            open(shell);
            Ui.Arrive(shell);
            await Ui.WaitUntil(() => loaded(shell.CurrentPage));
            await Golden.Settle(window);

            var left = Leave(shell, window, then: MainWindowViewModel.SettingsPage);
            Collect();

            Assert.False(left.Page.IsAlive, $"{left.PageType} stayed reachable after the page was left.");
            Assert.False(left.View.IsAlive, $"The page's view ({left.ViewType}) stayed reachable after the page was left.");
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task OpenHome(GoldenWorld world, MainWindowViewModel shell)
    {
        world.Library.RaiseChanged(); // what a finished scan does: Home reads the library
        await Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
    }

    // Takes the open page and its view, goes Back and then to another sidebar page, and returns only weak references.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Left Leave(MainWindowViewModel shell, MainWindow window, string then)
    {
        var page = shell.CurrentPage;
        var view = PageView(window);
        Assert.Same(page, view.DataContext);

        shell.Back();
        Ui.Arrive(shell);
        shell.NavigateCommand.Execute(then);
        Ui.Arrive(shell);
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
        Assert.NotSame(page, shell.CurrentPage);
        Assert.NotSame(view, PageView(window));
        return new Left(new WeakReference(page), new WeakReference(view), page.GetType().Name, view.GetType().Name);
    }

    // Avalonia lets go of removed controls in dispatcher jobs and on the next frame, so both run between collections.
    private static void Collect()
    {
        for (var round = 0; round < 2; round++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Ui.Flush();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    private static Control PageView(MainWindow window) =>
        window.FindControl<ContentControl>("PageHost")?.Presenter?.Child ?? throw new InvalidOperationException("The page host shows no page.");

    private static bool Loaded(object page) => page switch
    {
        HomeViewModel home => home.IsLoaded,
        TitleGridViewModel grid => grid.IsLoaded,
        CollectionsViewModel collections => collections.IsLoaded,
        ArchiveViewModel archive => archive.IsLoaded,
        WatchlistViewModel watchlist => watchlist.IsLoaded,
        ReviewViewModel review => review.IsLoaded,
        FoldersViewModel folders => folders.IsLoaded,
        SettingsViewModel settings => settings.PlayerStatus.Length > 0,
        _ => throw new InvalidOperationException($"No load check for {page.GetType().Name}."),
    };

    private sealed record Left(WeakReference Page, WeakReference View, string PageType, string ViewType);
}
