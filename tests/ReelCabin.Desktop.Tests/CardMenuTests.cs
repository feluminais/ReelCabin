using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>The right-click menu and the selection bar: what they offer and what each entry does.</summary>
public class CardMenuTests
{
    private readonly CardWorld _world = new();

    private static TitleCard Card(int id, string name, CardState state, TitleKind kind = TitleKind.Movie, bool hidden = false) =>
        FakeLibrary.Card(id, name, kind, hidden: hidden) with { State = state };

    private static CardState State(
        bool canPlay = true, bool resumes = false, bool any = false, bool all = false, bool onDisk = true, bool hidden = false,
        bool hiddenFiles = false, bool removable = false) =>
        new(canPlay, resumes, any, all, onDisk, hidden, HiddenFiles: hiddenFiles, CanRemoveMissing: removable);

    private async Task<(TitleGridViewModel Grid, PosterCardViewModel Card)> One(CardState state, bool hidden = false)
    {
        _world.Library.TitleCards.Add(Card(1, "Heat", state, hidden: hidden));
        var grid = await _world.Grid();
        grid.ShowHidden = hidden;
        await grid.RefreshAsync();
        return (grid, grid.Card("Heat"));
    }

    // ---- What is offered ----

    [AvaloniaFact]
    public async Task ATitleCard_OffersEverythingThatApplies()
    {
        var (_, card) = await One(State());

        Assert.Equal(
            ["Open", "Play", "-", "Mark watched", "-", "Add to collection", "-", "Rename", "Change poster", "Fix match", "Not a movie or show", "-", "Media info", "Open in File Explorer", "-", "Hide", "Move to Archive", "Delete from disk"],
            card.MenuEntries().Headers());
        Assert.True(card.MenuEntries().Entry("Delete from disk").IsDanger);
    }

    [AvaloniaFact]
    public async Task EntriesFollowTheTitlesState()
    {
        var (_, started) = await One(State(resumes: true, any: true));
        var headers = started.MenuEntries().Headers();
        Assert.Contains("Resume", headers);
        Assert.DoesNotContain("Play", headers);
        Assert.Contains("Mark watched", headers); // some left
        Assert.Contains("Mark unwatched", headers); // some done
    }

    [AvaloniaFact]
    public async Task AWatchedTitleWithNoFileOnDisk_OffersNeitherPlayNorDelete()
    {
        var (_, card) = await One(State(canPlay: false, any: true, all: true, onDisk: false));

        var headers = card.MenuEntries().Headers();

        Assert.Equal(["Open", "-", "Mark unwatched", "Reset progress", "-", "Add to collection", "-", "Rename", "Change poster", "Fix match", "Not a movie or show", "-", "Hide", "Move to Archive"], headers);
    }

    private async Task<PosterCardViewModel> OneShow(CardState state)
    {
        _world.Library.TitleCards.Add(Card(1, "Dark", state, TitleKind.Show));
        var grid = await _world.Grid(TitleKind.Show);
        return grid.Card("Dark");
    }

    private static string[] WatchedEntries(PosterCardViewModel card) =>
        card.MenuEntries().Headers().Where(h => h.StartsWith("Mark ", StringComparison.Ordinal)).ToArray();

    [AvaloniaFact]
    public async Task AShowCard_MarksTheShowItself_SoItOffersUnwatchedOnlyOnceTheShowIsMarked()
    {
        var started = await OneShow(State(any: true)); // some episodes watched, the show itself not marked

        Assert.Equal(["Mark watched"], WatchedEntries(started));

        await started.MenuEntries().Choose("Mark watched");

        Assert.Contains("markwatched:1::True", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task AMarkedShowCard_OffersMarkUnwatched_WhateverItsEpisodesSay()
    {
        var marked = await OneShow(State(any: true) with { ShowMarkedWatched = true });

        Assert.Equal(["Mark unwatched"], WatchedEntries(marked));

        await marked.MenuEntries().Choose("Mark unwatched");

        Assert.Contains("markwatched:1::False", _world.Library.Edits);
        Assert.Empty(_world.Confirmations); // the episodes are not touched, so there is nothing to confirm
    }

    [AvaloniaFact]
    public async Task AShowCardWithEveryEpisodeWatched_HasNothingToMark()
    {
        var finished = await OneShow(State(any: true, all: true));

        Assert.Empty(WatchedEntries(finished));
    }

    [AvaloniaTheory]
    [InlineData(true, "Show")] // the title was hidden: showing it brings it back
    [InlineData(false, null)] // only its folder is hidden: neither would change anything
    public async Task AHiddenCard_OffersShowOnlyWhenTheTitleWasHidden(bool byEdit, string? offered)
    {
        var (_, card) = await One(State(hidden: byEdit), hidden: true);

        var headers = card.MenuEntries().Headers();

        Assert.DoesNotContain("Hide", headers);
        Assert.Equal(offered is not null, headers.Contains("Show"));
    }

    [AvaloniaFact]
    public async Task AViewer_GetsNoEntryThatEdits()
    {
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false, ManagesFolders = false };
        _world.Library.Continue.Add(FakeLibrary.Resume(2, "Klaus"));
        var (_, card) = await One(State(any: true));
        var home = await _world.Home();

        Assert.Equal(["Open", "Play", "-", "Mark watched", "Mark unwatched", "Reset progress"], card.MenuEntries().Headers());
        Assert.Equal(["Open", "Resume", "Play from start", "-", "Mark watched", "Reset progress", "-", "Remove from Continue watching"], home.ContinueWatching[0].MenuEntries().Headers());
        Assert.Empty(_world.Menu.ForSelection([card], await _world.Grid()));
    }

    // The tile's photo and look stay with the library's owner.
    [AvaloniaFact]
    public async Task AViewersCollection_IsOpenedRenamedAndDeleted_AndKeepsItsLook()
    {
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false, ManagesFolders = false };
        _world.CollectsAsViewer = true;
        _world.AddCollection(1, "Crime");

        var page = await _world.Collections();

        Assert.Equal(["Open", "-", "Rename", "-", "Delete collection"], page.Items[0].MenuEntries().Headers());
    }

