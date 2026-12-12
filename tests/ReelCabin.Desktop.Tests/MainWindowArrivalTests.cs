using Avalonia.Headless.XUnit;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The page on screen follows the current page once that page's load has landed, so a page is drawn with its data.
/// </summary>
public partial class MainWindowViewModelTests
{
    // Holds the library's answers to the query named until the gate opens, so a load can't land before the test looks.
    private ManualResetEventSlim Hold(string query)
    {
        var gate = new ManualResetEventSlim();
        _library.OnQuery = name =>
        {
            if (name == query) gate.Wait();
        };
        return gate;
    }

    private int MovieQueries()
    {
        lock (_library.TitleQueries) return _library.TitleQueries.Count(q => q.Kind == TitleKind.Movie);
    }

    [AvaloniaFact]
    public async Task Movies_AreRead_BeforeThePageIsFirstOpened()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        var vm = Create();

        _library.RaiseChanged(); // startup: the database is open and the pages can read it

        await Ui.WaitUntil(() => MovieQueries() > 0, Within);
        Assert.IsType<HomeViewModel>(vm.CurrentPage);
    }

    [AvaloniaFact]
    public async Task Movies_AreReadOnce_HoweverManyChangesAScanReports()
    {
        using var gate = new ManualResetEventSlim();
        _library.OnQuery = name =>
        {
            if (name == nameof(FakeLibrary.Titles)) gate.Wait();
        };
        var grid = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(), new PageActions(_ => { }, _ => { }, _ => { }));

        for (var i = 0; i < 4; i++) _ = grid.LoadAheadAsync();
        gate.Set();
        await grid.LoadAheadAsync();
        Assert.True(grid.IsLoaded);
        await grid.LoadAheadAsync(); // loaded: a change while it is closed waits for the page to open

        Assert.Equal(1, MovieQueries());
    }

    [AvaloniaFact]
    public async Task APageOpened_TakesTheScreen_OnceItsLoadHasLanded()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        using var gate = Hold(nameof(FakeLibrary.Titles));
        var vm = Create(clock: new ManualClock()); // the arrival cap never runs out
        var home = vm.ShownPage;

        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);

        var movies = Assert.IsType<TitleGridViewModel>(vm.CurrentPage);
        Assert.Same(home, vm.ShownPage); // it has nothing to draw yet
        gate.Set();
        await Ui.WaitUntil(() => ReferenceEquals(vm.ShownPage, movies), Within);
        Assert.True(movies.IsLoaded);
        Assert.Single(movies.Items);
    }

    [AvaloniaFact]
    public void ALoadedPage_ReopenedWithNothingChanged_TakesTheScreenAtOnce()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(vm);
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);

        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);

        Assert.IsType<TitleGridViewModel>(vm.ShownPage);
    }

    [AvaloniaFact]
    public async Task ALoadedPage_ReopenedAfterTheLibraryChanged_TakesTheScreenReloaded()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        var vm = Create(clock: new ManualClock()); // the arrival cap never runs out
        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(vm);
        var movies = (TitleGridViewModel)vm.ShownPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);
        _library.TitleCards.Add(FakeLibrary.Card(2, "Heat"));
        _library.RaiseChanged();
        Flush();
        using var gate = Hold(nameof(FakeLibrary.Titles));

        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);

        Assert.IsType<HomeViewModel>(vm.ShownPage); // Movies still lists one film
        gate.Set();
        await Ui.WaitUntil(() => ReferenceEquals(vm.ShownPage, movies), Within);
        Assert.Equal(2, movies.Items.Count);
    }

    [AvaloniaFact]
    public async Task ATitlePage_TakesTheScreen_Loaded()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        using var gate = Hold(nameof(FakeLibrary.Title));
        var vm = Create(clock: new ManualClock()); // the arrival cap never runs out

        vm.OpenTitle(1);

        Assert.IsType<HomeViewModel>(vm.ShownPage);
        gate.Set();
        await Ui.WaitUntil(() => vm.ShownPage is TitleViewModel, Within);
        Assert.True(((TitleViewModel)vm.ShownPage).IsLoaded);
    }

    [AvaloniaFact]
    public async Task APageThatLoadsSlowly_TakesTheScreen_AfterAMoment()
    {
        using var gate = new ManualResetEventSlim();
        _library.OnQuery = name =>
        {
            if (name == nameof(FakeLibrary.Titles)) gate.Wait();
        };
        var clock = new ManualClock();
        var vm = Create(clock: clock);

        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Flush();
        Assert.IsType<HomeViewModel>(vm.ShownPage);

        clock.Advance(MainWindowViewModel.ArrivalCap);
        await Ui.WaitUntil(() => vm.ShownPage is TitleGridViewModel, Within);
        Assert.False(((TitleGridViewModel)vm.ShownPage).IsLoaded);

        gate.Set();
        await Ui.WaitUntil(() => vm.ShownPage is TitleGridViewModel { IsLoaded: true }, Within);
    }

    [AvaloniaFact]
    public async Task ThePageBefore_KeepsItsSelection_UntilItLeavesTheScreen()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        await Ui.WaitUntil(() => vm.ShownPage is TitleGridViewModel { IsLoaded: true }, Within);
        var movies = (TitleGridViewModel)vm.ShownPage;
        movies.Selection.Toggle((PosterCardViewModel)movies.Items[0]);
        using var gate = Hold(nameof(FakeLibrary.Titles));

        vm.NavigateCommand.Execute(MainWindowViewModel.ShowsPage);

        Assert.Same(movies, vm.ShownPage);
        Assert.Equal(1, movies.Selection.Count); // still on screen: nothing on it changes
        gate.Set();
        await Ui.WaitUntil(() => ReferenceEquals(vm.ShownPage, vm.CurrentPage), Within);
        Assert.Equal(0, movies.Selection.Count);
    }

    [AvaloniaFact]
    public async Task APageLeftBeforeItsLoadLanded_NeverTakesTheScreen()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        using var gate = Hold(nameof(FakeLibrary.Title));
        var vm = Create();
        var home = vm.ShownPage;

        vm.OpenTitle(1);
        var title = (TitleViewModel)vm.CurrentPage;
        Assert.True(vm.Back());

        Assert.Same(home, vm.ShownPage);
        gate.Set();
        await Ui.WaitUntil(() => title.IsLoaded, Within);
        Flush();
        Assert.Same(home, vm.ShownPage);
    }
}
