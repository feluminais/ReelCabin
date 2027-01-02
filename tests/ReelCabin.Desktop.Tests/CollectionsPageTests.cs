using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Collections page: the tiles, an open collection with its two groups, and adding titles to it.</summary>
public class CollectionsPageTests
{
    private readonly CardWorld _world = new();

    // "Alien saga" holds two movies, a show and a film that is only on the watchlist.
    private void Seed()
    {
        _world.Library.TitleCards.Add(FakeLibrary.Card(1, "Alien", poster: "/a.jpg"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(2, "Heat", poster: "/h.jpg"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(3, "Prometheus"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(4, "Alien Earth", TitleKind.Show, poster: "/e.jpg"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(5, "Dark", TitleKind.Show));
        _world.Watchlist.Listed.Add(FakeWatchlist.Entry(77, "Alien Romulus"));
        _world.Watchlist.Listed.Add(FakeWatchlist.Entry(78, "Ronin"));
        _world.AddCollection(1, "Alien saga", 1, 4, 3);
        _world.Library.SavedRows[1] = [new SavedRef(77, TitleKind.Movie)];
    }

    private async Task<CollectionsViewModel> Opened()
    {
        Seed();
        var page = await _world.Collections();
        page.OpenCollection(1);
        return page;
    }

    [AvaloniaTheory]
    [InlineData(900, false)]
    [InlineData(460, true)]
    public async Task CollectionActions_AreNamedIconsBesideTheHeadingAndBelowBack(int width, bool longName)
    {
        var page = await Opened();
        if (longName)
        {
            _world.AddCollection(2, new string('W', 120), 1);
            await page.RefreshAsync();
            page.OpenCollection(2);
        }

        var view = new CollectionsView { DataContext = page };
        var window = new Window { Content = view, Width = width, Height = 600 };
        window.Show();
        try
        {
            Ui.Flush();
            var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            var back = Assert.Single(buttons, b => b.Name == "BackButton");
            var title = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("pageTitle"));
            double Middle(Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height / 2), view)!.Value.Y;
            double Left(Control control) => control.TranslatePoint(default, view)!.Value.X;
            Assert.True(Middle(back) + back.Bounds.Height / 2 < Middle(title) - title.Bounds.Height / 2);

            foreach (var (command, name) in new[] { (page.RenameCollectionCommand, "Rename collection"), (page.DeleteCollectionCommand, "Delete collection") })
            {
                var button = Assert.Single(buttons, b => ReferenceEquals(b.Command, command));
                Assert.Equal(name, AutomationProperties.GetName(button));
                Assert.Equal(name, ToolTip.GetTip(button));
                Assert.Empty(button.GetVisualDescendants().OfType<TextBlock>());
                var icon = Assert.Single(button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
                Assert.InRange(Middle(icon) - Middle(title), -1.5, 1.5);
                Assert.InRange(Left(button) - (Left(title) + title.Bounds.Width), 8, 52);
                Assert.True(Left(button) + button.Bounds.Width <= view.Bounds.Width);
            }
        }
        finally
        {
            window.Close();
        }
    }

    // Another device of the same account got there first.
    [AvaloniaFact]
    public async Task AnEditTheLibraryRefusesAsOutOfDate_IsExplained_AndThePageShowsWhatIsThereNow()
    {
        var page = await Opened();
        _world.NameAnswer = "Alien films";
        _world.Library.EditFailure = new CollectionChangedException();
        _world.Library.CollectionRows[0] = (1, "Xenomorphs", [1]);

        await page.RenameCollectionCommand.ExecuteAsync(null);

        Assert.Equal(["The change was not saved because the collection was changed elsewhere. Try again."], _world.Messages);
        Assert.Equal("Xenomorphs", page.CollectionName);
        Assert.Equal(["Alien"], page.Names());
    }

    [AvaloniaFact]
    public async Task ATickTheLibraryRefusesAsOutOfDate_IsTakenBack()
    {
        var page = await Opened();
        page.StartAdding();
        var heat = page.Items.OfType<PosterCardViewModel>().Single(c => c.Name == "Heat");
        _world.Library.EditFailure = new CollectionChangedException();

        heat.OpenTitleCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Messages.Count > 0);

        Assert.False(page.Items.OfType<PosterCardViewModel>().Single(c => c.Name == "Heat").IsSelected);
    }

    [AvaloniaFact]
    public async Task EveryCollectionIsATile_AnEmptyOneToo()
    {
        Seed();
        _world.AddCollection(2, "Later");

        var page = await _world.Collections();

        Assert.Equal(["Alien saga", "Later"], page.Names());
        Assert.Empty(page.Saved);
        var tile = Assert.IsType<CollectionTileViewModel>(page.Items[0]);
        Assert.Equal((1, 4, "4 titles"), (tile.Id, tile.Count, tile.CountText)); // the watchlist film counts
        Assert.Equal(["/a.jpg", "/e.jpg"], tile.Previews.Select(p => p.PosterPath).Order(StringComparer.Ordinal));
        Assert.Equal(0, Assert.IsType<CollectionTileViewModel>(page.Items[1]).Count);
    }

    [AvaloniaFact]
    public async Task MoviesAndShows_ListEveryTitle_WhateverCollectionItIsIn()
    {
        Seed();

        Assert.Equal(["Alien", "Heat", "Prometheus"], (await _world.Grid()).Names());
        Assert.Equal(["Alien Earth", "Dark"], (await _world.Grid(TitleKind.Show)).Names());
    }

    [AvaloniaFact]
    public async Task WithNoCollection_ThePageSaysHowToMakeOne()
    {
        var page = await _world.Collections();

        Assert.True(page.ShowEmpty);
        Assert.Equal(("No collections yet", "Choose New collection."), (page.EmptyTitle, page.EmptyHint));
    }

    [AvaloniaFact]
    public async Task Opening_ShowsTheLibraryTitles_ThenTheWatchlistOnes_AndBackReturnsTheTiles()
    {
        Seed();
        var page = await _world.Collections();
        page.ScrollOffset = 340;
        var scrolls = new List<double>();
        var focus = new List<(string? Key, int Place)>();
        page.ScrollRequested += scrolls.Add;
        page.FocusRequested += (key, place) => focus.Add((key, place));

        page.Items[0].OpenCommand.Execute(null);

        Assert.True(page.IsOpen);
        Assert.Equal("Alien saga", page.Heading);
        Assert.Equal(["Alien", "Alien Earth", "Prometheus"], page.Names()); // movies and shows
        Assert.Equal(["Alien Romulus"], page.SavedNames());
        Assert.True(page.HasSaved);
        Assert.Equal(0, page.ScrollOffset);

        page.CloseCollectionCommand.Execute(null);

        Assert.False(page.IsOpen);
        Assert.Equal("Collections", page.Heading);
        Assert.Equal(["Alien saga"], page.Names());
        Assert.Empty(page.Saved);
        Assert.Equal(340, page.ScrollOffset);
        Assert.Equal([0, 340], scrolls);
        Assert.Equal([(null, 0), ("c1", 0)], focus);
    }

    [AvaloniaFact]
    public async Task AMember_OpensItsPage_InTheLibraryOrOnline()
    {
        var page = await Opened();

        page.Card("Alien Earth").OpenCommand.Execute(null);
        page.Card("Alien Romulus").OpenCommand.Execute(null);

        Assert.Equal([4], _world.Opened);
        Assert.Equal([(77, TitleKind.Movie)], _world.OpenedOnline);
    }

    [AvaloniaFact]
    public async Task AWatchlistTitle_TakenOffTheWatchlist_IsNoLongerShown()
    {
        var page = await Opened();

        _world.Watchlist.Remove(77, TitleKind.Movie);
        await page.RefreshAsync();

        Assert.Empty(page.Saved);
        Assert.False(page.HasSaved);
    }

    [AvaloniaFact]
    public async Task AnEmptyCollection_SaysHowToFillIt()
    {
        _world.AddCollection(2, "Later");
        var page = await _world.Collections();

        page.OpenCollection(2);

        Assert.True(page.ShowEmpty);
        Assert.Equal(("Nothing here yet", "Choose Add titles or Auto-add."), (page.EmptyTitle, page.EmptyHint));
    }

    [AvaloniaFact]
    public async Task ARefresh_KeepsTheOpenCollection_AndFollowsItsName()
    {
        var page = await Opened();
        var alien = page.Card("Alien");

        _world.Library.RenameCollection(1, "Xenomorphs");
        await page.RefreshAsync();

        Assert.Equal("Xenomorphs", page.Heading);
        Assert.Same(alien, page.Card("Alien"));
    }

    [AvaloniaFact]
    public async Task ACollectionThatGoes_WhileOpen_LeadsBackToTheTiles()
    {
        var page = await Opened();
        _world.AddCollection(2, "Later");

        _world.Library.DeleteCollection(1);
        await page.RefreshAsync();

        Assert.False(page.IsOpen);
        Assert.Equal(["Later"], page.Names());
    }

    [AvaloniaFact]
    public async Task AnUnchangedLibrary_KeepsTheTilesAndCards()
    {
        Seed();
        var page = await _world.Collections();
        var tiles = page.Items.ToList();
        var resets = 0;
        page.Items.CollectionChanged += (_, _) => resets++;
        page.Saved.CollectionChanged += (_, _) => resets++;

        await page.RefreshAsync();
        Assert.Equal(0, resets);
        Assert.Equal(tiles, page.Items);

        page.OpenCollection(1);
        var cards = page.Items.Concat(page.Saved).ToList();
        resets = 0;
        await page.RefreshAsync();

        Assert.Equal(0, resets);
        Assert.Equal(cards, page.Items.Concat(page.Saved));
    }

    [AvaloniaFact]
    public async Task NewCollection_MakesAnEmptyOne()
    {
        Seed();
        var page = await _world.Collections();
        _world.NameAnswer = "Later";

        await page.NewCollectionCommand.ExecuteAsync(null);

        Assert.Equal("create:Later:", Assert.Single(_world.Library.Edits));
        Assert.Equal(["Alien saga", "Later"], page.Names());
        Assert.Equal("Name already used", _world.NamesAsked[0].Check!("alien SAGA"));
    }

    [AvaloniaFact]
    public async Task TheHeaderCommands_RenameAndDeleteTheOpenCollection()
    {
        var page = await Opened();
        _world.NameAnswer = "Xenomorphs";

        await page.RenameCollectionCommand.ExecuteAsync(null);

        Assert.Contains("renamecollection:1:Xenomorphs", _world.Library.Edits);
        Assert.Equal("Xenomorphs", page.Heading);
        Assert.Equal("Alien saga", _world.NamesAsked[0].Name);

        _world.ConfirmAnswer = false;
        await page.DeleteCollectionCommand.ExecuteAsync(null);
        Assert.True(page.IsOpen);

        _world.ConfirmAnswer = true;
        await page.DeleteCollectionCommand.ExecuteAsync(null);

        Assert.Contains("deletecollection:1", _world.Library.Edits);
        Assert.False(page.IsOpen);
        Assert.Equal("Delete collection \"Xenomorphs\"? Titles stay in the library.", _world.Confirmations[^1]);
    }

    [AvaloniaFact]
    public async Task ATilesMenu_OpensRenamesAndDeletes()
    {
        Seed();
        var page = await _world.Collections();
        var menu = page.Items[0].MenuEntries();

        Assert.Equal(["Open", "-", "Rename", "Customization", "-", "Delete collection"], menu.Headers());
        Assert.Equal(["Choose photo", "Choose drawing", "Choose poster from collection", "Folder colour"], menu.Entry("Customization").Submenu!().Headers());
        await menu.Choose("Open");
        Assert.True(page.IsOpen);
    }

    [AvaloniaFact]
    public async Task ATilesPhoto_IsChosenShownAndRemoved_FromItsMenu()
    {
        Seed();
        var page = await _world.Collections();
        Assert.False(((CollectionTileViewModel)page.Items[0]).HasPhoto);
        _world.PickImage = () => Task.FromResult<byte[]?>([1, 2, 3]);

        await page.Items[0].MenuEntries().Entry("Customization").Submenu!().Choose("Choose photo");

        Assert.Contains("collectionimage:1:3", _world.Library.Edits);
        var tile = (CollectionTileViewModel)page.Items[0];
        Assert.True(tile.HasPhoto);
        Assert.Empty(tile.Previews);
        var customization = tile.MenuEntries().Entry("Customization").Submenu!();
        Assert.Equal(["Choose photo", "Choose drawing", "Choose poster from collection", "Remove picture", "Folder colour"], customization.Headers());

        await customization.Choose("Remove picture");

        Assert.Contains("collectionimage:1:none", _world.Library.Edits);
        Assert.False(((CollectionTileViewModel)page.Items[0]).HasPhoto);
    }

    [AvaloniaFact]
    public async Task APictureThatCannotBeRead_IsSaidSo_AndChangesNothing()
    {
        Seed();
        var page = await _world.Collections();
        _world.PickImage = () => Task.FromException<byte[]?>(new InvalidDataException("That file isn't a picture."));

        await page.Items[0].MenuEntries().Entry("Customization").Submenu!().Choose("Choose photo");

        Assert.Equal("That file isn't a picture.", Assert.Single(_world.Messages));
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("collectionimage", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task RenamingACollection_MayKeepItsOwnName_InAnotherCase()
    {
        _world.AddCollection(1, "Crime");
        _world.AddCollection(2, "Heists");
        var page = await _world.Collections();

        await page.Items[0].MenuEntries().Choose("Rename");

        var prompt = _world.NamesAsked[0];
        Assert.Null(prompt.Check!("CRIME"));
        Assert.Equal("Name already used", prompt.Check("heists"));
    }

    // ---- Menus inside a collection ----

    [AvaloniaFact]
    public async Task AMembersMenu_TakesItOutOfThisCollection()
    {
        var page = await Opened();

        var headers = page.Card("Alien").MenuEntries().Headers();
        var at = Array.IndexOf(headers, "Add to collection");
        Assert.Equal(CollectionsViewModel.RemoveEntry, headers[at + 1]);

        await page.Card("Alien").MenuEntries().Choose(CollectionsViewModel.RemoveEntry);

        Assert.Contains("remove:1:1", _world.Library.Edits);
        Assert.Equal(["Alien Earth", "Prometheus"], page.Names());
    }

    [AvaloniaFact]
    public async Task AWatchlistMembersMenu_OpensIt_AndTakesItOut()
    {
        var page = await Opened();
        var card = page.Card("Alien Romulus");

        Assert.Equal(["Open", "-", "Add to collection", CollectionsViewModel.RemoveEntry], card.MenuEntries().Headers());
        await card.MenuEntries().Choose(CollectionsViewModel.RemoveEntry);

        Assert.Contains("removesaved:1:Movie:77", _world.Library.Edits);
        Assert.Empty(page.Saved);
    }

    [AvaloniaFact]
    public async Task ASelectionAcrossBothGroups_OffersOnlyTheCollectionEntries()
    {
        var page = await Opened();
        page.Selection.Toggle(page.Card("Alien"));
        page.Selection.Toggle(page.Card("Alien Romulus"));

        Assert.Equal(["Add to collection", CollectionsViewModel.RemoveEntry], page.Selection.Actions.Headers());
        await page.Selection.Actions.Choose(CollectionsViewModel.RemoveEntry);

        Assert.Equal(["remove:1:1", "removesaved:1:Movie:77"], _world.Library.Edits);
        Assert.False(page.Selection.IsActive);
    }

    [AvaloniaFact]
    public async Task ASelectionOfLibraryTitles_OffersTheBulkEditsToo()
    {
        var page = await Opened();
        page.Selection.Toggle(page.Card("Alien"));
        page.Selection.Toggle(page.Card("Prometheus"));

        Assert.Equal(
            ["Mark watched", "-", "Add to collection", CollectionsViewModel.RemoveEntry, "-", "Not movies or shows", "-", "Hide", "Move to Archive", "Delete from disk"],
            page.Selection.Actions.Headers());
    }

    // ---- Add titles ----

    [AvaloniaFact]
    public async Task AddTitles_ListsTheLibraryAndTheWatchlist_WithTheMembersTicked()
    {
        var page = await Opened();
        var started = 0;
        page.AddingStarted += () => started++;

        page.StartAddingCommand.Execute(null);

        Assert.True(page.IsAdding);
        Assert.Equal(1, started);
        Assert.Equal(["Alien", "Alien Earth", "Dark", "Heat", "Prometheus"], page.Names());
        Assert.Equal(["Alien Romulus", "Ronin"], page.SavedNames());
        Assert.Equal(
            ["Alien", "Alien Earth", "Alien Romulus", "Prometheus"],
            page.Items.Concat(page.Saved).OfType<PosterCardViewModel>().Where(c => c.IsSelected).Select(c => c.Name).Order());
        Assert.True(page.ShowsMarks);
        Assert.False(page.Selection.IsEnabled); // a click is not a selection here
        Assert.Empty(page.Card("Heat").MenuEntries());
    }

    [AvaloniaFact]
    public async Task TypingAName_NarrowsBothGroups()
    {
        var page = await Opened();
        page.StartAdding();

        page.AddText = " ro ";
        Assert.Equal(["Prometheus"], page.Names());
        Assert.Equal(["Alien Romulus", "Ronin"], page.SavedNames());

        page.AddText = "zzz";
        Assert.True(page.ShowEmpty);
        Assert.Equal("Nothing matches", page.EmptyTitle);

        page.AddText = "";
        Assert.Equal(5, page.Items.Count);
    }

    [AvaloniaFact]
    public async Task AClickWhileAdding_PutsATitleIn_OrTakesItOut_AndOpensNothing()
    {
        var page = await Opened();
        page.StartAdding();

        page.Card("Heat").OpenCommand.Execute(null);
        Assert.True(page.Card("Heat").IsSelected); // ticked at once
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("add:1:2"));

        page.Card("Alien").OpenTitleCommand.Execute(null); // the name under the poster does the same
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("remove:1:1"));

        page.Card("Ronin").OpenCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("addsaved:1:Movie:78"));

        page.Card("Alien Romulus").OpenCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("removesaved:1:Movie:77"));

        Assert.Empty(_world.Opened);
        Assert.Empty(_world.OpenedOnline);

        await page.RefreshAsync();
        page.StopAddingCommand.Execute(null);

        Assert.False(page.IsAdding);
        Assert.Equal(["Alien Earth", "Prometheus", "Heat"], page.Names()); // what is added goes last
        Assert.Equal(["Ronin"], page.SavedNames());
        Assert.DoesNotContain(page.Items.Concat(page.Saved).OfType<PosterCardViewModel>(), c => c.IsSelected);
        Assert.True(page.Selection.IsEnabled);
    }

