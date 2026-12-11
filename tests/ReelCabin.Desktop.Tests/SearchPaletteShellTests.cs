using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The palette inside the shell: what its choices do to the pages, and how the window shows it.</summary>
public partial class MainWindowViewModelTests
{
    private static readonly SearchCandidate MatrixHit = new(603, TitleKind.Movie, "The Matrix", null, 1999, 50, 8.2, null, null);

    [AvaloniaFact]
    public async Task Palette_KeepsTheLastSearch_ForAFewMinutes()
    {
        _library.LocalSearch = _ => [FakeLibrary.Card(1, "Heat")];
        var clock = new ManualClock();
        var vm = Create(clock: clock);
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = "heat";
        await Ui.WaitUntil(() => vm.Search.Rows.Count > 0, Within);

        vm.CloseSearchCommand.Execute(null);
        clock.Advance(SearchPaletteViewModel.KeepFor - TimeSpan.FromSeconds(1));
        _library.LocalSearch = _ => [FakeLibrary.Card(1, "Heat"), FakeLibrary.Card(2, "Heat 2")];
        vm.OpenSearchCommand.Execute(null);

        Assert.Equal("heat", vm.Search.Query);
        await Ui.WaitUntil(() => vm.Search.Rows.Any(r => r.Text == "Heat 2"), Within); // searched again

        vm.CloseSearchCommand.Execute(null);
        clock.Advance(SearchPaletteViewModel.KeepFor);
        vm.OpenSearchCommand.Execute(null);

        Assert.Equal("", vm.Search.Query);
        Assert.Empty(vm.Search.Rows);
    }

    [AvaloniaFact]
    public void Palette_OpensEmpty_AfterACommand()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.CommandList.Add(new("settings", "Open settings"));
        var vm = Create(titles);
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = ">";
        vm.Search.Rows.Single(r => r.Text == "Open settings").OpenCommand.Execute(null);
        Assert.False(vm.IsSearchOpen);

        vm.OpenSearchCommand.Execute(null);

