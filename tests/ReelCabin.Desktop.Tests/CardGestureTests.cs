using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>The pointer and keys on the pages of cards, in a real window: selection, menus, the bar and the focus.</summary>
public class CardGestureTests
{
    private readonly CardWorld _world = new();

    private static void Settle(Window window)
    {
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
        window.UpdateLayout();
    }

    private static Window Show(Control view, double width = 1000, double height = 700)
    {
        var window = new Window { Width = width, Height = height, Content = view };
        window.Show();
        Settle(window);
        return window;
    }

    private async Task<(TitleGridViewModel Grid, GridView View, Window Window)> ShownGrid(int films = 12)
    {
        _world.AddFilms(films);
        var grid = await _world.Grid();
        var view = new GridView { DataContext = grid };
        return (grid, view, Show(view));
    }

    private static T Host<T>(Visual view, string name)
        where T : PosterHost =>
        view.GetVisualDescendants().OfType<T>().Single(h => h.IsEffectivelyVisible && (h.DataContext as PosterItemViewModel)?.Name == name);

    private static Button Poster(Visual view, string name) =>
        Host<PosterHost>(view, name).GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("card"));

    private static Point Middle(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var at = Middle(control, window);
        window.MouseMove(at, modifiers);
        window.MouseDown(at, MouseButton.Left, modifiers);
        window.MouseUp(at, MouseButton.Left, modifiers);
        Settle(window);
    }

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Settle(window);
    }

    private static string[] SelectedNames(TitleGridViewModel grid) => grid.Selection.Selected().Select(c => c.Name).ToArray();

    private static object? Focused(Window window) => window.FocusManager?.GetFocusedElement();

    // ---- Selecting with the pointer ----

    [AvaloniaFact]
    public async Task AClick_OpensTheTitle()
    {
        var (grid, view, window) = await ShownGrid();

        Click(window, Poster(view, "Film 002"));

        Assert.Equal([2], _world.Opened);
        Assert.False(grid.Selection.IsActive);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CtrlClick_StartsASelection_ThenClicksToggle()
    {
        var (grid, view, window) = await ShownGrid();

        Click(window, Poster(view, "Film 002"), RawInputModifiers.Control);
        Click(window, Poster(view, "Film 004"));
        Click(window, Poster(view, "Film 005"));
        Click(window, Poster(view, "Film 005"));

        Assert.Equal(["Film 002", "Film 004"], SelectedNames(grid));
        Assert.Equal("2 selected", grid.Selection.CountText);
        Assert.Empty(_world.Opened);
        Assert.Contains("selecting", view.Classes);
        Assert.Contains("selected", Host<PosterCard>(view, "Film 002").GetVisualDescendants().OfType<StackPanel>().First().Classes);
        var marks = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("pick")).ToList();
        Assert.All(marks, m => Assert.True(m.IsVisible)); // every card shows its mark while selecting
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheNameButton_TogglesToo_WhileSelecting()
    {
        var (grid, view, window) = await ShownGrid();
        grid.Selection.Toggle(grid.Card("Film 001"));
        var text = Host<PosterCard>(view, "Film 003").GetVisualDescendants().OfType<Button>().Last();

        Click(window, text);

        Assert.Equal(["Film 001", "Film 003"], SelectedNames(grid));
        Assert.Empty(_world.Opened);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ShiftClick_SelectsTheRangeFromTheLastPick()
    {
        var (grid, view, window) = await ShownGrid();

        Click(window, Poster(view, "Film 006"), RawInputModifiers.Control);
        Click(window, Poster(view, "Film 003"), RawInputModifiers.Shift);

        Assert.Equal(["Film 003", "Film 004", "Film 005", "Film 006"], SelectedNames(grid));
        Click(window, Poster(view, "Film 008"), RawInputModifiers.Shift);
        Assert.Equal(6, grid.Selection.Count); // from the same start
        Assert.Empty(_world.Opened);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ShiftClick_WithNothingSelected_SelectsThatCard()
    {
        var (grid, view, window) = await ShownGrid();

        Click(window, Poster(view, "Film 003"), RawInputModifiers.Shift);

        Assert.Equal(["Film 003"], SelectedNames(grid));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ClickAndHold_StartsASelection_AndTheReleaseOpensNothing()
    {
        var (grid, view, window) = await ShownGrid();
        var card = Poster(view, "Film 002");
        var at = Middle(card, window);

        window.MouseDown(at, MouseButton.Left);
        Assert.False(grid.Selection.IsActive);
        await Ui.WaitUntil(() => grid.Selection.IsActive); // the dispatcher's real hold timer, which nothing can drive
        Settle(window);
        window.MouseUp(Middle(Poster(view, "Film 002"), window), MouseButton.Left);
        Settle(window);

        Assert.Equal(["Film 002"], SelectedNames(grid));
        Assert.Empty(_world.Opened);

        Click(window, Poster(view, "Film 003")); // the next click is a click again
        Assert.Equal(2, grid.Selection.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AShortPress_OrOneThatMoves_SelectsNothing()
    {
        var (grid, view, window) = await ShownGrid();
        var at = Middle(Poster(view, "Film 002"), window);

        window.MouseDown(at, MouseButton.Left);
        window.MouseMove(at + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        // The hold runs on the dispatcher's real timer, which the headless platform cannot drive. This can only pass
        // wrongly.
        await Task.Delay(CardGestures.HoldTime + TimeSpan.FromMilliseconds(200));
        Settle(window);
        window.MouseUp(at + new Point(30, 0), MouseButton.Left);

        Assert.False(grid.Selection.IsActive);
        window.Close();
    }

    [AvaloniaFact]
    public async Task APressReleasedEarly_IsAClick()
    {
        var (grid, view, window) = await ShownGrid();

        Click(window, Poster(view, "Film 002"));
        // The hold runs on the dispatcher's real timer, which the headless platform cannot drive. This can only pass
        // wrongly.
        await Task.Delay(CardGestures.HoldTime + TimeSpan.FromMilliseconds(200));
        Settle(window);

        Assert.False(grid.Selection.IsActive);
        Assert.Equal([2], _world.Opened);
        window.Close();
    }

    // ---- Keys ----

    [AvaloniaFact]
    public async Task CtrlA_SelectsEverythingShown_AndEscapeEndsIt()
    {
        var (grid, view, window) = await ShownGrid(300);
        grid.FilterText = "Film 00";
        Settle(window);
        Poster(view, "Film 001").Focus();

        Press(window, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(9, grid.Selection.Count);

        Press(window, PhysicalKey.Escape);
        Assert.False(grid.Selection.IsActive);
        Assert.All(grid.Items.OfType<PosterCardViewModel>(), c => Assert.False(c.IsSelected));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InTheFilterBox_CtrlAAndEscapeBelongToTheText()
    {
        var (grid, view, window) = await ShownGrid();
        grid.Selection.Toggle(grid.Card("Film 001"));
        var box = view.FindControl<FilterBar>("Filters")!.FindControl<TextBox>("FilterBox")!;
        box.Focus();
        box.Text = "Film";
        Settle(window);

        Press(window, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(1, grid.Selection.Count);
        Assert.Equal("Film", box.SelectedText);

        Press(window, PhysicalKey.Escape); // the text first
        Assert.Equal("", grid.FilterText);
        Assert.True(grid.Selection.IsActive);

        Press(window, PhysicalKey.Escape); // then the selection
        Assert.False(grid.Selection.IsActive);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheKeyboard_SelectsWithCtrlAndToggles()
    {
        var (grid, view, window) = await ShownGrid();
        Poster(view, "Film 002").Focus();

        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.Equal(["Film 002"], SelectedNames(grid));
        Press(window, PhysicalKey.Space);

        Assert.False(grid.Selection.IsActive); // Space took it out again
        Assert.Empty(_world.Opened);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Filtering_DropsWhatIsNoLongerShownFromTheSelection()
    {
        var (grid, _, window) = await ShownGrid();
        grid.Selection.SelectAll();

        grid.FilterText = "Film 01";
        Settle(window);

        Assert.Equal(["Film 010", "Film 011", "Film 012"], SelectedNames(grid));
        grid.FilterText = "";
        Assert.Equal(3, grid.Selection.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ARefresh_KeepsTheSelection_AcrossRebuiltCards()
    {
        var (grid, _, window) = await ShownGrid();
        grid.Selection.Toggle(grid.Card("Film 001"));
        grid.Selection.Toggle(grid.Card("Film 002"));
        _world.Library.TitleCards[0] = _world.Library.TitleCards[0] with { Year = 1971 }; // rebuilt
        _world.Library.TitleCards.RemoveAt(1); // gone

        await grid.RefreshAsync();
        Settle(window);

        Assert.Equal(["Film 001"], SelectedNames(grid));
        Assert.True(grid.Card("Film 001").IsSelected);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LeavingThePage_EndsTheSelection()
    {
        var (grid, _, window) = await ShownGrid();
        grid.Selection.SelectAll();

        grid.Closed();

        Assert.False(grid.Selection.IsActive);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AViewer_CannotSelect()
    {
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false };
        var (grid, view, window) = await ShownGrid();

        Click(window, Poster(view, "Film 002"), RawInputModifiers.Control);
        Press(window, PhysicalKey.A, RawInputModifiers.Control);

        Assert.False(grid.Selection.IsActive);
        Assert.Equal([2], _world.Opened); // Ctrl+click is a click
        window.Close();
    }

    // ---- The menu ----

    private static ContextMenu OpenMenu(PosterHost host)
    {
        Assert.True(host.ContextMenu!.IsOpen);
        return host.ContextMenu;
    }

    private static string[] Headers(ContextMenu menu) =>
        menu.Items.Cast<object>().Select(i => i is MenuItem item ? (string)item.Header! : "-").ToArray();

    [AvaloniaFact]
    public async Task OpenPosterMenu_FollowsThemeChanges()
    {
        var (_, view, window) = await ShownGrid();
        var app = Application.Current!;
        var original = app.RequestedThemeVariant;
        try
        {
            var at = Middle(Poster(view, "Film 002"), window);
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Settle(window);
            var menu = OpenMenu(Host<PosterCard>(view, "Film 002"));
            var add = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Add to collection");
            add.IsSelected = true;
            add.IsSubMenuOpen = true;
            foreach (var (variant, page, menuSurface) in new[]
            {
                (Avalonia.Styling.ThemeVariant.Dark, "#171A20", "#1D2128"),
                (Appearance.StarPlatinum, "#0D1024", "#131733"),
                (Appearance.Haze, "#000000", "#0A0612"),
                (Appearance.Gruvbox, "#1D2021", "#252626"),
                (Avalonia.Styling.ThemeVariant.Light, "#F7F8FA", "#FFFFFF"),
            })
            {
                app.RequestedThemeVariant = variant;
                Settle(window);
                Assert.Equal(Avalonia.Media.Color.Parse(page), ((Avalonia.Media.ISolidColorBrush)window.Background!).Color);
                Assert.True(add.IsSubMenuOpen);
                Assert.Contains(menu.GetVisualDescendants().OfType<Border>(), b =>
                    b.Background is Avalonia.Media.ISolidColorBrush brush && brush.Color == Avalonia.Media.Color.Parse(menuSurface));
            }
            menu.Close();
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = original;
        }
    }

    [AvaloniaFact]
    public async Task ARightClick_OpensTheCardsMenu_AndSelectsNothing()
    {
        var (grid, view, window) = await ShownGrid();
        var at = Middle(Poster(view, "Film 002"), window);

        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        Settle(window);

        var menu = OpenMenu(Host<PosterCard>(view, "Film 002"));
        Assert.Contains("Rename", Headers(menu));
        Assert.Contains("Delete from disk", Headers(menu));
        var add = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Add to collection");
        Assert.Equal(["New collection"], add.Items.OfType<MenuItem>().Select(i => i.Header));
        Assert.False(grid.Selection.IsActive);
        Assert.Empty(_world.Opened);
        menu.Close();
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.ContextMenu, RawInputModifiers.None)]
    [InlineData(PhysicalKey.F10, RawInputModifiers.Shift)]
    public async Task TheMenuKey_AndShiftF10_OpenTheFocusedCardsMenu(PhysicalKey key, RawInputModifiers modifiers)
    {
        var (_, view, window) = await ShownGrid();
        var card = Poster(view, "Film 003");
        card.Focus(NavigationMethod.Tab);
        Settle(window);

        Press(window, key, modifiers);

        var menu = OpenMenu(Host<PosterCard>(view, "Film 003"));
        Press(window, PhysicalKey.Escape);
        Assert.False(menu.IsOpen);
        Assert.Same(card, Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AMenuEntry_RunsForTheCardItOpenedOn()
    {
        var (_, view, window) = await ShownGrid();
        Poster(view, "Film 004").RaiseEvent(new ContextRequestedEventArgs());
        var menu = OpenMenu(Host<PosterCard>(view, "Film 004"));

        menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Hide").Command!.Execute(null);

        await Ui.WaitUntil(() => _world.Library.Edits.Contains("titleshidden:4:True"));
        menu.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task ACollectionName_KeepsItsUnderscore_InTheMenu()
    {
        _world.AddFilms(2);
        _world.AddCollection(1, "my_films", 1);
        var grid = await _world.Grid();
        var view = new GridView { DataContext = grid };
        var window = Show(view);
        Poster(view, "Film 002").RaiseEvent(new ContextRequestedEventArgs());
        var menu = OpenMenu(Host<PosterCard>(view, "Film 002"));

        var add = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Add to collection");

        Assert.Equal("my__films", add.Items.OfType<MenuItem>().First().Header); // doubled: shown as one
        menu.Close();
        window.Close();
    }

    // ---- Collections on screen ----

    [AvaloniaFact]
    public async Task RightClickOnACollection_OpensCustomizationAsASubmenu()
    {
        _world.AddFilms(2);
        _world.AddCollection(1, "Favourites", 1, 2);
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        try
        {
            var at = Middle(Poster(view, "Favourites"), window);
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Settle(window);

            var menu = OpenMenu(Host<CollectionTile>(view, "Favourites"));
            Assert.Equal(["Open", "-", "Rename", "Customization", "-", "Delete collection"], Headers(menu));
            var customization = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Customization");
            customization.IsSelected = true;
            Press(window, PhysicalKey.ArrowRight);

            Assert.True(customization.IsSubMenuOpen);
            Assert.Equal(["Choose photo", "Choose drawing", "Folder colour"], customization.Items.OfType<MenuItem>().Select(i => i.Header));
            var folderColor = customization.Items.OfType<MenuItem>().Last();
            Assert.True(Middle(folderColor, window).X > Middle(customization, window).X);
            menu.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATile_OpensItsCollection_AndBackReturns_WithTheFocus()
    {
        _world.AddFilms(6);
        _world.AddCollection(1, "Favourites", 1, 2);
        _world.Watchlist.Listed.Add(FakeWatchlist.Entry(77, "Wanted"));
        _world.Library.SavedRows[1] = [new SavedRef(77, TitleKind.Movie)];
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        Assert.Single(view.GetVisualDescendants().OfType<CollectionTile>());
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<PosterCard>(), c => c.IsEffectivelyVisible);

        var tile = Poster(view, "Favourites");
        tile.Focus();
        Press(window, PhysicalKey.Enter);
        Settle(window);

        Assert.True(page.IsOpen);
        Assert.Equal(["Film 001", "Film 002"], page.Names());
        Assert.Same(Poster(view, "Film 001"), Focused(window)); // the tile is gone: the first card has it
        // The saved titles are under their own heading, below the library's.
        var heading = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Saved");
        Assert.True(heading.IsEffectivelyVisible);
        Assert.True(Middle(Poster(view, "Wanted"), window).Y > Middle(heading, window).Y);
        Assert.True(Middle(heading, window).Y > Middle(Poster(view, "Film 001"), window).Y);

        var back = view.FindControl<Button>("BackButton")!;
        Assert.True(back.IsEffectivelyVisible);
        Click(window, back);
        Settle(window);

        Assert.False(page.IsOpen);
        Assert.Same(Poster(view, "Favourites"), Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AddTitles_PutsTheCaretInItsBox_AndAClickTicksACard()
    {
        _world.AddFilms(6);
        _world.AddCollection(1, "Favourites", 1);
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        page.OpenCollection(1);
        Settle(window);

        page.StartAddingCommand.Execute(null);
        Settle(window);

        var box = view.FindControl<TextBox>("AddBox")!;
        Assert.Same(box, Focused(window));
        Assert.Equal(6, view.GetVisualDescendants().OfType<PosterCard>().Count(c => c.IsEffectivelyVisible));

        Click(window, Poster(view, "Film 003"));
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:1:3"));
        Assert.True(page.Card("Film 003").IsSelected);
        Assert.Empty(_world.Opened);

        Click(window, Poster(view, "Film 004"), RawInputModifiers.Control); // no selection starts while adding
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:1:4"));
        Assert.False(page.Selection.IsActive);

        box.Focus();
        Press(window, PhysicalKey.Escape);
        Settle(window);
        Assert.False(page.IsAdding);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ACollection_OpensAtItsTop_AndBackLandsWhereTheTilesWere()
    {
        _world.AddFilms(200);
        _world.AddCollection(1, "Long", [.. Enumerable.Range(1, 200)]);
        for (var id = 2; id <= 300; id++) _world.AddCollection(id, $"Set {id:000}");
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        scroller.Offset = new Vector(0, 3000);
        Settle(window);

        page.OpenCollection(1);
        Settle(window);
        Assert.Equal(0, scroller.Offset.Y);
        scroller.Offset = new Vector(0, 900);
        Settle(window);

        page.CloseCollection();
        Settle(window);

        Assert.True(Math.Abs(scroller.Offset.Y - 3000) < 1, $"at {scroller.Offset.Y}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task ATile_ShowsUpToFourOfItsPosters()
    {
        for (var i = 1; i <= 6; i++) _world.Library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i}", poster: $"/p{i}.jpg"));
        _world.AddCollection(1, "Set", 1, 2, 3, 4, 5, 6);
        var asked = new List<string>();
        var page = new CollectionsViewModel(
            _world.Library, _world.Watchlist, _world.Hub, Posters.Local(asked), _world.Opened.Add, (_, _) => { }, _world.Menu);
        await page.RefreshAsync();
        var view = new CollectionsView { DataContext = page };

        var window = Show(view);

        var tile = Assert.IsType<CollectionTileViewModel>(page.Items.Single());
        await Ui.WaitUntil(() => tile.Previews.All(p => p.PosterLocalPath is not null));
        Assert.Equal(["/p1.jpg", "/p2.jpg", "/p3.jpg", "/p4.jpg"], asked.Distinct().Order(StringComparer.Ordinal)); // never a fifth
        Assert.Equal(4, view.GetVisualDescendants().OfType<PosterImage>().Count(p => p.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ATileWithAPhoto_ShowsOnlyThePhoto()
    {
        for (var i = 1; i <= 6; i++) _world.Library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i}", poster: $"/p{i}.jpg"));
        _world.AddCollection(1, "Set", 1, 2, 3, 4, 5, 6);
        _world.Library.SetCollectionImage(1, [1]);
        var asked = new List<string>();
        var page = new CollectionsViewModel(
            _world.Library, _world.Watchlist, _world.Hub, Posters.Local(asked), _world.Opened.Add, (_, _) => { }, _world.Menu);
        await page.RefreshAsync();
        var view = new CollectionsView { DataContext = page };

        var window = Show(view);

        var tile = Assert.IsType<CollectionTileViewModel>(page.Items.Single());
        await Ui.WaitUntil(() => tile.Photo!.PosterLocalPath is not null);
        Assert.Equal([tile.Photo!.PosterPath], asked.Distinct());
        var shown = Assert.Single(view.GetVisualDescendants().OfType<PosterImage>(), p => p.IsEffectivelyVisible);
        Assert.Equal(tile.Photo.PosterLocalPath, shown.LocalPath);
        window.Close();
    }

    // ---- Dragging ----

    private static void StartDrag(Window window, Control from)
    {
        var at = Middle(from, window);
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseMove(at + new Vector(12, 0), RawInputModifiers.LeftMouseButton);
        Settle(window);
    }

    private static void DropAt(Window window, Point at)
    {
        window.MouseMove(at, RawInputModifiers.LeftMouseButton);
        Settle(window);
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
    }

    // A part of the drag overlay, which has names of its own.
    private static Border Overlay(Control view, string name) =>
        view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == name);

    private static TextBlock StripEntry(Control view, string text) =>
        Overlay(view, "DropStrip").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text);

    private static int DragMarks(Window window) =>
        Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window)!.Children.Count;

    [AvaloniaFact]
    public async Task DraggingACard_InACollection_MovesItThere_AndOpensNothing()
    {
        _world.AddFilms(6);
        _world.AddCollection(1, "Favourites", 1, 2, 3);
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        page.OpenCollection(1);
        Settle(window);
        var first = Poster(view, "Film 001");

        StartDrag(window, Poster(view, "Film 003"));
        Assert.Equal(2, DragMarks(window)); // the outline for a target and the copy
        var at = Middle(first, window) - new Vector(first.Bounds.Width / 4, 0);
        window.MouseMove(at, RawInputModifiers.LeftMouseButton);
        Settle(window);
        // The empty place stands where the card would land. Nothing is stored yet.
        Assert.Equal(["Film 003", "Film 001", "Film 002"], page.Names());
        Assert.Equal(0, Host<PosterHost>(view, "Film 003").Opacity);
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("order:", StringComparison.Ordinal));
        DropAt(window, at);

        Assert.Equal(["Film 003", "Film 001", "Film 002"], page.Names());
        Assert.Equal(0, DragMarks(window));
        Assert.Empty(_world.Opened);
        Assert.False(page.Selection.IsActive);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("order:1:3,1,2"));

        // Escape lets go of a drag without moving anything.
        StartDrag(window, Poster(view, "Film 002"));
        Press(window, PhysicalKey.Escape);
        DropAt(window, Middle(Poster(view, "Film 003"), window) - new Vector(40, 0));
        Assert.Equal(["Film 003", "Film 001", "Film 002"], page.Names());
        Assert.Equal(0, DragMarks(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task DraggingATitle_InACollection_OffersRemovingIt_AndTheOtherCollections()
    {
        _world.AddFilms(4);
        _world.AddCollection(1, "Favourites", 1, 2);
        _world.AddCollection(2, "Later", 3);
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        page.OpenCollection(1);
        Settle(window);

        StartDrag(window, Poster(view, "Film 002"));
        var names = Overlay(view, "DropStrip").GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Equal(["Drop on a collection to add", "Remove from collection", "New collection", "Later"], names);
        DropAt(window, Middle(StripEntry(view, "Later"), window));
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:2:2"));
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("remove:", StringComparison.Ordinal));

        StartDrag(window, Poster(view, "Film 001"));
        DropAt(window, Middle(StripEntry(view, "Remove from collection"), window));
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("remove:1:1"));
        Assert.Empty(_world.Opened);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InTheNameSort_ACollectionDragRearrangesNothing_AndSaysWhichSortDoes()
    {
        _world.AddFilms(3);
        _world.AddCollection(1, "Favourites", 1, 2, 3);
        _world.AddCollection(2, "Later");
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        page.SelectedSort = page.SortOptions.Single(o => o.Sort == CollectionSort.Name);
        Settle(window);

        // The tiles: a note, no strip, and nothing moves.
        StartDrag(window, Poster(view, "Later"));
        Assert.True(Overlay(view, "SortHint").IsVisible);
        Assert.Contains(Overlay(view, "SortHint").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Choose Custom sorting to rearrange collections");
        Assert.False(Overlay(view, "DropStrip").IsVisible);
        var first = Poster(view, "Favourites");
        DropAt(window, Middle(first, window) - new Vector(first.Bounds.Width / 4, 0));
        Assert.Equal(["Favourites", "Later"], page.Names());

        // The titles of a collection: the note and the strip.
        page.OpenCollection(1);
        Settle(window);
        StartDrag(window, Poster(view, "Film 003"));
        Assert.Contains(Overlay(view, "SortHint").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Choose Custom sorting to rearrange titles");
        Assert.True(Overlay(view, "DropStrip").IsVisible);
        first = Poster(view, "Film 001");
        DropAt(window, Middle(first, window) - new Vector(first.Bounds.Width / 4, 0));
        Assert.Equal(["Film 001", "Film 002", "Film 003"], page.Names());
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("order:", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public async Task DraggingATile_MovesTheCollection()
    {
        _world.AddCollection(1, "One");
        _world.AddCollection(2, "Two");
        _world.AddCollection(3, "Three");
        var page = await _world.Collections();
        var view = new CollectionsView { DataContext = page };
        var window = Show(view);
        var last = Poster(view, "Three");

        StartDrag(window, Poster(view, "One"));
        DropAt(window, Middle(last, window) + new Vector(last.Bounds.Width / 4, 0));

        Assert.Equal(["Two", "Three", "One"], page.Names());
        Assert.False(page.IsOpen); // the drag is no click on the tile
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("order:2,3,1"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task DraggingACard_OnMovies_ShowsTheCollections_AndADropAddsIt()
    {
        _world.AddCollection(1, "Set");
        var (grid, view, window) = await ShownGrid();
        var strip = Overlay(view, "DropStrip");
        Assert.False(strip.IsVisible);

        StartDrag(window, Poster(view, "Film 002"));

        Assert.True(strip.IsVisible);
        var names = strip.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Equal(["Drop on a collection to add", "New collection", "Set"], names);
        var target = strip.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Set");
        DropAt(window, Middle(target, window));

        Assert.False(strip.IsVisible);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:1:2"));
        Assert.Empty(_world.Opened);

        // Let go anywhere else and nothing is added.
        StartDrag(window, Poster(view, "Film 003"));
        DropAt(window, Middle(Poster(view, "Film 005"), window));
        Assert.False(strip.IsVisible);
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("add:1:3", StringComparison.Ordinal));
        Assert.Empty(_world.Opened);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DraggingATitle_TicksTheCollectionsHoldingIt_AndADropOnOneTakesItOut()
    {
        _world.AddCollection(1, "Favourites", 2);
        _world.AddCollection(2, "Later", 3);
        var (_, view, window) = await ShownGrid(4);
        var strip = Overlay(view, "DropStrip");

        StartDrag(window, Poster(view, "Film 002"));
        var names = strip.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Equal(["Drop to add, or on a ticked collection to remove", "New collection", "Favourites", "Later"], names);
        Assert.Contains("holds", Chip(view, "Favourites").Classes);
        Assert.DoesNotContain("holds", Chip(view, "Later").Classes);
        DropAt(window, Middle(StripEntry(view, "Favourites"), window));
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("remove:1:2")
            && _world.Menu.Notice.Text == "Film 002 removed from Favourites");
        Assert.DoesNotContain("add:1:2", _world.Library.Edits);

        // Taken out, the title is offered the collection again, unticked.
        StartDrag(window, Poster(view, "Film 002"));
        Assert.DoesNotContain("holds", Chip(view, "Favourites").Classes);
        Assert.Equal("Drop on a collection to add", strip.GetVisualDescendants().OfType<TextBlock>().First().Text);
        DropAt(window, Middle(StripEntry(view, "Favourites"), window));
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:1:2")
            && _world.Menu.Notice.Text == "Film 002 added to Favourites");
        window.Close();
    }

    // The border around a collection's name in the drop strip.
    private static Border Chip(Control view, string name) => StripEntry(view, name).FindAncestorOfType<Border>()!;

    [AvaloniaFact]
    public async Task AddingTitles_SaysWhereTheyWent_AndUndoTakesBackOnlyTheOnesAdded()
    {
        _world.AddFilms(4);
        _world.AddCollection(1, "Favourites", 1);
        var grid = await _world.Grid();
        var cards = new[] { grid.Card("Film 001"), grid.Card("Film 002"), grid.Card("Film 003") };

        await _world.Menu.SetMembershipAsync(1, cards, member: true, grid);
        Assert.Contains("add:1:1,2,3", _world.Library.Edits);
        Assert.Equal("2 titles added to Favourites", _world.Menu.Notice.Text);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Contains("remove:1:2,3", _world.Library.Edits);
        Assert.False(_world.Menu.Notice.IsOpen);
    }

    [AvaloniaFact]
    public async Task TheCollectionMessage_GoesAfterSixSeconds_ButNotWhileThePointerIsOnIt()
    {
        var clock = new ManualClock();
        var notice = new UndoNoticeViewModel(clock);
        notice.Show("Film 001 added to Favourites", () => Task.CompletedTask);

        notice.Hold();
        clock.Advance(TimeSpan.FromSeconds(10));
        Ui.Flush();
        Assert.True(notice.IsOpen);

        notice.Release();
        clock.Advance(TimeSpan.FromSeconds(5));
        Ui.Flush();
        Assert.True(notice.IsOpen);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Ui.WaitUntil(() => !notice.IsOpen);
    }

    [AvaloniaFact]
    public void TheMainWindow_ShowsTheCollectionMessage_AndItsUndo()
    {
        using var stack = new ShellStack();
        var vm = stack.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var undone = 0;
        vm.CollectionNotice.Show("Film 001 added to Favourites", () =>
        {
            undone++;
            return Task.CompletedTask;
        });
        Settle(window);

        var notice = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CollectionNotice");
        Assert.True(notice.IsEffectivelyVisible);
        Assert.Contains(notice.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Film 001 added to Favourites");
        Click(window, notice.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Undo"));
        Settle(window);

        Assert.Equal(1, undone);
        Assert.False(notice.IsVisible);
        window.Close();
    }

    private static Border Picture(Window window) =>
        Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window)!.Children.OfType<Border>().Single(b => b.Child is not null);

    [AvaloniaFact]
    public async Task DraggingACard_CarriesACopyOfIt_AndLeavesItsPlaceEmpty()
    {
        var (_, view, window) = await ShownGrid();
        var host = Host<PosterHost>(view, "Film 002");
        var place = host.TranslatePoint(default, window);
        var pressed = Middle(Poster(view, "Film 002"), window);

        StartDrag(window, Poster(view, "Film 002"));

        Assert.Equal(0, host.Opacity);
        Assert.Equal(place, host.TranslatePoint(default, window)); // nothing moves into its place
        var picture = Picture(window);
        var copy = picture.GetVisualDescendants().OfType<PosterHost>().Single();
        Assert.True(copy.IsCopy);
        Assert.Same(host.DataContext, copy.DataContext);
        Assert.Equal(1, copy.Opacity);
        Assert.Equal(host.Bounds.Width, copy.Bounds.Width);
        // The point pressed stays under the pointer.
        Assert.Equal(pressed + new Vector(12, 0), copy.TranslatePoint(pressed - place!.Value, window));

        Press(window, PhysicalKey.Escape);
        Settle(window);
        Assert.Equal(1, host.Opacity);
        Assert.Equal(0, DragMarks(window));
        window.MouseUp(pressed, MouseButton.Left);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DuringADrag_TheWheelScrollsThePage_AndTheCardStaysCarried()
    {
        var (_, view, window) = await ShownGrid(120);
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        StartDrag(window, Poster(view, "Film 002"));
        var at = Middle(Poster(view, "Film 001"), window);

        window.MouseWheel(at, new Vector(0, -3), RawInputModifiers.LeftMouseButton);
        Settle(window);

        Assert.Equal(150, scroller.Offset.Y);
        Assert.Equal(2, DragMarks(window)); // the copy and the outline: still dragging
        window.MouseWheel(at, new Vector(0, 3), RawInputModifiers.LeftMouseButton);
        Settle(window);
        Assert.Equal(0, scroller.Offset.Y);
        Press(window, PhysicalKey.Escape);
        window.MouseUp(at, MouseButton.Left);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DuringADrag_TheCopyFadesNearingTheStrip_AndThePageNeverScrollsByItself()
    {
        _world.AddCollection(1, "Favourites");
        var (_, view, window) = await ShownGrid(120);
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        StartDrag(window, Poster(view, "Film 002"));
        Assert.Equal(1, Picture(window).Opacity);
        var strip = Overlay(view, "DropStrip");

        window.MouseMove(strip.TranslatePoint(new Point(strip.Bounds.Width / 2, -60), window)!.Value, RawInputModifiers.LeftMouseButton);
        Settle(window);
        var near = Picture(window).Opacity;
        var onStrip = Middle(strip, window);
        window.MouseMove(onStrip, RawInputModifiers.LeftMouseButton);
        Settle(window);

        Assert.InRange(near, 0.21, 0.99);
        Assert.Equal(0.2, Picture(window).Opacity, 3);
        await Task.Delay(200); // about twelve frames: long enough for edge scrolling during a drag to show
        Settle(window);
        Assert.Equal(0, scroller.Offset.Y);
        Press(window, PhysicalKey.Escape);
        window.MouseUp(onStrip, MouseButton.Left);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DraggingSelectedCards_EmptiesEachPlace_AndCountsThem()
    {
        var (_, view, window) = await ShownGrid();
        Click(window, Poster(view, "Film 001"), RawInputModifiers.Control);
        Click(window, Poster(view, "Film 003"), RawInputModifiers.Control);

        StartDrag(window, Poster(view, "Film 003"));

        Assert.Equal(0, Host<PosterHost>(view, "Film 001").Opacity);
        Assert.Equal(0, Host<PosterHost>(view, "Film 003").Opacity);
        Assert.Equal(1, Host<PosterHost>(view, "Film 002").Opacity);
        Assert.Contains(Picture(window).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "2 titles");
        DropAt(window, new Point(5, 5));
        Assert.Equal(1, Host<PosterHost>(view, "Film 001").Opacity);
        window.Close();
    }

    [AvaloniaFact]
    public async Task FiltersAndSort_AreUnboxedIconAndLabelOfOneHeight()
    {
        var grid = await _world.Grid();
        var view = new GridView { DataContext = grid };
        var window = Show(view);
        try
        {
            var filters = view.FindControl<FilterBar>("Filters")!.FindControl<Button>("FiltersButton")!;
            var sort = view.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Sort");
            Assert.Contains(filters.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Filters");
            Assert.Equal(filters.Bounds.Height, sort.Bounds.Height);
            Assert.DoesNotContain(sort.GetVisualDescendants().OfType<PathIcon>(), glyph => glyph.IsEffectivelyVisible);

            // No empty arrow column after the order's name: the gap on the right matches the button's padding.
            var label = sort.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Name");
            var labelEnd = label.TranslatePoint(new Point(label.Bounds.Width, 0), sort)!.Value.X;
            Assert.InRange(sort.Bounds.Width - labelEnd, 4, 12);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SortIcon_OpensTheSameDropdownAsTheSelectedLabel()
    {
        var grid = await _world.Grid();
        var collections = await _world.Collections();
        var watchlist = new WatchlistViewModel(_world.Watchlist, _world.Hub, Posters.None(), _ => { }, (_, _) => { });
        (UserControl View, string Label, Func<bool> SelectionChanged)[] pages =
        [
            (new GridView { DataContext = grid }, "Name", () => grid.SelectedSort.Sort == TitleSort.Year),
            (new CollectionsView { DataContext = collections }, "Custom", () => collections.SelectedSort.Sort == CollectionSort.Name),
            (new CardPageView { DataContext = watchlist }, "Date added", () => watchlist.SortIndex == 1),
        ];

        foreach (var (view, label, selectionChanged) in pages)
        {
            var window = Show(view);
            try
            {
                var sort = view.GetVisualDescendants().OfType<ComboBox>()
                    .Single(box => AutomationProperties.GetName(box) == "Sort");
                var icon = Assert.Single(sort.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(),
                    path => path.Classes.Contains("icon"));
                Assert.Contains(sort.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == label);

                Click(window, icon);
                Assert.True(sort.IsDropDownOpen);
                Press(window, PhysicalKey.Escape);
                Assert.False(sort.IsDropDownOpen);
                Assert.Same(sort, Focused(window));
                Assert.False(selectionChanged());

                Press(window, PhysicalKey.Space);
                Assert.True(sort.IsDropDownOpen);
                Press(window, PhysicalKey.ArrowDown);
                Press(window, PhysicalKey.Enter);
                Assert.False(sort.IsDropDownOpen);
                Assert.True(selectionChanged());
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task DraggingACard_OutsideTheCustomSort_SaysWhichSortRearranges_WithoutMovingTheCards()
    {
        var (grid, view, window) = await ShownGrid();
        var hint = Overlay(view, "SortHint");
        var first = Host<PosterHost>(view, "Film 001");
        var place = first.TranslatePoint(default, window);

        StartDrag(window, Poster(view, "Film 002"));
        Assert.True(hint.IsVisible);
        Assert.Equal("Choose Custom sorting to rearrange titles", hint.GetVisualDescendants().OfType<TextBlock>().Single().Text);
        Assert.False(hint.FindAncestorOfType<DragOverlay>()!.IsHitTestVisible); // over the cards, it never takes the pointer
        Assert.Equal(place, first.TranslatePoint(default, window));
        DropAt(window, new Point(5, 5));
        Assert.False(hint.IsVisible);

        grid.SelectedSort = grid.SortOptions.Single(o => o.Sort == TitleSort.Custom);
        await Ui.WaitUntil(() => grid.CanReorder);
        Settle(window);
        StartDrag(window, Poster(view, "Film 002"));
        Assert.False(hint.IsVisible);
        Press(window, PhysicalKey.Escape);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DraggingACard_OnMoviesInTheCustomSort_MovesIt_AndTheCollectionsStayOnOffer()
    {
        var (grid, view, window) = await ShownGrid(films: 4);
        grid.SelectedSort = grid.SortOptions.Single(o => o.Sort == TitleSort.Custom);
        await Ui.WaitUntil(() => grid.Items[0].Name == "Film 004"); // newest first
        Settle(window);
        var first = Poster(view, "Film 004");

        StartDrag(window, Poster(view, "Film 001"));
        Assert.True(Overlay(view, "DropStrip").IsVisible);
        var before = Middle(first, window) - new Vector(first.Bounds.Width / 4, 0);
        window.MouseMove(before, RawInputModifiers.LeftMouseButton);
        Settle(window);
        Assert.Equal(["Film 001", "Film 004", "Film 003", "Film 002"], grid.Items.Select(i => i.Name));

        // Over the collections the cards go back to their places, and the copy still follows.
        var strip = Overlay(view, "DropStrip");
        window.MouseMove(Middle(strip, window), RawInputModifiers.LeftMouseButton);
        Settle(window);
        Assert.Equal(["Film 004", "Film 003", "Film 002", "Film 001"], grid.Items.Select(i => i.Name));

        DropAt(window, Middle(Poster(view, "Film 004"), window) - new Vector(first.Bounds.Width / 4, 0));
        Assert.Equal(["Film 001", "Film 004", "Film 003", "Film 002"], grid.Items.Select(i => i.Name));
        Assert.Empty(_world.Opened);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("titles:1,4,3,2"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ADrag_EndsAndPutsTheCardsBack_WhenTheWindowLosesTheFocus()
    {
        var (grid, view, window) = await ShownGrid(films: 4);
        grid.SelectedSort = grid.SortOptions.Single(o => o.Sort == TitleSort.Custom);
        await Ui.WaitUntil(() => grid.Items[0].Name == "Film 004");
        Settle(window);
        var first = Poster(view, "Film 004");
        StartDrag(window, Poster(view, "Film 001"));
        window.MouseMove(Middle(first, window) - new Vector(first.Bounds.Width / 4, 0), RawInputModifiers.LeftMouseButton);
        Settle(window);

        var other = new Window { Width = 200, Height = 200 };
        other.Show();
        // Headless windows don't take the focus from each other: the platform says so as Windows would.
        var impl = window.PlatformImpl!;
        ((Action)impl.GetType().GetProperty("Deactivated")!.GetValue(impl)!)();
        Settle(window);

        Assert.Equal(0, DragMarks(window));
        Assert.Equal(["Film 004", "Film 003", "Film 002", "Film 001"], grid.Items.Select(i => i.Name));
        Assert.All(grid.Items, i => Assert.False(i.IsCarried));
        other.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task ADrag_LeavesNothingBehind_WhenItsPageCloses()
    {
        var (_, view, window) = await ShownGrid();
        StartDrag(window, Poster(view, "Film 002"));
        Assert.Equal(2, DragMarks(window));

        window.Content = new TextBlock(); // another page opens
        Settle(window);

        Assert.Equal(0, DragMarks(window));
        window.Close();
    }

    // ---- The selection bar ----

    // The bar's buttons show icons. Each is named by its action.
    private static Button[] BarButtons(SelectionBar bar) =>
        bar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) is { Length: > 0 }).ToArray();

    private static string? BarName(Button button) => AutomationProperties.GetName(button);

    [AvaloniaFact]
    public async Task TheBar_ShowsTheCountAndWhatCanBeDone_WithoutMovingTheCards()
    {
        var (grid, view, window) = await ShownGrid();
        var bar = view.GetVisualDescendants().OfType<SelectionBar>().Single();
        Assert.Empty(BarButtons(bar));
        var before = Middle(Poster(view, "Film 001"), window);

        Click(window, Poster(view, "Film 001"), RawInputModifiers.Control);

        Assert.Equal(
            ["Mark watched", "Add to collection", "Not movies or shows", "Hide", "Move to Archive", "Delete from disk", "Cancel"], BarButtons(bar).Select(BarName));
        Assert.All(BarButtons(bar), b => Assert.IsType<Avalonia.Controls.Shapes.Path>(b.Content));
        Assert.All(BarButtons(bar), b => Assert.Equal(BarName(b), ToolTip.GetTip(b)));
        Assert.Equal("1 selected", bar.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "CountText").Text);
        Assert.Equal(before, Middle(Poster(view, "Film 001"), window));
        Assert.Contains("danger", BarButtons(bar).Single(b => BarName(b) == "Delete from disk").Classes);

        // A button that stays keeps its element.
        var hide = BarButtons(bar).Single(b => BarName(b) == "Hide");
        Click(window, Poster(view, "Film 002"));
        Assert.Same(hide, BarButtons(bar).Single(b => BarName(b) == "Hide"));
        window.Close();
    }

    // The same thing has the same icon everywhere: the bar's watched mark is the title page's eye.
    [AvaloniaFact]
    public async Task TheBarsWatchedMark_IsTheTitlePagesEye()
    {
        var (_, view, window) = await ShownGrid();
        var bar = view.GetVisualDescendants().OfType<SelectionBar>().Single();

        Click(window, Poster(view, "Film 001"), RawInputModifiers.Control);

        var mark = BarButtons(bar).Single(b => BarName(b) == "Mark watched");
        Assert.True(bar.TryFindResource("IconEyeOpen", out var eye));
        Assert.Same(eye, Assert.IsType<Avalonia.Controls.Shapes.Path>(mark.Content).Data);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(440)] // the content width of the smallest window
    [InlineData(1000)]
    public async Task TheBar_FitsTheWidth_AndKeepsTheCountOnItsFirstLine(double width)
    {
        _world.AddFilms(4);
        _world.Library.TitleCards[0] = _world.Library.TitleCards[0] with
        {
            State = new CardState(true, false, true, false, true, true),
        };
        _world.Library.CollectionRows.Add((1, "Set", [1]));
        var grid = await _world.Grid();
        grid.FilterText = "Film";
        var view = new GridView { DataContext = grid };
        var window = Show(view, width);

        grid.Selection.SelectAll();
        Settle(window);

        var bar = view.GetVisualDescendants().OfType<SelectionBar>().Single();
        var buttons = BarButtons(bar);
        Assert.Equal(10, buttons.Length);
        Assert.All(buttons, b =>
        {
            var left = b.TranslatePoint(new Point(0, 0), bar)!.Value.X;
            Assert.InRange(left, 0, bar.Bounds.Width - b.Bounds.Width + 0.5);
        });
        var count = bar.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "CountText");
        double Centre(Control c) => c.TranslatePoint(new Point(0, c.Bounds.Height / 2), bar)!.Value.Y;
        Assert.InRange(Centre(count) - Centre(buttons[0]), -1, 1);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Cancel_EndsTheSelection_AndTheFocusGoesBackToACard()
    {
        var (grid, view, window) = await ShownGrid();
        Click(window, Poster(view, "Film 002"), RawInputModifiers.Control);
        var cancel = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CancelButton");

        Click(window, cancel);

        Assert.False(grid.Selection.IsActive);
        Assert.Same(Poster(view, "Film 002"), Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheBarsAddButton_OffersTheCollections()
    {
        _world.AddFilms(4);
        _world.AddCollection(1, "Set", 1);
        var grid = await _world.Grid();
        var view = new GridView { DataContext = grid };
        var window = Show(view);
        grid.Selection.Toggle(grid.Card("Film 002"));
        Settle(window);
        var add = view.GetVisualDescendants().OfType<Button>().Single(b => BarName(b) == "Add to collection");

        Click(window, add);

        var flyout = Assert.IsType<MenuFlyout>(add.Flyout);
        Assert.True(flyout.IsOpen);
        var items = ((IEnumerable<Control>)flyout.ItemsSource!).OfType<MenuItem>().ToList();
        Assert.Equal(["Set", "New collection"], items.Select(i => i.Header));
        items[0].Command!.Execute(null);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:1:2"));
        await Ui.WaitUntil(() => !grid.Selection.IsActive);
        flyout.Hide();
        window.Close();
    }

    // ---- Focus after an edit ----

    [AvaloniaFact]
    public async Task AfterAnEdit_TheFocusStaysOnTheRebuiltCard()
    {
        var (grid, view, window) = await ShownGrid(100);
        Poster(view, "Film 003").Focus();
        var old = grid.Card("Film 003");
        _world.NameAnswer = "Film 003b";

        await old.MenuEntries().Choose("Rename");
        Settle(window);

        Assert.NotSame(old, grid.Card("Film 003b"));
        Assert.Same(Poster(view, "Film 003b"), Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ACancelledDialog_LeavesTheFocusOnTheCard()
    {
        var (_, view, window) = await ShownGrid();
        var dialogs = new Dialogs { Owner = window };
        _world.AskName = dialogs.AskNameAsync;
        var card = Poster(view, "Film 003");
        card.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.ContextMenu);
        var menu = OpenMenu(Host<PosterCard>(view, "Film 003"));
        var rename = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Rename");

        menu.Close();
        rename.Command!.Execute(null);
        Ui.Flush();
        var dialog = Assert.Single(window.OwnedWindows);
        Settle(dialog);
        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Ui.WaitUntil(() => window.OwnedWindows.Count == 0);
        Settle(window);

        Assert.Same(card, Focused(window));
        Assert.Empty(_world.Library.Edits);
        window.Close();
    }

    // ---- The narrowest window ----

    [AvaloniaFact]
    public async Task AtTheSmallestWindow_TheHeadingKeepsItsRoom_AboveTheControls()
    {
        _world.AddFilms(4);
        var grid = await _world.Grid();
        var view = new GridView { DataContext = grid };
        var window = Show(view, 436, 480);
        var heading = view.FindControl<TextBlock>("HeadingText")!;
        var controls = view.FindControl<WrapPanel>("HeaderControls")!;

        Assert.True(controls.Bounds.Top >= heading.Bounds.Bottom);
        Assert.All(controls.Children, c => Assert.True(c.Bounds.Right <= controls.Bounds.Width + 0.5));

        window.Width = 1100;
        Settle(window);
        Assert.True(controls.Bounds.Left >= heading.Bounds.Right); // back beside it
        window.Close();
    }

    [AvaloniaFact]
    public async Task AfterACardLeaves_TheFocusGoesToTheOneInItsPlace()
    {
        var (grid, view, window) = await ShownGrid(20);
        Poster(view, "Film 005").Focus();
        var card = grid.Card("Film 005");
        _world.Library.TitleCards.RemoveAt(4);

        await grid.AfterEditAsync([card]);
        Settle(window);

        Assert.Same(Poster(view, "Film 006"), Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AList_Selects_AndKeepsTheFocusAfterAnEdit()
    {
        for (var i = 1; i <= 30; i++) _world.Library.Recent.Add(FakeLibrary.Card(i, $"Film {i:000}", added: new DateTime(2026, 5, 1).AddMinutes(-i)));
        var list = await _world.List(ListKind.RecentlyAdded);
        var view = new ListView { DataContext = list };
        var window = Show(view);

        Click(window, Poster(view, "Film 002"), RawInputModifiers.Control);
        Click(window, Poster(view, "Film 004"), RawInputModifiers.Shift);
        Assert.Equal(3, list.Selection.Count);
        Assert.Contains("selected", Host<PosterRow>(view, "Film 003").GetVisualDescendants().OfType<DockPanel>().First(d => d.Classes.Contains("row")).Classes);

        await list.Selection.Actions.Choose("Hide");
        Settle(window);

        Assert.False(list.Selection.IsActive);
        Assert.Contains("titleshidden:2,3,4:True", _world.Library.Edits);
        Assert.IsType<PosterCardViewModel>(Assert.IsAssignableFrom<Control>(Focused(window)).DataContext);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AListAsTiles_Selects_AndKeepsTheFocusAfterAnEdit()
    {
        for (var i = 1; i <= 30; i++) _world.Library.Recent.Add(FakeLibrary.Card(i, $"Film {i:000}", added: new DateTime(2026, 5, 1).AddMinutes(-i)));
        var list = await _world.List(ListKind.RecentlyAdded);
        list.ShowAsTilesCommand.Execute(null);
        var view = new ListView { DataContext = list };
        var window = Show(view);

        Assert.IsType<PosterCard>(Host<PosterHost>(view, "Film 002"));
        Click(window, Poster(view, "Film 002"), RawInputModifiers.Control);
        Click(window, Poster(view, "Film 004"), RawInputModifiers.Shift);
        Assert.Equal(3, list.Selection.Count);

        await list.Selection.Actions.Choose("Hide");
        Settle(window);

        Assert.Contains("titleshidden:2,3,4:True", _world.Library.Edits);
        Assert.IsType<PosterCardViewModel>(Assert.IsAssignableFrom<Control>(Focused(window)).DataContext);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AList_SwitchedToTiles_ShowsPosterCards_AndBackToRows()
    {
        _world.Library.Recent.Add(FakeLibrary.Card(1, "Klaus"));
        var list = await _world.List(ListKind.RecentlyAdded);
        var view = new ListView { DataContext = list };
        var window = Show(view);
        Assert.IsType<PosterRow>(Host<PosterHost>(view, "Klaus"));

        Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TilesButton"));
        Settle(window);
        Assert.IsType<PosterCard>(Host<PosterHost>(view, "Klaus"));

        Click(window, view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ListButton"));
        Settle(window);
        Assert.IsType<PosterRow>(Host<PosterHost>(view, "Klaus"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task OnTheContinueWatchingList_CtrlClickSelects_AndPlaysNothing()
    {
        _world.Library.Continue.Add(FakeLibrary.Resume(1, "Klaus"));
        _world.Library.Continue.Add(FakeLibrary.Resume(2, "Coco"));
        var list = await _world.List(ListKind.ContinueWatching);
        var view = new ListView { DataContext = list };
        var window = Show(view);

        Click(window, Poster(view, "Klaus"), RawInputModifiers.Control);
        Click(window, Poster(view, "Coco"));

        Assert.Equal(2, list.Selection.Count);
        Assert.Empty(_world.Played);
        await list.Selection.Actions.Choose("Mark watched");
        Assert.Contains("markwatched::20,10:True", _world.Library.Edits);
        window.Close();
    }

    [AvaloniaFact]
    public async Task RemoveFromRecentlyAdded_OnHome_MovesTheFocusToTheNextCard()
    {
        for (var i = 1; i <= 3; i++) _world.Library.Recent.Add(FakeLibrary.Card(i, $"Film {i}")); // newest first: 3, 2, 1
        var home = await _world.Home();
        var view = new HomeView { DataContext = home };
        var window = Show(view);
        Poster(view, "Film 2").Focus();

        await home.RecentlyAdded.Single(c => c.Name == "Film 2").MenuEntries().Choose("Remove from Recently added");
        Settle(window);

        Assert.Equal(["Film 3", "Film 1"], home.RecentlyAdded.Select(c => c.Name));
        Assert.Contains("dismiss:2", _world.Library.Edits);
        Assert.Same(Poster(view, "Film 1"), Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AHomeCard_HasTheMenu()
    {
        _world.Library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Films"));
        _world.Library.Continue.Add(FakeLibrary.Resume(1, "Klaus"));
        _world.Library.Recent.Add(FakeLibrary.Card(2, "Coco"));
        var home = await _world.Home();
        var view = new HomeView { DataContext = home };
        var window = Show(view);

        Poster(view, "Coco").RaiseEvent(new ContextRequestedEventArgs());

        var menu = OpenMenu(Host<PosterCard>(view, "Coco"));
        Assert.Contains("Add to collection", Headers(menu));
        menu.Close();
        Click(window, Poster(view, "Coco"), RawInputModifiers.Control);
        Assert.Equal([2], _world.Opened); // Home has no selection
        window.Close();
    }

    [AvaloniaFact]
    public void MainWindow_CtrlAAndEscape_ReachThePageFromTheSidebar()
    {
        using var stack = new ShellStack();
        var library = stack.MakeLibrary("films", "Heat (1995).mkv", "Ronin (1998).mkv");
        var folder = stack.Services.GetRequiredService<Core.Storage.FolderStore>().Add(library);
        stack.Services.GetRequiredService<Core.Scanning.LibraryScanner>().ScanAsync(folder, CancellationToken.None).GetAwaiter().GetResult();
        stack.LinkMovie(library, "Heat (1995).mkv", "Heat", 949);
        stack.LinkMovie(library, "Ronin (1998).mkv", "Ronin", 8195);
        var shell = stack.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = shell };
        window.Show();
        Settle(window);
        var movies = window.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter as string == MainWindowViewModel.MoviesPage);
        movies.Focus();
        Click(window, movies);
        var grid = Assert.IsType<TitleGridViewModel>(shell.CurrentPage);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (grid.Items.Count < 2 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
            Settle(window);
        }

        Assert.Same(movies, Focused(window));
        Press(window, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(2, grid.Selection.Count);
        Press(window, PhysicalKey.Escape);
        Assert.False(grid.Selection.IsActive);

        shell.OpenSearchCommand.Execute(null); // behind the palette the page takes no keys
        Settle(window);
        Press(window, PhysicalKey.Escape);
        Assert.False(shell.IsSearchOpen);
        window.Close();
    }

    // ---- The dialogs ----

    [AvaloniaFact]
    public async Task NameDialog_EnterConfirms_EscapeCancels_AndATakenNameDoesNeither()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };
        var prompt = new NamePrompt("New collection", "", "Create") { Check = n => n == "Taken" ? "Name already used" : null };

        var answer = dialogs.AskNameAsync(prompt);
        Ui.Flush();
        var dialog = Assert.IsType<NameDialog>(Assert.Single(owner.OwnedWindows));
        Settle(dialog);
        var box = Assert.IsType<TextBox>(Focused(dialog));
        var confirm = dialog.FindControl<Button>("ConfirmButton")!;
        Assert.False(confirm.IsEffectivelyEnabled);
        box.Text = "Taken";
        Settle(dialog);
        Press(dialog, PhysicalKey.Enter);
        Assert.False(answer.IsCompleted);
        Assert.True(dialog.FindControl<TextBlock>("ErrorText")!.IsEffectivelyVisible);

        box.Text = " Heists ";
        Settle(dialog);
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Ui.Flush();
        Assert.Equal("Heists", await answer);

        var cancelled = dialogs.AskNameAsync(new NamePrompt("Rename", "Heat", "Save"));
        Ui.Flush();
        var second = Assert.IsType<NameDialog>(Assert.Single(owner.OwnedWindows));
        Settle(second);
        Assert.Equal("Heat", Assert.IsType<TextBox>(Focused(second)).SelectedText);
        second.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Ui.Flush();
        Assert.Null(await cancelled);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task PosterDialog_ShowsTheChoices_ClosesOnAPick_AndOnEscape()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };
        _world.PosterSource.Posters.AddRange(Enumerable.Range(1, 60).Select(i => $"/o{i}.jpg"));
        PosterPickerViewModel Picker() => new(
            "Heat", new PosterState(1, TitleKind.Movie, 949, "/d.jpg", "/d.jpg"), _world.Library, _world.PosterSource, Posters.None(),
            _world.Hub, () => _world.PickImage());

        var picker = Picker();
        var closed = dialogs.ChoosePosterAsync(picker);
        Ui.Flush();
        var dialog = Assert.IsType<PosterDialog>(Assert.Single(owner.OwnedWindows));
        await Ui.WaitUntil(() => picker.Choices.Count == 61);
        Settle(dialog);
        Frames.Save(dialog, "change-poster");
        Assert.InRange(dialog.GetVisualDescendants().OfType<PosterChoice>().Count(), 1, 50); // only the rows in view
        var posters = dialog.FindControl<ItemsRepeater>("Posters")!;
        var tiles = dialog.GetVisualDescendants().OfType<PosterChoice>().Select(c => c.GetVisualDescendants().OfType<StackPanel>().First())
            .Select(t => new Rect(t.TranslatePoint(default, posters)!.Value, t.Bounds.Size)).OrderBy(b => b.Y).ThenBy(b => b.X).ToList();
        var row = tiles.Where(b => b.Y == tiles[0].Y).ToList();
        var gap = row[1].X - row[0].Right;
        Assert.Equal(gap, tiles.First(b => b.Y > row[0].Y).Y - row[0].Bottom, 1.0); // the same gap both ways
        Assert.InRange(posters.Bounds.Width - row[^1].Right, 0, gap); // no empty strip beside the row
        Assert.False(dialog.FindControl<Button>("ResetButton")!.IsVisible);
        var second = dialog.GetVisualDescendants().OfType<PosterChoice>()
            .Single(c => ((PosterCardViewModel)c.DataContext!).PosterPath == "/o1.jpg")
            .GetVisualDescendants().OfType<Button>().First();
        second.RaiseEvent(new ContextRequestedEventArgs());
        Click(dialog, second);

        await closed;
        Assert.Equal(["poster:1:/o1.jpg"], _world.Library.Edits);

        var again = dialogs.ChoosePosterAsync(Picker());
        Ui.Flush();
        var reopened = Assert.Single(owner.OwnedWindows);
        Settle(reopened);
        reopened.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Ui.Flush();
        await again;
        Assert.Single(_world.Library.Edits);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task TheUploadMenu_ClosesOnEscapeBackspaceAndABackdropClick_AndCtrlVPastes()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };
        var picker = new PosterPickerViewModel(
            "Heat", new PosterState(1, TitleKind.Movie, 949, "/d.jpg", "/d.jpg"), _world.Library, _world.PosterSource, Posters.None(),
            _world.Hub, () => _world.PickImage());
        var closed = dialogs.ChoosePosterAsync(picker);
        Ui.Flush();
        var dialog = Assert.IsType<PosterDialog>(Assert.Single(owner.OwnedWindows));
        Settle(dialog);
        var upload = dialog.FindControl<Button>("UploadButton")!;
        var file = dialog.FindControl<Button>("FileButton")!;

        Click(dialog, upload);
        Assert.True(picker.IsUploadOpen);
        Assert.Same(file, Focused(dialog));
        Press(dialog, PhysicalKey.Escape);
        Settle(dialog);
        Assert.False(picker.IsUploadOpen);
        Assert.False(closed.IsCompleted); // Escape closed the menu, not the dialog
        Assert.Same(upload, Focused(dialog));

        Click(dialog, upload);
        Press(dialog, PhysicalKey.Backspace);
        Assert.False(picker.IsUploadOpen);

        Click(dialog, upload);
        Click(dialog, dialog.FindControl<Border>("UploadMenu")!);
        Assert.True(picker.IsUploadOpen); // a click on the menu keeps it
        var corner = new Point(4, dialog.Bounds.Height - 4);
        dialog.MouseDown(corner, MouseButton.Left);
        dialog.MouseUp(corner, MouseButton.Left);
        Settle(dialog);
        Assert.False(picker.IsUploadOpen);

        // Paste works with the menu closed, by Shift+Insert as by Ctrl+V. What can't be used opens the menu to say why.
        await dialog.Clipboard!.SetTextAsync("Heat");
        Press(dialog, PhysicalKey.Insert, RawInputModifiers.Shift);
        await Ui.WaitUntil(() => picker.UploadMessage is not null);
        Assert.Equal("The clipboard has no picture", picker.UploadMessage);
        Assert.True(picker.IsUploadOpen);

        var dir = Directory.CreateTempSubdirectory("reelcabin-paste-").FullName;
        try
        {
            using var picture = new Avalonia.Media.Imaging.Bitmap(Posters.WritePng(dir, "copied.png", 200, 300));
            await dialog.Clipboard!.SetBitmapAsync(picture);
            Press(dialog, PhysicalKey.V, RawInputModifiers.Control);
            await SaveInThePhotoEditor(dialog);
            await closed;
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        Assert.StartsWith("posterimage:1:", Assert.Single(_world.Library.Edits), StringComparison.Ordinal);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task APictureDroppedOnThePosterDialog_IsKept_AndOtherDropsAreIgnored()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };
        var picker = new PosterPickerViewModel(
            "Heat", new PosterState(1, TitleKind.Movie, 949, "/d.jpg", "/d.jpg"), _world.Library, _world.PosterSource, Posters.None(),
            _world.Hub, () => _world.PickImage());
        var closed = dialogs.ChoosePosterAsync(picker);
        Ui.Flush();
        var dialog = Assert.IsType<PosterDialog>(Assert.Single(owner.OwnedWindows));
        Settle(dialog);
        var at = new Point(dialog.Bounds.Width / 2, dialog.Bounds.Height / 2);
        void Drop(IDataTransfer data)
        {
            // As the system does: enter and move over the target, then let go.
            foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
                dialog.DragDrop(at, step, data, DragDropEffects.Copy, RawInputModifiers.None);
        }

        var text = new DataTransfer();
        text.Add(DataTransferItem.CreateText("Heat"));
        Drop(text);
        Ui.Flush();
        Assert.Empty(_world.Library.Edits);
        Assert.False(picker.IsUploadOpen);

        var dir = Directory.CreateTempSubdirectory("reelcabin-drop-").FullName;
        try
        {
            using var picture = new Avalonia.Media.Imaging.Bitmap(Posters.WritePng(dir, "dropped.png", 200, 300));
            var dropped = new DataTransfer();
            dropped.Add(DataTransferItem.Create(DataFormat.Bitmap, picture));
            Drop(dropped);
            await SaveInThePhotoEditor(dialog);
            await Ui.WaitUntil(() => closed.IsCompleted || picker.UploadMessage is not null);
            Assert.Null(picker.UploadMessage);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        Assert.StartsWith("posterimage:1:", Assert.Single(_world.Library.Edits), StringComparison.Ordinal);
        owner.Close();
    }

    [Theory]
    [InlineData(0x0302u, 0L, true)] // WM_PASTE
    [InlineData(0x0319u, 38L << 16, true)] // WM_APPCOMMAND, APPCOMMAND_PASTE from a keyboard
    [InlineData(0x0319u, (0x8000L | 38) << 16, true)] // the same from a mouse button
    [InlineData(0x0319u, 36L << 16, false)] // APPCOMMAND_COPY
    [InlineData(0x0100u, 0L, false)] // WM_KEYDOWN
    public void PasteMessages_AreTheWindowsPasteCommands(uint msg, long lParam, bool paste) =>
        Assert.Equal(paste, PosterDialog.IsPasteMessage(msg, new IntPtr(lParam)));

    // A pasted or dropped picture opens the photo editor over the poster dialog, as a picked file does.
    private static async Task SaveInThePhotoEditor(Window posters)
    {
        await Ui.WaitUntil(() => posters.OwnedWindows.OfType<PhotoEditorDialog>().Any());
        var editor = posters.OwnedWindows.OfType<PhotoEditorDialog>().Single();
        Settle(editor);
        editor.FindControl<Button>("SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task WithNoWindow_NothingIsAnswered()
    {
        var dialogs = new Dialogs();

        Assert.Null(await dialogs.AskNameAsync(new NamePrompt("Rename", "", "Save")));
        Assert.Null(await dialogs.PickImageAsync());
        await dialogs.ShowMessageAsync("Nobody hears this");
    }
}