    // What a viewer's menu offers goes to their own progress and collections on the server.
    [AvaloniaFact]
    public async Task AViewer_ChangesTheirOwnProgressAndCollections()
    {
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false, ManagesFolders = false };
        _world.CollectsAsViewer = true;
        _world.AddCollection(1, "Crime");
        var (grid, card) = await One(State(any: true));
        await _world.Menu.RefreshCollectionsAsync();

        Assert.Equal(["Open", "Play", "-", "Mark watched", "Mark unwatched", "Reset progress", "-", "Add to collection"], card.MenuEntries().Headers());
        Assert.Equal(["Add to collection"], _world.Menu.ForSelection([card], grid).Headers());

        await card.MenuEntries().Choose("Mark watched");
        await card.MenuEntries().Choose("Reset progress");
        await _world.Menu.SetMembershipAsync(1, [card], member: true, grid);

        Assert.Contains($"markwatched:{card.TitleId}::True", _world.Library.Edits);
        Assert.Contains($"resettitles:{card.TitleId}", _world.Library.Edits);
        Assert.Contains($"add:1:{card.TitleId}", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task AContinueShowCard_MarksAndResetsItsOwnEpisode()
    {
        _world.Library.Continue.Add(FakeLibrary.Resume(1, "Dark", "S01E04") with
        {
            Kind = TitleKind.Show, State = State(resumes: true, any: true),
        });
        var home = await _world.Home();
        var card = home.ContinueWatching[0];

        Assert.Equal(
            ["Open", "Resume", "Play from start", "-", "Mark episode watched", "Reset episode progress", "Reset show progress", "-", "Add to collection", "-", "Rename", "Change poster", "Fix match", "Not a movie or show", "-", "Media info", "Open in File Explorer", "-", "Hide", "Remove from Continue watching", "Move to Archive", "Delete from disk"],
            card.MenuEntries().Headers());

        await card.MenuEntries().Choose("Mark episode watched");
        await card.MenuEntries().Choose("Reset episode progress");

        Assert.Contains("markwatched::10:True", _world.Library.Edits); // the file, not the show
        Assert.Contains("reset:10", _world.Library.Edits);
        Assert.Empty(_world.Titles.Confirmations); // one episode asks nothing
    }

    [AvaloniaFact]
    public async Task AContinueCardOfTheNextEpisode_ResetsOnlyTheWholeShow_AfterAsking()
    {
        _world.Library.Continue.Add(FakeLibrary.Resume(1, "Dark", "S01E05") with
        {
            Kind = TitleKind.Show, IsNext = true, State = State(any: true),
        });
        var home = await _world.Home();
        var card = home.ContinueWatching[0];

        Assert.DoesNotContain("Reset episode progress", card.MenuEntries().Headers());
        _world.Titles.ConfirmAnswer = false;
        await card.MenuEntries().Choose("Reset show progress");
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("resettitles", StringComparison.Ordinal));

        _world.Titles.ConfirmAnswer = true;
        await card.MenuEntries().Choose("Reset show progress");

        Assert.Equal("Reset progress of \"Dark\"?", _world.Titles.Confirmations[^1].Question);
        Assert.Contains("resettitles:1", _world.Library.Edits);
        Assert.Empty(home.ContinueWatching);
    }

    [AvaloniaFact]
    public async Task AStartedMovieCard_ResetsWithoutAsking()
    {
        var (_, card) = await One(State(resumes: true));

        await card.MenuEntries().Choose("Reset progress");

        Assert.Contains("resettitles:1", _world.Library.Edits);
        Assert.Empty(_world.Titles.Confirmations);
    }

    [AvaloniaFact]
    public async Task AShowCard_AsksBeforeResetting()
    {
        var show = await OneShow(State(any: true));
        _world.Titles.ConfirmAnswer = false;

        await show.MenuEntries().Choose("Reset progress");

        Assert.Single(_world.Titles.Confirmations);
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("resettitles", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task ARecentlyAddedCard_CanBeTakenOffTheList()
    {
        _world.Library.Recent.Add(FakeLibrary.Card(2, "Coco"));
        _world.Library.Continue.Add(FakeLibrary.Resume(3, "Klaus"));
        var home = await _world.Home();

        Assert.Contains("Remove from Recently added", home.RecentlyAdded[0].MenuEntries().Headers());
        Assert.DoesNotContain("Remove from Recently added", home.ContinueWatching[0].MenuEntries().Headers());

        await home.RecentlyAdded[0].MenuEntries().Choose("Remove from Recently added");

        Assert.Contains("dismiss:2", _world.Library.Edits);
        Assert.Empty(home.RecentlyAdded);
        Assert.Equal("Coco removed from Recently added", _world.Menu.Notice.Text);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);

        Assert.Equal("restore:2", _world.Library.Edits[^1]);
    }

    [AvaloniaFact]
    public async Task AContinueWatchingCard_CanBeTakenOffTheList()
    {
        _world.Library.Recent.Add(FakeLibrary.Card(2, "Coco"));
        _world.Library.Continue.Add(FakeLibrary.Resume(3, "Klaus"));
        var home = await _world.Home();
        var klaus = home.ContinueWatching[0];

        Assert.DoesNotContain("Remove from Continue watching", home.RecentlyAdded[0].MenuEntries().Headers());

        await klaus.MenuEntries().Choose("Remove from Continue watching");

        Assert.Contains($"dismisscontinue:{klaus.TitleId}", _world.Library.Edits);
        Assert.Empty(home.ContinueWatching);
        Assert.Equal("Klaus removed from Continue watching", _world.Menu.Notice.Text);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);

        Assert.Equal($"restorecontinue:{klaus.TitleId}", _world.Library.Edits[^1]);
    }