    [AvaloniaFact]
    public async Task ARefreshWhileAdding_KeepsTheListAndTheTicks()
    {
        var page = await Opened();
        page.StartAdding();
        page.AddText = "al";

        _world.Library.AddToCollection(1, [2]);
        await page.RefreshAsync();

        Assert.True(page.IsAdding);
        Assert.Equal(["Alien", "Alien Earth"], page.Names());
        page.AddText = "";
        Assert.True(page.Card("Heat").IsSelected);
    }

    [AvaloniaFact]
    public async Task LeavingTheCollection_EndsAdding()
    {
        var page = await Opened();
        page.StartAdding();

        page.CloseCollection();

        Assert.False(page.IsAdding);
        Assert.Equal(["Alien saga"], page.Names());
        page.OpenCollection(1);
        Assert.Equal(["Alien", "Alien Earth", "Prometheus"], page.Names());
    }

    // ---- The custom order ----

    [AvaloniaFact]
    public async Task SortingByName_LeavesTheCustomOrderStored()
    {
        var page = await Opened();
        Assert.True(page.CanReorder);
        page.Move(page.Carried(page.Card("Prometheus")), 0);
        Assert.Equal(["Prometheus", "Alien", "Alien Earth"], page.Names());

        page.SelectedSort = page.SortOptions.Single(o => o.Sort == CollectionSort.Name);

        Assert.Equal(["Alien", "Alien Earth", "Prometheus"], page.Names());
        Assert.False(page.CanReorder);
        page.Move(page.Carried(page.Card("Alien")), 3); // carried to the strip, but rearranges nothing here
        Assert.Equal(["Alien", "Alien Earth", "Prometheus"], page.Names());

        page.SelectedSort = page.SortOptions.Single(o => o.Sort == CollectionSort.Custom);

        Assert.Equal(["Prometheus", "Alien", "Alien Earth"], page.Names());
    }

