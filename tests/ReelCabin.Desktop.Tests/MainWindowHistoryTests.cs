using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>Back and Forward through the pages, by key and by method.</summary>
public partial class MainWindowViewModelTests
{
    [AvaloniaFact]
    public void BackAndForward_ReturnToThePagesLeft_AndMarkTheirSidebarItem()
    {
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);
        var home = vm.CurrentPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.ShowsPage);
        Ui.Arrive(vm);
        var shows = vm.CurrentPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(vm);

        Assert.True(vm.Back());
        Ui.Arrive(vm);
        Assert.Same(shows, vm.CurrentPage);
        Assert.True(vm.NavItems.Single(i => i.Key == MainWindowViewModel.ShowsPage).IsSelected);
        Assert.True(vm.Back());
        Ui.Arrive(vm);
        Assert.Same(home, vm.CurrentPage);
        Assert.False(vm.Back());

        Assert.True(vm.Forward());
        Ui.Arrive(vm);
        Assert.Same(shows, vm.CurrentPage);
        Assert.True(vm.Forward());
        Ui.Arrive(vm);
        Assert.IsType<SettingsViewModel>(vm.CurrentPage);
        Assert.False(vm.Forward());
    }

    private static BrowseTarget Genre(string name) => BrowseTarget.Of(new Facet(FacetKind.Genre, name, 1));

    [AvaloniaFact]
    public async Task ResultsPage_OpensWithTheFiltersOfTheLastOne_ForHalfAnHour()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Heat") with { Rating = 8.5, Facts = new TitleFacts(["Crime", "Drama"], [], [], "en", null) });
        _library.TitleCards.Add(FakeLibrary.Card(2, "Low") with { Rating = 4, Facts = new TitleFacts(["Drama"], [], [], "en", null) });
        var clock = new ManualClock();
        var vm = Create(clock: clock);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();

        async Task<BrowseViewModel> Open(string genre)
        {
            vm.OpenBrowse(Genre(genre));
            var page = (BrowseViewModel)vm.CurrentPage;
            await Ui.WaitUntil(() => page is { IsLoaded: true, DiscoveryTask.IsCompleted: true }, Within);
            return page;
        }

        var first = await Open("Drama");
        Assert.Equal(2, first.Items.Count);
        first.Filter.SelectedRating = first.Filter.Ratings.Single(r => r.Value is 8.0);
        first.Filter.SelectedGenre = first.Filter.Genres.Single(g => g.Value is "Crime");
        first.Filter.Text = "hea";
        first.Filter.MinimumVotesText = "101";
        first.Filter.MaximumVotesText = "12345";
        first.Filter.MainOnly = true;

        // Straight from one results page to the next, then with another page in between.
        var second = await Open("Drama");
        Assert.Equal("Filters (2)", second.Filter.ButtonText);
        Assert.Equal("", second.Filter.Text);
        Assert.Equal(["Heat"], second.Items.Select(c => c.Name));
        Assert.Equal("101", second.Filter.MinimumVotesText);
        Assert.Equal("12345", second.Filter.MaximumVotesText);
        Assert.True(second.Filter.MainOnly);
        Assert.False(second.Filter.SecondaryOnly);

        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        clock.Advance(MainWindowViewModel.KeepFiltersFor - TimeSpan.FromSeconds(1));
        var third = await Open("Comedy"); // no title here has the genre picked
        Assert.Equal("Crime", third.Filter.SelectedGenre?.Value);
        Assert.Equal(8.0, third.Filter.SelectedRating?.Value);

        third.Filter.ClearCommand.Execute(null);
        Assert.Equal("Filters", (await Open("Drama")).Filter.ButtonText);

        ((BrowseViewModel)vm.CurrentPage).Filter.DownloadedOnly = true;
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        clock.Advance(MainWindowViewModel.KeepFiltersFor);
        var late = await Open("Drama");
        Assert.Equal("Filters", late.Filter.ButtonText);
        Assert.Equal("20", late.Filter.MinimumVotesText);
        window.Close();
    }

    [AvaloniaFact]
    public void Backspace_GoesBack_AndRight_GoesForward_UnlessATextBoxHasTheFocus()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);
        var home = vm.CurrentPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.ShowsPage);
        Ui.Arrive(vm);
        var shows = vm.CurrentPage;
        Flush();

        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        Flush();
        Assert.Same(home, vm.CurrentPage);

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Flush();
        Assert.Same(shows, vm.CurrentPage);

        window.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
        Flush();
        Assert.Same(home, vm.CurrentPage);

        vm.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(vm);
        Flush();
        var box = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        box.Focus();
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, "\b");
        Flush();
        Assert.IsType<SettingsViewModel>(vm.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Escape_OnATitlePage_GoesBack_ButNotFromAPageTheSidebarOpens()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(vm);
        var movies = vm.CurrentPage;
        vm.OpenTitle(1);
        Ui.Arrive(vm);
        await Ui.WaitUntil(() => vm.CurrentPage is TitleViewModel { IsLoaded: true }, Within);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.Same(movies, vm.CurrentPage);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.Same(movies, vm.CurrentPage);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Escape)]
    [InlineData(PhysicalKey.Backspace)]
    public async Task EscapeOrBackspace_InACollection_GoesBackToTheCollections(PhysicalKey key)
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Alien"));
        _library.CollectionRows.Add((1, "Alien saga", [1]));
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);
        vm.NavigateCommand.Execute(MainWindowViewModel.CollectionsPage);
        Ui.Arrive(vm);
        var page = Assert.IsType<CollectionsViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded, Within);
        page.OpenCollection(1);
        Flush();

        window.KeyPressQwerty(key, RawInputModifiers.None);
        Flush();

        Assert.Same(page, vm.CurrentPage);
        Assert.False(page.IsOpen);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Escape_WhileAddingToACollection_EndsAdding_ThenLeavesTheCollection()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Alien"));
        _library.CollectionRows.Add((1, "Alien saga", [1]));
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.NavigateCommand.Execute(MainWindowViewModel.CollectionsPage);
        Ui.Arrive(vm);
        var page = Assert.IsType<CollectionsViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded, Within);
        page.OpenCollection(1);
        page.StartAdding();
        Flush();
        window.Focus(); // the add box takes Escape itself

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.False(page.IsAdding);
        Assert.True(page.IsOpen);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.False(page.IsOpen);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(GridRatings.Tmdb, SettingsPart.TmdbKey)]
    [InlineData(GridRatings.Imdb, SettingsPart.OmdbKey)]
    [InlineData(GridRatings.ImdbPack, SettingsPart.ImdbPack)]
    public void ASourceNotSetUp_OpensSettingsAtWhatSetsItUp(GridRatings source, SettingsPart part)
    {
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);

        vm.OpenRatingSources(source);
        Ui.Arrive(vm);

        var settings = Assert.IsType<SettingsViewModel>(vm.CurrentPage);
        Assert.Equal(part, settings.TakeReveal());
        Assert.Null(settings.TakeReveal());
    }

    [AvaloniaFact]
    public void TheGraphSourcePickedInSettings_IsSaved()
    {
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(vm);
        var settings = Assert.IsType<SettingsViewModel>(vm.CurrentPage);

        Assert.Equal(["Auto", "IMDb", "TMDB", "IMDb pack"], settings.GridOptions.Select(o => o.Label));
        Assert.Equal(GridRatings.Auto, settings.SelectedGrid?.Value);
        settings.SelectedGrid = settings.GridOptions.Single(o => o.Value == GridRatings.ImdbPack);

        Assert.Equal(GridRatings.ImdbPack, new SettingsStore(_settingsPath).Load().GridRatings);
    }
}