    [AvaloniaFact]
    public async Task Hide_OffersUndo_ThatShowsOnlyTheTitlesItHid()
    {
        _world.AddFilms(2);
        var grid = await _world.Grid();

        await grid.Card("Film 001").MenuEntries().Choose("Hide");

        Assert.Equal("Film 001 hidden", _world.Menu.Notice.Text);
        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);
        var hides = _world.Library.Edits.Where(e => e.StartsWith("titleshidden:", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, hides.Count);
        Assert.Equal(hides[0].Replace(":True", ":False", StringComparison.Ordinal), hides[1]);
    }

    [AvaloniaFact]
    public async Task InsideASelection_TheMenuActsOnAllOfIt()
    {
        _world.AddFilms(3);
        var grid = await _world.Grid();
        grid.Selection.Click(grid.Card("Film 001"), KeyModifiers.Control);
        grid.Selection.Click(grid.Card("Film 002"), KeyModifiers.None);

        var inside = grid.Card("Film 002").MenuEntries();
        var outside = grid.Card("Film 003").MenuEntries();

        Assert.Equal(["Mark watched", "-", "Add to collection", "-", "Not movies or shows", "-", "Hide", "Move to Archive", "Delete from disk"], inside.Headers());
        Assert.Equal(inside.Headers(), grid.Selection.Actions.Headers());
        Assert.Contains("Rename", outside.Headers()); // a card outside the selection speaks for itself
        Assert.Equal(2, grid.Selection.Count); // and leaves the selection as it was

        await inside.Choose("Mark watched");

        Assert.Contains("markwatched:1,2::True", _world.Library.Edits);
        Assert.False(grid.Selection.IsActive);
    }

    [AvaloniaFact]
    public async Task ASelectionOfOne_KeepsTheCardsFullMenu()
    {
        _world.AddFilms(2);
        var grid = await _world.Grid();
        grid.Selection.Toggle(grid.Card("Film 001"));

        Assert.Contains("Rename", grid.Card("Film 001").MenuEntries().Headers());
    }

    [AvaloniaFact]
    public async Task BulkEdits_AreOneCallEach()
    {
        _world.AddFilms(3);
        _world.AddCollection(1, "Mixed", 3);
        var grid = await _world.Grid();

        grid.Selection.SelectAll(); // the one in a collection is on the grid like the others
        await grid.Selection.Actions.Choose("Hide");
        Assert.Equal("titleshidden:1,2,3:True", Assert.Single(_world.Library.Edits));

        _world.Library.Edits.Clear();
        grid.ShowHidden = true;
        await Ui.WaitUntil(() => grid.Items.OfType<PosterCardViewModel>().Count() == 3);
        grid.Selection.SelectAll();
        await grid.Selection.Actions.Entry("Add to collection").Submenu!().Choose("Mixed");
        Assert.Equal("add:1:1,2,3", Assert.Single(_world.Library.Edits));
    }

    [AvaloniaFact]
    public async Task AFailedEdit_IsLogged_AndTheSelectionStays()
    {
        _world.AddFilms(2);
        var grid = await _world.Grid();
        grid.Selection.SelectAll();
        _world.Library.EditFailure = new InvalidOperationException("The disk is full.");

        await grid.Selection.Actions.Choose("Hide");

        Assert.Contains(_world.Hub.Recent, e => e.Level == ActivityLevel.Error && e.Message == "Couldn't hide: The disk is full.");
        Assert.Equal(2, grid.Selection.Count);
    }

    // ---- Collections ----