    [AvaloniaFact]
    public async Task MovingATitle_ShowsTheNewOrderAtOnce_AndStoresIt()
    {
        var page = await Opened();

        page.Move(page.Carried(page.Card("Prometheus")), 0);

        Assert.Equal(["Prometheus", "Alien", "Alien Earth"], page.Names());
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("order:1:3,1,4"));
        await page.RefreshAsync();
        Assert.Equal(["Prometheus", "Alien", "Alien Earth"], page.Names());

        page.Move(page.Carried(page.Card("Alien")), 1); // where it is already
        page.Move(page.Carried(page.Card("Alien")), 2);
        Assert.Single(_world.Library.Edits, e => e.StartsWith("order:", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task SelectedTitles_MoveTogether_AndStaySelected()
    {
        var page = await Opened();
        page.Selection.Toggle(page.Card("Alien"));
        page.Selection.Toggle(page.Card("Alien Earth"));

        var carried = page.Carried(page.Card("Alien Earth"));
        page.Move(carried, 3);

        Assert.Equal(["Alien", "Alien Earth"], carried.Select(c => c.Name));
        Assert.Equal(["Prometheus", "Alien", "Alien Earth"], page.Names());
        Assert.Equal(2, page.Selection.Count);
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("order:1:3,1,4"));
    }

    [AvaloniaFact]
    public async Task TheTiles_AndTheWatchlistTitles_MoveToo()
    {
        Seed();
        _world.AddCollection(2, "Later");
        _world.Library.SavedRows[1] = [new SavedRef(77, TitleKind.Movie), new SavedRef(78, TitleKind.Movie)];
        var page = await _world.Collections();

        page.Move(page.Carried(page.Items[1]), 0);

        Assert.Equal(["Later", "Alien saga"], page.Names());
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("order:2,1"));

        page.OpenCollection(1);
        Assert.Equal(["Alien Romulus", "Ronin"], page.SavedNames());
        page.Move(page.Carried(page.Saved[1]), 0);

        Assert.Equal(["Ronin", "Alien Romulus"], page.SavedNames());
        Assert.Equal(["Alien", "Alien Earth", "Prometheus"], page.Names()); // the library's group is its own
        await Ui.WaitUntil(() => _world.Library.Edits.Contains("ordersaved:1:78,77"));
    }

    [AvaloniaFact]
    public async Task WhileAdding_NothingIsCarried()
    {
        var page = await Opened();

        page.StartAdding();

        Assert.False(page.CanReorder);
        Assert.Empty(page.Carried(page.Card("Alien")));
    }
}
