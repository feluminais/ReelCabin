using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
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
        var home = vm.CurrentPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.ShowsPage);
        var shows = vm.CurrentPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);

        Assert.True(vm.Back());
        Assert.Same(shows, vm.CurrentPage);
        Assert.True(vm.NavItems.Single(i => i.Key == MainWindowViewModel.ShowsPage).IsSelected);
        Assert.True(vm.Back());
        Assert.Same(home, vm.CurrentPage);
        Assert.False(vm.Back());

        Assert.True(vm.Forward());
        Assert.Same(shows, vm.CurrentPage);
        Assert.True(vm.Forward());
        Assert.IsType<SettingsViewModel>(vm.CurrentPage);
        Assert.False(vm.Forward());
    }

    [AvaloniaFact]
    public void Backspace_GoesBack_AndRight_GoesForward_UnlessATextBoxHasTheFocus()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        var home = vm.CurrentPage;
        vm.NavigateCommand.Execute(MainWindowViewModel.ShowsPage);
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
        var movies = vm.CurrentPage;
        vm.OpenTitle(1);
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
        vm.NavigateCommand.Execute(MainWindowViewModel.CollectionsPage);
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

        vm.OpenRatingSources(source);

        var settings = Assert.IsType<SettingsViewModel>(vm.CurrentPage);
        Assert.Equal(part, settings.TakeReveal());
        Assert.Null(settings.TakeReveal());
    }

    [AvaloniaFact]
    public void TheGraphSourcePickedInSettings_IsSaved()
    {
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        var settings = Assert.IsType<SettingsViewModel>(vm.CurrentPage);

        Assert.Equal(["Auto", "IMDb", "TMDB", "IMDb pack"], settings.GridOptions.Select(o => o.Label));
        Assert.Equal(GridRatings.Auto, settings.SelectedGrid?.Value);
        settings.SelectedGrid = settings.GridOptions.Single(o => o.Value == GridRatings.ImdbPack);

        Assert.Equal(GridRatings.ImdbPack, new SettingsStore(_settingsPath).Load().GridRatings);
    }
}