    [AvaloniaFact]
    public async Task AddToCollection_ListsEveryCollection_TickingTheOnesTheTitleIsIn()
    {
        _world.AddFilms(3);
        _world.AddCollection(1, "First", 1);
        _world.AddCollection(2, "Second", 2);
        var grid = await _world.Grid();

        var entries = grid.Card("Film 001").MenuEntries().Entry("Add to collection").Submenu!();

        Assert.Equal(["First", "Second", "-", "New collection"], entries.Headers());
        Assert.Equal([true, false], entries.Take(2).Select(e => e.IsChecked));

        await entries.Choose("Second");
        Assert.Contains("add:2:1", _world.Library.Edits);
        Assert.Contains(1, _world.Library.CollectionRows.Single(c => c.Id == 1).TitleIds); // it stays in the first

        await entries.Choose("First"); // the ticked one takes it out
        Assert.Contains("remove:1:1", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task ACollectionThatHoldsOnlySomeOfASelection_IsNotTicked_AndTakesTheRest()
    {
        _world.AddFilms(3);
        _world.AddCollection(1, "First", 1);
        var grid = await _world.Grid();
        grid.Selection.Toggle(grid.Card("Film 001"));
        grid.Selection.Toggle(grid.Card("Film 002"));

        var first = grid.Selection.Actions.Entry("Add to collection").Submenu!().Entry("First");

        Assert.False(first.IsChecked);
        await first.Run!();
        Assert.Contains("add:1:1,2", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task NewCollection_AsksForAName_ThatIsNotUsed()
    {
        _world.AddFilms(3);
        _world.AddCollection(1, "Crime", 1);
        var grid = await _world.Grid();
        grid.Selection.Toggle(grid.Card("Film 002"));
        grid.Selection.Toggle(grid.Card("Film 003"));
        var entries = grid.Selection.Actions.Entry("Add to collection").Submenu!();

        _world.NameAnswer = null;
        await entries.Choose("New collection");
        Assert.Empty(_world.Library.Edits);
        Assert.Equal(2, grid.Selection.Count); // cancelled: nothing changed

        var prompt = _world.NamesAsked[0];
        Assert.Equal(("New collection", "Create"), (prompt.Heading, prompt.Confirm));
        Assert.Equal("Name already used", prompt.Check("crime"));
        Assert.Null(prompt.Check("Heists"));

        _world.NameAnswer = "Heists";
        await entries.Choose("New collection");

        Assert.Equal(["create:Heists:", "add:2:2,3"], _world.Library.Edits);
        Assert.Equal(["Crime", "Heists"], _world.Menu.Collections.Select(c => c.Name));
        Assert.False(grid.Selection.IsActive);
    }

    [AvaloniaTheory]
    [InlineData("Mine", "rename:Title:1:Mine")]
    [InlineData("", "rename:Title:1:")] // back to the original name
    [InlineData("Heat", null)] // unchanged
    [InlineData(null, null)] // cancelled
    public async Task Rename_SetsTheDisplayName(string? answer, string? edit)
    {
        var (_, card) = await One(State());
        _world.NameAnswer = answer;

        await card.MenuEntries().Choose("Rename");

        Assert.Equal(edit is null ? [] : [edit], _world.Library.Edits);
        var prompt = Assert.Single(_world.NamesAsked);
        Assert.Equal(("Heat", true), (prompt.Name, prompt.AllowEmpty));
    }

    [AvaloniaFact]
    public async Task Play_StartsTheNextFile_OrOpensSettingsWithoutAPlayer()
    {
        _world.Library.Next[1] = 42;
        var (_, card) = await One(State());

        await card.MenuEntries().Choose("Play");
        Assert.Equal(42, Assert.Single(_world.Titles.Playback.Played).FileId);

        _world.Titles.Player = null;
        await card.MenuEntries().Choose("Play");
        Assert.Equal(1, _world.SettingsOpened);
        Assert.Single(_world.Titles.Playback.Played);
    }

    [AvaloniaFact]
    public async Task PlayIn_OffersTheOtherPlayers_AndStartsTheFileInTheOnePicked()
    {
        _world.Library.Next[1] = 42;
        var (_, card) = await One(State());
        Assert.Null(card.MenuEntries().Entry("Play").Split); // Play's own player is the only one

        _world.Titles.Players.AddRange([new("mpc-hc", "MPC-HC", true), new("vlc", "VLC", false), new("mpv", "mpv", false)]);
        await _world.Menu.RefreshPlayersAsync();

        var entries = card.MenuEntries();
        Assert.Equal(["Open", "Play"], entries.Headers()[..2]);
        var split = Assert.IsType<MenuEntry>(entries.Entry("Play").Split);
        Assert.Equal("Play in", split.Header);
        var players = split.Submenu!();
        Assert.Equal(["VLC", "mpv"], players.Headers());

        await players.Choose("VLC");

        Assert.Equal(42, Assert.Single(_world.Titles.Playback.Played).FileId);
        Assert.Equal(["vlc"], _world.Titles.Playback.Players);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // the flyout of an episode row's "⋯" button
    public async Task PlayIn_ClosesTheMenu_WhenAPlayerIsPicked(bool inFlyout)
    {
        _world.Library.Next[1] = 42;
        var (_, card) = await One(State());
        _world.Titles.Players.AddRange([new("mpc-hc", "MPC-HC", true), new("vlc", "VLC", false)]);
        await _world.Menu.RefreshPlayersAsync();

        var controls = MenuViews.Items(card.MenuEntries());
        var menu = new ContextMenu();
        var flyout = new MenuFlyout();
        if (inFlyout) flyout.ItemsSource = controls;
        else menu.ItemsSource = controls;
        var host = new Border { ContextMenu = menu, Width = 700, Height = 700 };
        var window = new Window { Width = 700, Height = 700, Content = host };
        window.Show();
        try
        {
            if (inFlyout) flyout.ShowAt(host);
            else menu.Open(host);
            Ui.Flush();
            var row = (Grid)((MenuItem)controls[1]).Header!;
            var playIn = row.GetVisualDescendants().OfType<MenuItem>().Single();
            window.MouseMove(Centre(playIn));
            Ui.Flush();
            Assert.True(playIn.IsSubMenuOpen);

            var at = Centre((MenuItem)playIn.Items[0]!);
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Ui.Flush();

            Assert.False(menu.IsOpen || flyout.IsOpen);
            await Ui.WaitUntil(() => _world.Titles.Playback.Players.Count == 1);
            Assert.Equal(["vlc"], _world.Titles.Playback.Players);
        }
        finally
        {
            menu.Close();
            flyout.Hide();
            window.Close();
        }

        Avalonia.Point Centre(Control control) => Avalonia.VisualExtensions.TranslatePoint(
            control, new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
    }

    [AvaloniaFact]
    public async Task Resume_SplitsWithResumeIn_AndOffersPlayFromStart()
    {
        _world.Library.Next[1] = 42;
        var (_, card) = await One(State(resumes: true));
        _world.Titles.Players.AddRange([new("mpc-hc", "MPC-HC", true), new("vlc", "VLC", false)]);
        await _world.Menu.RefreshPlayersAsync();

        var entries = card.MenuEntries();
        Assert.Equal(["Open", "Resume", "Play from start"], entries.Headers()[..3]);
        var split = Assert.IsType<MenuEntry>(entries.Entry("Resume").Split);
        Assert.Equal("Resume in", split.Header);

        // Visual split row has primary button, divider, and submenu item, and renders cleanly inside a ContextMenu.
        var controls = MenuViews.Items(entries);
        var hostItem = Assert.IsType<MenuItem>(controls[1]);
        Assert.Contains("menuSplitHost", hostItem.Classes);
        var row = Assert.IsType<Grid>(hostItem.Header);
        Assert.Contains("menuSplit", row.Classes);
        var halves = Assert.IsType<Avalonia.Controls.Primitives.UniformGrid>(row.Children[0]);
        var primary = Assert.IsType<Button>(halves.Children[0]);
        Assert.Equal("Resume", primary.Content);
        var sub = Assert.IsType<MenuItem>(halves.Children[1]);
        Assert.Equal("Resume in", sub.Header);

        var menu = new ContextMenu { ItemsSource = controls };
        var host = new Border { ContextMenu = menu, Width = 360, Height = 520 };
        var window = new Window { Width = 360, Height = 520, Content = host };
        window.Show();
        try
        {
            menu.Open(host);
            Ui.Flush();
            var openItem = Assert.IsType<MenuItem>(controls[0]);
            var playFromStartItem = Assert.IsType<MenuItem>(controls[2]);
            Assert.Equal(primary.Bounds.Width, sub.Bounds.Width, 1.0);
            Assert.True(sub.Bounds.Width >= sub.DesiredSize.Width, "\"Resume in\" is cut off");
            Assert.InRange(hostItem.Bounds.Height, openItem.Bounds.Height - 2, openItem.Bounds.Height + 2);

            // Hovering "Resume in" highlights it. Moving to a sibling clears both its submenu and :selected state.
            var subPt = Avalonia.VisualExtensions.TranslatePoint(sub, new Avalonia.Point(sub.Bounds.Width / 2, sub.Bounds.Height / 2), window);
            if (subPt is { } pSub) { window.MouseMove(pSub); Ui.Flush(); }
            Assert.True(sub.IsSelected);

            var sibPt = Avalonia.VisualExtensions.TranslatePoint(playFromStartItem, new Avalonia.Point(playFromStartItem.Bounds.Width / 2, playFromStartItem.Bounds.Height / 2), window);
            if (sibPt is { } pSib) { window.MouseMove(pSib); Ui.Flush(); }
            Assert.False(sub.IsSelected);
            Assert.False(sub.IsSubMenuOpen);
        }
        finally
        {
            menu.Close();
            window.Close();
        }

        await entries.Choose("Resume");
        await entries.Choose("Play from start");

        Assert.Equal([(42, false), (42, true)], _world.Titles.Playback.Played.Select(p => (p.FileId, p.FromStart)));
    }

    [AvaloniaFact]
    public async Task PlayIn_DrawsEachPlayersIcon_FromItsProgram()
    {
        _world.Library.Next[1] = 42;
        var (_, card) = await One(State());
        var program = Path.Combine(Environment.SystemDirectory, "notepad.exe"); // a custom player is any exe
        _world.Titles.Players.AddRange([new("mpc-hc", "MPC-HC", true), new("custom", "notepad", false, program), new("gone", "Gone", false)]);
        await _world.Menu.RefreshPlayersAsync();

        var players = card.MenuEntries().Entry("Play").Split!.Submenu!();
        Assert.Equal([program, null], players.Select(p => p.IconPath));

        var items = MenuViews.Items(players).Cast<MenuItem>().ToList();
        Assert.IsType<Image>(items[0].Icon);
        Assert.Null(items[1].Icon); // no program, no icon

        var menu = new ContextMenu { ItemsSource = items };
        var host = new Border { ContextMenu = menu };
        var window = new Window { Content = host };
        window.Show();
        menu.Open(host);
        var slot = items[0].GetVisualDescendants().OfType<Control>().Single(c => c.Name == "PART_IconPresenter");
        Assert.Equal((20d, 20d), (slot.Width, slot.Height)); // drawn at its own size, not shrunk to 16
        menu.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Open_OpensTheTitlePage_FromAContinueCardToo()
    {
        _world.Library.Continue.Add(FakeLibrary.Resume(7, "Klaus"));
        var home = await _world.Home();

        await home.ContinueWatching[0].MenuEntries().Choose("Open");

        Assert.Equal([7], _world.Opened);
        Assert.Empty(_world.Played);
    }

    [AvaloniaFact]
    public async Task FixMatch_MovesTheTitlesFiles_ToThePick()
    {
        _world.Library.Details[1] = FakeLibrary.Movie(1, "Heat");
        var (_, card) = await One(State());

        await card.MenuEntries().Choose("Fix match"); // closed without a pick
        Assert.Equal(("Heat", TitleKind.Movie, false), Assert.Single(_world.MatchesAsked));
        Assert.Empty(_world.Library.Edits);

        _world.MatchAnswer = new MatchAnswer(new SearchCandidate(603, TitleKind.Movie, "The Matrix", null, 1999, 1, null, null, null));
        await card.MenuEntries().Choose("Fix match");

        Assert.Equal(["fix:10:603:Movie"], _world.Library.Edits);
        await Ui.WaitUntil(() => _world.Titles.Identified == 1);
        Assert.Empty(_world.Messages);
    }

    [AvaloniaFact]
    public async Task FixMatch_Offline_SaysWhy_WithoutOpeningTheSearch()
    {
        var (_, card) = await One(State());
        _world.Hub.SetOnline(false);

        await card.MenuEntries().Choose("Fix match");

        Assert.Equal("Connect to the internet to fix this match", Assert.Single(_world.Messages));
        Assert.Empty(_world.MatchesAsked);
    }

    [AvaloniaFact]
    public async Task FixMatch_MatchAutomatically_TakesBackThePick_AndIdentifies()
    {
        _world.Library.Details[1] = FakeLibrary.Movie(1, "Heat") with { PickedByHand = true };
        var (_, card) = await One(State());
        _world.MatchAnswer = MatchAnswer.Automatic;

        await card.MenuEntries().Choose("Fix match");

        Assert.True(Assert.Single(_world.MatchesAsked).OfferAutomatic);
        Assert.Equal(["forget:1"], _world.Library.Edits);
        await Ui.WaitUntil(() => _world.Titles.Identified == 1);
        Assert.Empty(_world.Messages);
    }

    // ---- Delete from disk ----

    private static DeletePreview Preview(int count) => new(0, $"{count} titles",
        Enumerable.Range(1, count).Select(i => new DeleteFile(i, $@"D:\Films\{i}.mkv", 1024)).ToList());

    [AvaloniaFact]
    public async Task Delete_NeverRunsWithoutTheConfirmation()
    {
        _world.AddFilms(3);
        var grid = await _world.Grid();
        grid.Selection.SelectAll();
        _world.Library.Preview = Preview(3);
        _world.DeleteAnswer = false;

        await grid.Selection.Actions.Choose("Delete from disk");

        Assert.Equal(3, Assert.Single(_world.DeletesAsked).Files.Count); // one confirmation for all of them
        Assert.Equal(["preview:1,2,3"], _world.Library.Edits);
        Assert.Equal(3, grid.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Delete_Confirmed_DeletesOnce_AndSaysWhatStayed()
    {
        _world.AddFilms(2);
        var grid = await _world.Grid();
        grid.Selection.SelectAll();
        _world.Library.Preview = Preview(2);
        _world.Library.DeleteResult = new DeleteResult([@"D:\Films\1.mkv"], [new DeleteFailure(@"D:\Films\2.mkv", "In use.")]);

        await grid.Selection.Actions.Choose("Delete from disk");

        Assert.Equal(1, _world.Library.Edits.Count(e => e == "delete"));
        Assert.Equal(["Deleted 1 file.", "Kept 2.mkv: In use."], Assert.Single(_world.Messages).Split(Environment.NewLine));
        Assert.Contains(_world.Hub.Recent, e => e.Message == "Deleted 1 file of 2 titles.");
        Assert.False(grid.Selection.IsActive);
    }

    [AvaloniaFact]
    public async Task Delete_WithNothingOnDisk_SaysSo_AndAsksNothing()
    {
        var (_, card) = await One(State());

        await card.MenuEntries().Choose("Delete from disk");

        Assert.Equal("No files on disk to delete.", Assert.Single(_world.Messages));
        Assert.Empty(_world.DeletesAsked);
        Assert.DoesNotContain("delete", _world.Library.Edits);
    }

    [Fact]
    public void TheDeleteConfirmation_ForSeveralTitles_CountsThePermanentOnes()
    {
        var several = new ConfirmDeleteViewModel(new DeletePreview(0, "2 titles",
        [
            new DeleteFile(1, @"D:\a.mkv", 1024), new DeleteFile(2, @"\\nas\b.mkv", 1024, true), new DeleteFile(3, @"\\nas\c.mkv", 1024, true),
        ]));

        Assert.Equal("Delete 3 files of 2 titles?", several.Heading);
        Assert.Equal("3.0 KB", several.SizeText);
        Assert.Equal("2 files may be deleted permanently", several.PermanentText);
        Assert.Equal(2, several.Paths.Count(p => p.Note == "May be deleted permanently"));

        var one = new ConfirmDeleteViewModel(new DeletePreview(5, "Heat", [new DeleteFile(1, @"\\nas\a.mkv", 1, true)]));
        Assert.Equal("1 file may be deleted permanently", one.PermanentText);

        var local = new ConfirmDeleteViewModel(new DeletePreview(5, "Heat", [new DeleteFile(1, @"D:\a.mkv", 1)]));
        Assert.Null(local.PermanentText);
    }

    [Theory]
    [InlineData(5, 1, 0, "It moves to the Archive with its watch history.")]
    [InlineData(5, 0, 1, "Its watch history is deleted too.")]
    [InlineData(5, 0, 0, "Its watch history is kept.")]
    [InlineData(0, 3, 0, "3 titles move to the Archive with their watch history.")]
    [InlineData(0, 1, 0, "1 title moves to the Archive with its watch history.")]
    [InlineData(0, 0, 2, "The watch history of 2 titles is deleted too.")]
    [InlineData(0, 0, 0, "Their watch history is kept.")]
    public void TheDeleteConfirmation_SaysWhatHappensToTheTitles(int titleId, int archived, int forgotten, string expected)
    {
        var preview = new DeletePreview(titleId, "Heat", [new DeleteFile(1, @"D:\a.mkv", 1)], new AfterFiles(archived, forgotten));

        Assert.Equal(expected, new ConfirmDeleteViewModel(preview).AfterText);
    }

    // ---- Change poster ----

    private PosterPickerViewModel Picker(PosterState state) =>
        new("Heat", state, _world.Library, _world.PosterSource, Posters.None(), _world.Hub, () => _world.PickImage());

    private static PosterState Chosen(string path = "/chosen.jpg") => new(1, TitleKind.Movie, 949, path, "/default.jpg");

    [AvaloniaFact]
    public async Task ThePicker_ListsCurrent_Default_ThenTheRest()
    {
        _world.PosterSource.Posters.AddRange(["/other.jpg", "/default.jpg", "/more.jpg"]);
        var picker = Picker(Chosen());
        Assert.Equal(["/chosen.jpg", "/default.jpg"], picker.Choices.Select(c => c.PosterPath)); // known at once

        await picker.LoadAsync();

        Assert.Equal(["/chosen.jpg", "/default.jpg", "/other.jpg", "/more.jpg"], picker.Choices.Select(c => c.PosterPath));
        Assert.Equal(["Current", "Default", "", ""], picker.Choices.Select(c => c.Name));
        Assert.Equal([true, false, false, false], picker.Choices.Select(c => c.IsSelected));
        Assert.Equal((949, TitleKind.Movie), Assert.Single(_world.PosterSource.Asked));
        Assert.Null(picker.Message);
        Assert.True(picker.CanReset);
    }

    [AvaloniaFact]
    public async Task ChoosingAPoster_SetsIt_AndCloses()
    {
        _world.PosterSource.Posters.Add("/other.jpg");
        var picker = Picker(Chosen());
        var closed = 0;
        picker.CloseRequested += () => closed++;
        await picker.LoadAsync();

        picker.Choices[2].OpenCommand.Execute(null);

        await Ui.WaitUntil(() => closed == 1);
        Assert.Equal(["poster:1:/other.jpg"], _world.Library.Edits);
        Assert.True(picker.Changed);
    }

    [AvaloniaFact]
    public async Task ChoosingTheCurrentPoster_ChangesNothing()
    {
        var picker = Picker(Chosen());
        var closed = 0;
        picker.CloseRequested += () => closed++;

        picker.Choices[0].OpenCommand.Execute(null);

        await Ui.WaitUntil(() => closed == 1);
        Assert.Empty(_world.Library.Edits);
        Assert.False(picker.Changed);
    }

    [AvaloniaFact]
    public async Task UseDefault_ClearsTheChoice()
    {
        var picker = Picker(Chosen());

        await picker.ResetCommand.ExecuteAsync(null);

        Assert.Equal(["poster:1:"], _world.Library.Edits);
        Assert.True(picker.Changed);
        Assert.False(Picker(Chosen("/default.jpg")).ResetCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task ChooseFile_KeepsThePicture_OrSaysWhyNotInTheUploadMenu()
    {
        var picker = Picker(Chosen());
        picker.OpenUploadCommand.Execute(null);

        await picker.ChooseFileCommand.ExecuteAsync(null); // cancelled
        Assert.Empty(_world.Library.Edits);
        Assert.Null(picker.UploadMessage);

        _world.PickImage = () => Task.FromException<byte[]?>(new InvalidDataException("That file isn't a picture."));
        await picker.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal("That file isn't a picture.", picker.UploadMessage);
        Assert.Null(picker.Message);
        Assert.False(picker.Changed);

        _world.PickImage = () => Task.FromResult<byte[]?>([1, 2, 3]);
        await picker.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(["posterimage:1:3"], _world.Library.Edits);
        Assert.True(picker.Changed);
    }

    [AvaloniaFact]
    public async Task APasteOrADrop_KeepsThePlacedPicture_OrOpensTheUploadMenuToSayWhyNot()
    {
        var picker = Picker(Chosen());
        var closed = 0;
        picker.CloseRequested += () => closed++;
        static Task<SKBitmap?> Photo() => Task.FromResult<SKBitmap?>(new SKBitmap(20, 30));
        var placed = new List<SKBitmap>();
        Func<SKBitmap, Task<byte[]?>> Place(byte[]? poster) => photo =>
        {
            placed.Add(photo);
            return Task.FromResult(poster);
        };

        await picker.PasteAsync(() => Task.FromResult<SKBitmap?>(null), Place([1]));
        Assert.True(picker.IsUploadOpen);
        Assert.Equal("The clipboard has no picture", picker.UploadMessage);
        Assert.Empty(placed);

        picker.CloseUpload();
        await picker.DropAsync(Photo, Place(null)); // the editor cancelled
        Assert.Single(placed);
        Assert.False(picker.IsUploadOpen);
        Assert.Empty(_world.Library.Edits);

        _world.Library.EditFailure = new IOException("No room.");
        await picker.DropAsync(Photo, Place([1, 2]));
        Assert.True(picker.IsUploadOpen);
        Assert.Equal("Couldn't change the poster: No room.", picker.UploadMessage);
        Assert.Equal(0, closed);

        picker.CloseUpload();
        picker.OpenUploadCommand.Execute(null);
        Assert.Null(picker.UploadMessage); // a fresh menu has nothing to say

        await picker.PasteAsync(Photo, Place([1, 2, 3, 4]));
        Assert.Equal(["posterimage:1:4"], _world.Library.Edits);
        Assert.Equal(1, closed);
        Assert.All(placed, photo => Assert.Equal(IntPtr.Zero, photo.Handle)); // each photo is let go once placed
    }

    [AvaloniaFact]
    public async Task AFailedChange_StaysInTheDialog()
    {
        var picker = Picker(Chosen());
        var closed = 0;
        picker.CloseRequested += () => closed++;
        _world.Library.EditFailure = new IOException("No room.");

        await picker.ResetCommand.ExecuteAsync(null);

        Assert.Equal("Couldn't change the poster: No room.", picker.Message);
        Assert.Equal(0, closed);
        Assert.False(picker.Changed);
        Assert.False(picker.IsBusy);
    }

    [AvaloniaTheory]
    [InlineData(UnavailableReason.Offline, "Connect to the internet to see more posters")]
    [InlineData(UnavailableReason.NoKey, "Add a TMDB or OMDb key in Settings")]
    [InlineData(UnavailableReason.ServerError, "TMDB isn't answering. Try again later.")]
    [InlineData(UnavailableReason.RateLimited, "TMDB request limit reached. Try again later.")]
    [InlineData(UnavailableReason.KeyRejected, "TMDB rejected the key. Check it in Settings.")]
    public async Task ThePicker_SaysWhyThereAreNoMorePosters(UnavailableReason reason, string message)
    {
        // The other posters come from TMDB. A missing key names no service when neither has one.
        _world.PosterSource.Failure = new MetadataUnavailableException(
            reason, "x", service: reason == UnavailableReason.NoKey ? null : ApiService.Tmdb);
        var picker = Picker(Chosen());

        await picker.LoadAsync();

        Assert.Equal(message, picker.Message);
        Assert.Equal(2, picker.Choices.Count);
    }

    [AvaloniaFact]
    public async Task ThePicker_ForAnUnidentifiedTitle_OffersOnlyAFile()
    {
        var picker = Picker(new PosterState(1, TitleKind.Movie, null, null, null));

        await picker.LoadAsync();

        Assert.Empty(picker.Choices);
        Assert.Equal("Not identified, so no TMDB posters", picker.Message);
        Assert.Empty(_world.PosterSource.Asked);
        Assert.True(picker.ChooseFileCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task ThePicker_SaysWhenTmdbHasNoOthers()
    {
        _world.PosterSource.Posters.Add("/default.jpg");
        var picker = Picker(Chosen("/default.jpg"));

        await picker.LoadAsync();

        Assert.Equal("TMDB has no other posters", picker.Message);
    }

    [AvaloniaFact]
    public async Task ChangePoster_FromACard_RefreshesAfterAChange()
    {
        _world.Library.Posters[1] = Chosen();
        var (grid, card) = await One(State());
        var queries = 0;
        _world.Library.OnQuery = name => queries += name == nameof(ILibrary.Titles) ? 1 : 0;
        _world.OnChoosePoster = picker => picker.ResetCommand.ExecuteAsync(null);

        await card.MenuEntries().Choose("Change poster");

        Assert.Equal(["poster:1:"], _world.Library.Edits);
        Assert.True(queries > 0);
        Assert.NotNull(grid);
    }

    [Fact]
    public void TheNamePrompt_RefusesAnEmptyOrTakenName()
    {
        var prompt = new NamePromptViewModel(new NamePrompt("New collection", "", "Create")
        {
            Check = name => name == "Taken" ? "Name already used" : null,
        });
        Assert.False(prompt.CanConfirm);
        Assert.False(prompt.HasError);

        prompt.Text = "  Taken ";
        Assert.False(prompt.CanConfirm);
        Assert.Equal("Name already used", prompt.Error);

        prompt.Text = " Free ";
        Assert.True(prompt.CanConfirm);
        Assert.Equal("Free", prompt.Answer);

        var title = new NamePromptViewModel(new NamePrompt("Rename", "Heat", "Save") { AllowEmpty = true });
        title.Text = " ";
        Assert.True(title.CanConfirm);
        Assert.Equal("", title.Answer);
    }

    // ---- A hide that came with the files ----

    [AvaloniaFact]
    public async Task ACardHiddenThroughItsFiles_OffersShow_WhichShowsTheTitle()
    {
        var (_, card) = await One(State(hiddenFiles: true), hidden: true);

        var headers = card.MenuEntries().Headers();
        Assert.Contains("Show", headers);
        Assert.DoesNotContain("Hide", headers);

        await card.MenuEntries().Choose("Show");

        Assert.Contains("titleshidden:1:False", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task AVisibleCardWithOneHiddenFile_StillOffersHide_AndNoShow()
    {
        var (_, card) = await One(State(hiddenFiles: true));

        var headers = card.MenuEntries().Headers();

        Assert.Contains("Hide", headers);
        Assert.DoesNotContain("Show", headers);
    }

    // ---- Fix match takes every file ----

    [AvaloniaFact]
    public async Task FixMatch_MovesTheFilesTheTitlePageDoesNotList_Too()
    {
        _world.Library.Details[1] = FakeLibrary.Movie(1, "Heat");
        _world.Library.UnlistedFiles[1] = [11, 12]; // a second version, and a missing duplicate
        var (_, card) = await One(State());
        _world.MatchAnswer = new MatchAnswer(new SearchCandidate(603, TitleKind.Movie, "The Matrix", null, 1999, 1, null, null, null));

        await card.MenuEntries().Choose("Fix match");

        Assert.Equal(["fix:10:603:Movie", "fix:11:603:Movie", "fix:12:603:Movie"], _world.Library.Edits);
    }

    // ---- Remove from library ----

    [AvaloniaFact]
    public async Task ACardWhoseFilesAreGone_OffersRemoveFromLibrary_BehindAQuestion()
    {
        var (_, card) = await One(State(canPlay: false, onDisk: false, removable: true));
        Assert.Equal("Remove from library", card.MenuEntries().Headers()[^1]);
        Assert.True(card.MenuEntries().Entry("Remove from library").IsDanger);

        _world.Titles.ConfirmAnswer = false;
        await card.MenuEntries().Choose("Remove from library");
        Assert.Empty(_world.Library.Edits);

        _world.Titles.ConfirmAnswer = true;
        await card.MenuEntries().Choose("Remove from library");

        Assert.Equal(["removemissing:Title:1"], _world.Library.Edits);
        var asked = _world.Titles.Confirmations[^1];
        Assert.Equal("Remove \"Heat\" from the library?", asked.Question);
        Assert.Equal("It moves to the Archive with its watch history.", asked.Detail);
        Assert.Empty(_world.Messages);
    }

    [AvaloniaFact]
    public async Task RemoveFromLibrary_IsNotOffered_WhileTheFolderIsUnavailableOrAFileIsOnDisk()
    {
        var (_, card) = await One(State(canPlay: false, onDisk: false)); // missing, on a drive that is not connected

        Assert.DoesNotContain("Remove from library", card.MenuEntries().Headers());
    }

    [AvaloniaFact]
    public async Task RemoveFromLibrary_ThatRemovedNothing_SaysSo()
    {
        var (_, card) = await One(State(canPlay: false, onDisk: false, removable: true));
        _world.Library.RemoveMissingResult = 0;

        await card.MenuEntries().Choose("Remove from library");

        Assert.Equal(["Nothing was removed. The files are back on disk, or their folder can't be read right now."], _world.Messages);
    }

    [AvaloniaFact]
    public async Task AViewer_IsNotOfferedRemoveFromLibraryOrShow()
    {
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false };
        var (grid, card) = await One(State(canPlay: false, onDisk: false, hiddenFiles: true, removable: true), hidden: true);

        var headers = card.MenuEntries().Headers();

        Assert.DoesNotContain("Remove from library", headers);
        Assert.DoesNotContain("Show", headers);
        Assert.Empty(_world.Menu.ForSelection([card], grid));
    }
}