        Assert.Equal("", vm.Search.Query);
    }

    [AvaloniaFact]
    public async Task Palette_ClearButton_EmptiesTheSearch_AndKeepsTheCaretInTheBox()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
        Flush();
        var palette = window.FindControl<SearchPalette>("Palette")!;
        var clear = palette.FindControl<Button>("ClearButton")!;
        Assert.False(clear.IsVisible);

        window.KeyTextInput("heat @year 1995");
        await vm.Search.CommitFilterCommand.ExecuteAsync(null);
        Flush();
        Assert.Equal("heat", vm.Search.Query);
        Assert.True(vm.Search.HasFilters);
        Assert.True(clear.IsVisible);

        var at = clear.TranslatePoint(new Point(clear.Bounds.Width / 2, clear.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Flush();

        Assert.Equal("", vm.Search.Query);
        Assert.False(vm.Search.HasFilters);
        Assert.False(clear.IsVisible);
        Assert.True(vm.IsSearchOpen);
        Assert.Same(palette.FindControl<TextBox>("Input"), window.FocusManager!.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Palette_LibraryHit_OpensTheTitlePage_AndClosesThePalette()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Heat");
        _library.LocalSearch = _ => [FakeLibrary.Card(1, "Heat")];
        var vm = Create();
        var home = vm.CurrentPage;
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = "heat";
        await Ui.WaitUntil(() => vm.Search.Rows.Count > 0, Within);

        vm.Search.OpenSelectedCommand.Execute(null);

        var page = Assert.IsType<TitleViewModel>(vm.CurrentPage);
        Assert.Equal(1, vm.OpenTitleId);
        Assert.False(vm.IsSearchOpen);
        page.BackCommand.Execute(null);
        Assert.Same(home, vm.CurrentPage);
    }

    [AvaloniaFact]
    public async Task Palette_OnlineHit_OpensTheOnlinePage_NotInLibrary()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.Candidates.Add(MatrixHit);
        titles.Search.Details = new TitleDetails(603, TitleKind.Movie, "The Matrix", 1999, null, "A hacker learns.", 8.2, null, 136, []);
        var clock = new ManualClock();
        var vm = Create(titles, clock: clock);
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = "matrix";
        await Ui.WaitUntil(() => vm.Search.LibraryTask.IsCompleted, Within);
        clock.Advance(SearchPaletteViewModel.OnlineDelay);
        await Ui.WaitUntil(() => vm.Search.Rows.Any(r => r.Text == "The Matrix"), Within);

        vm.Search.OpenSelectedCommand.Execute(null);

        var page = Assert.IsType<TitleViewModel>(vm.CurrentPage);
        Assert.True(page.IsOnline);
        await Ui.WaitUntil(() => page.IsLoaded, Within);
        Assert.Equal("Not in library", page.Tag);
        Assert.False(vm.IsSearchOpen);
    }

    [AvaloniaFact]
    public void Palette_SettingsCommand_OpensSettings()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.CommandList.Add(new("settings", "Open settings"));
        var vm = Create(titles);
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = ">";

        vm.Search.Rows.Single(r => r.Text == "Open settings").OpenCommand.Execute(null);

        Assert.IsType<SettingsViewModel>(vm.CurrentPage);
        Assert.False(vm.IsSearchOpen);
    }

    [AvaloniaFact]
    public async Task Palette_HiddenCommand_OpensMoviesWithShowHidden()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.CommandList.Add(new("hidden", "Show hidden items"));
        var vm = Create(titles);
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = ">";

        vm.Search.Rows.Single(r => r.Text == "Show hidden items").OpenCommand.Execute(null);

        var movies = Assert.IsType<TitleGridViewModel>(vm.CurrentPage);
        Assert.Equal("Movies", movies.Title);
        Assert.True(movies.ShowHidden);
        Assert.True(vm.NavItems.Single(i => i.Key == MainWindowViewModel.MoviesPage).IsSelected);
        await Ui.WaitUntil(() => movies.IsLoaded, Within);
    }

    [AvaloniaFact]
    public async Task Palette_HiddenCommand_OnAGridPage_StaysOnIt()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.CommandList.Add(new("hidden", "Show hidden items"));
        var vm = Create(titles);
        vm.NavigateCommand.Execute(MainWindowViewModel.ShowsPage);
        Ui.Arrive(vm);
        var shows = Assert.IsType<TitleGridViewModel>(vm.CurrentPage);
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = ">";

        vm.Search.Rows.Single(r => r.Text == "Show hidden items").OpenCommand.Execute(null);

        Assert.Same(shows, vm.CurrentPage);
        Assert.True(shows.ShowHidden);
        await Ui.WaitUntil(() => shows.IsLoaded, Within);
    }

    [AvaloniaFact]
    public async Task Palette_RescanCommand_RunsOnce_OffTheUiThread_AndClosesThePalette()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.CommandList.Add(new("rescan", "Rescan library"));
        var threads = new List<int>();
        var vm = Create(titles, rescan: () =>
        {
            lock (threads) threads.Add(Environment.CurrentManagedThreadId);
            return Task.CompletedTask;
        });
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = ">";

        vm.Search.Rows.Single(r => r.Text == "Rescan library").OpenCommand.Execute(null);
        await Ui.WaitUntil(() => threads.Count == 1, Within);

        Assert.NotEqual(Environment.CurrentManagedThreadId, threads[0]);
        Assert.False(vm.IsSearchOpen);
    }

    [AvaloniaFact]
    public async Task Palette_RescanThatFails_IsLogged()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.CommandList.Add(new("rescan", "Rescan library"));
        var vm = Create(titles, rescan: () => throw new InvalidOperationException("disk gone"));
        vm.OpenSearchCommand.Execute(null);
        vm.Search.Query = ">";

        vm.Search.Rows.Single(r => r.Text == "Rescan library").OpenCommand.Execute(null);

        await Ui.WaitUntil(() => _hub.Recent.Any(e => e.Level == ActivityLevel.Error), Within);
        Assert.Contains(_hub.Recent, e => e.Message.Contains("disk gone"));
    }

    [AvaloniaFact]
    public void Palette_CtrlF_PutsTheCaretInTheBox_EscapeReturnsFocus()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var elsewhere = window.FindControl<Button>("StatusStrip")!;
        elsewhere.Focus();
        Flush();
        Assert.Same(elsewhere, window.FocusManager!.GetFocusedElement());

        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
        Flush();

        Assert.True(vm.IsSearchOpen);
        var input = window.FindControl<SearchPalette>("Palette")!.FindControl<TextBox>("Input");
        Assert.Same(input, window.FocusManager!.GetFocusedElement());

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Flush();

        Assert.False(vm.IsSearchOpen);
        Assert.Same(elsewhere, window.FocusManager!.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public void Palette_Escape_ClosesIt_WhenTheFocusIsNotInTheBox()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
        Flush();
        window.FindControl<Button>("StatusStrip")!.Focus();
        Flush();

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Flush();

        Assert.False(vm.IsSearchOpen);
        window.Close();
    }

    [AvaloniaFact]
    public void PressingEmptySpace_TakesTheFocusOutOfATextBox_ToTheRoot()
    {
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(vm);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Flush();
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "KeyBox");
        box.Focus();
        Flush();
        Assert.Same(box, window.FocusManager!.GetFocusedElement());

        window.MouseDown(new Point(1100, 400), MouseButton.Left);
        Flush();

        Assert.Same(window.FindControl<Panel>("Root"), window.FocusManager!.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Palette_TypingArrowsAndEnter_WorkFromTheKeyboard()
    {
        _library.Details[2] = FakeLibrary.Movie(2, "Dune: Part Two");
        _library.LocalSearch = _ => [FakeLibrary.Card(1, "Dune"), FakeLibrary.Card(2, "Dune: Part Two")];
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
        Flush();

        window.KeyTextInput("du");
        await Ui.WaitUntil(() => vm.Search.Rows.Count == 3, Within);
        Assert.Equal("du", vm.Search.Query);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Equal("Dune: Part Two", vm.Search.Selected?.Text);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Flush();

        Assert.False(vm.IsSearchOpen);
        Assert.Equal(2, vm.OpenTitleId);
        Assert.IsType<TitleViewModel>(vm.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Palette_YearRangeTypedWithKeyboard_CommitsAndRemovesWithoutLosingFocus()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 720 };
        window.Show();
        try
        {
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            Flush();
            var input = window.FindControl<SearchPalette>("Palette")!.FindControl<TextBox>("Input")!;
            foreach (var character in "@years") window.KeyTextInput(character.ToString());
            window.KeyTextInput("1990 1999");
            Flush();
            Assert.True(vm.Search.ActiveFilter == PaletteFilterKind.Years,
                $"Filter={vm.Search.ActiveFilter}, query='{vm.Search.Query}', input='{input.Text}'");
            Assert.Equal("1990 1999", vm.Search.Query);
            Assert.Same(input, window.FocusManager!.GetFocusedElement());
            SavePaletteFrame(window, "active");

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Ui.WaitUntil(() => vm.Search.Filters.Count == 1, Within);
            Flush();
            Assert.Equal("Years: 1990–1999", Assert.Single(vm.Search.Filters).Text);
            Assert.Null(vm.Search.ActiveFilter);
            Assert.Same(input, window.FocusManager!.GetFocusedElement());
            Assert.Contains(vm.Search.Rows, row => row.Key == "filters:browse");
            SavePaletteFrame(window, "committed");

            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            Flush();
            Assert.Empty(vm.Search.Filters);
            Assert.Same(input, window.FocusManager!.GetFocusedElement());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Palette_MultipleFilters_KeepSearchInputWideEnoughForKeyboardText()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.People = [new PersonCandidate(42, "Christopher Nolan", "Directing")];
        var clock = new ManualClock();
        var vm = Create(titles, clock: clock);
        var window = new MainWindow { DataContext = vm, Width = 720, Height = 720 };
        window.Show();
        try
        {
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            Flush();
            var palette = window.FindControl<SearchPalette>("Palette")!;
            palette.Width = 360;
            Flush();

            window.KeyTextInput("@year2000");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Ui.WaitUntil(() => vm.Search.Filters.Count == 1, Within);

            window.KeyTextInput("@directorChristopher Nolan");
            clock.Advance(SearchPaletteViewModel.OnlineDelay);
            await Ui.WaitUntil(() => titles.Search.Queries.Count > 0, Within);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Ui.WaitUntil(() => vm.Search.Filters.Count == 2, Within);
            Flush();

            var input = palette.FindControl<TextBox>("Input")!;
            var filterStrip = palette.FindControl<ScrollViewer>("FilterStrip")!;
            Assert.True(input.Bounds.Width >= 300, $"Input width was {input.Bounds.Width} with {vm.Search.Filters.Count} filters.");
            Assert.Same(input, window.FocusManager!.GetFocusedElement());

            palette.Width = 260;
            Flush();

            Assert.True(input.Bounds.Width >= 200, $"Narrow input width was {input.Bounds.Width} with {vm.Search.Filters.Count} filters.");
            Assert.True(filterStrip.Extent.Width > filterStrip.Viewport.Width, "Filter chips should scroll when they exceed the available width.");
            Assert.Same(input, window.FocusManager!.GetFocusedElement());

            window.KeyTextInput("Dune");

            Assert.Equal("Dune", vm.Search.Query);
            Assert.Equal("Dune", input.Text);
            SavePaletteFrame(window, "crowded");
        }
        finally
        {
            window.Close();
        }
    }

    private static void SavePaletteFrame(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("REELCABIN_SEARCH_SHOTS") is not { } folder) return;
        window.UpdateLayout();
        using var frame = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
        frame.Save(Path.Combine(folder, $"search-{name}.png"), PngBitmapEncoderOptions.Default);
    }

    [AvaloniaFact]
    public async Task Palette_TagAfterText_PreservesTheTextWithRealKeyboardInput()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm, Width = 1100, Height = 720 };
        window.Show();
        try
        {
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            Flush();
            foreach (var character in "Matrix @year2000")
            {
                window.KeyTextInput(character.ToString());
                Flush();
            }
            Assert.Equal(PaletteFilterKind.Year, vm.Search.ActiveFilter);
            Assert.Equal("2000", vm.Search.Query);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Ui.WaitUntil(() => vm.Search.Filters.Count == 1, Within);
            Flush();
            Assert.Equal("Matrix", vm.Search.Query);
            Assert.Contains(vm.Search.Rows, row => row.Key == "filters:browse");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Palette_ClickingTheBackdrop_Closes_ClickingThePaletteDoesNot()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.OpenSearchCommand.Execute(null);
        Flush();
        var palette = window.FindControl<SearchPalette>("Palette")!;
        var inside = palette.TranslatePoint(new Point(20, 20), window)!.Value;

        window.MouseDown(inside, MouseButton.Left);
        window.MouseUp(inside, MouseButton.Left);
        Flush();
        Assert.True(vm.IsSearchOpen);

        var outside = new Point(window.Width - 10, window.Height - 60);
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        Flush();

        Assert.False(vm.IsSearchOpen);
        window.Close();
    }

    [AvaloniaFact]
    public void SearchBox_AndPaletteInput_ExplainWhatIsSearchable()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            var button = window.FindControl<Button>("SearchButton")!;
            var palette = window.FindControl<SearchPalette>("Palette")!;
            var input = palette.FindControl<TextBox>("Input")!;

            var buttonTip = ToolTip.GetTip(button) as string;
            var inputTip = ToolTip.GetTip(input) as string;
            Assert.NotNull(buttonTip);
            Assert.NotNull(inputTip);
            foreach (var term in new[] { "movies", "shows", "genres", "actors", "decades" })
            {
                Assert.Contains(term, buttonTip, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(term, inputTip, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Equal(SearchPaletteViewModel.DefaultPlaceholder, input.PlaceholderText);
            Assert.Contains("genres", input.PlaceholderText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("people", input.PlaceholderText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            window.Close();
        }
    }
}
