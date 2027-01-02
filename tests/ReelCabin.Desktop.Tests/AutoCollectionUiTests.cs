using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>Making a collection from the filters of Movies and Shows, and changing what a collection adds by itself.</summary>
public class AutoCollectionUiTests
{
    private readonly CardWorld _world = new();

    private FakeLibrary Library => _world.Library;

    private static TitleFacts Facts(string genre, string actor = "Someone") => new([genre], [new PersonRef(1, actor)], [], "en", 100);

    // Two comedies, one of them watched, a comedy show and a drama.
    private void Seed()
    {
        Library.TitleCards.Add(FakeLibrary.Card(1, "Airplane") with { Facts = Facts("Comedy", "Leslie Nielsen"), ImdbVotes = 900 });
        Library.TitleCards.Add(FakeLibrary.Card(2, "Big") with { Facts = Facts("Comedy"), Watched = true, ImdbVotes = 50 });
        Library.TitleCards.Add(FakeLibrary.Card(3, "Heat") with { Facts = Facts("Drama") });
        Library.TitleCards.Add(FakeLibrary.Card(4, "Cheers", TitleKind.Show) with { Facts = Facts("Comedy") });
        _world.AddCollection(1, "Funny", 3);
    }

    private async Task<CollectionsViewModel> Opened(TitleFilter? filter = null)
    {
        Seed();
        if (filter is not null) Library.CollectionFilters[1] = filter;
        var page = await _world.Collections();
        page.OpenCollection(1);
        return page;
    }

    private static FilterChoice Genre(FilterBarViewModel bar, string name) => bar.Genres.Single(g => g.Label == name);

    private string[] Stored() => Library.Edits.Where(e => e.StartsWith("filter:", StringComparison.Ordinal)).ToArray();

    // ---- Save as collection ----

    [AvaloniaFact]
    public async Task SavingTheFilters_MakesACollectionNamedAfterThem_AndUndoDeletesIt()
    {
        Seed();
        var grid = await _world.Grid();
        grid.Filter.SelectedGenre = Genre(grid.Filter, "Comedy");
        grid.Filter.Seen = WatchState.Unwatched;
        _world.AskName = prompt => Task.FromResult<string?>(prompt.Name);

        grid.Filter.SaveCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Menu.Notice.IsOpen);

        var asked = Assert.Single(_world.NamesAsked);
        Assert.Equal(("New collection", "Comedy, Unwatched", "New matches are added automatically."), (asked.Heading, asked.Name, asked.Hint));
        Assert.Equal("1 title added to Comedy, Unwatched", _world.Menu.Notice.Text);
        var made = Library.Collections(includeHidden: false).Single(c => c.Name == "Comedy, Unwatched");
        Assert.Equal(new TitleFilter(Kind: TitleKind.Movie, Genre: "Comedy", Seen: WatchState.Unwatched).ToJson(), made.Filter!.ToJson());
        Assert.Equal("Airplane", Assert.Single(made.Titles).Name);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Equal("Funny", Assert.Single(Library.Collections(includeHidden: false)).Name);
    }

    [AvaloniaFact]
    public async Task Save_IsOnWhileAFilterOrATitleIs_AndShowHiddenIsNotOne()
    {
        Seed();
        var filter = (await _world.Grid()).Filter;
        Assert.True(filter.CanSaveAsCollection);
        Assert.False(filter.HasFilter);

        filter.ShowHidden = true;
        Assert.False(filter.HasFilter);
        filter.Text = " ";
        Assert.False(filter.HasFilter);
        filter.Text = "air";
        Assert.True(filter.HasFilter);
        Assert.True(filter.CanSaveNow);
    }

    [AvaloniaFact]
    public async Task AFilterByMyRating_IsSavedOnlyWithoutIt()
    {
        Seed();
        var filter = (await _world.Grid()).Filter;
        filter.OfferMyRating(true);
        filter.Text = "air";
        filter.SelectedMyRating = filter.MyRatings.Single(c => c.Value is 80);
        Assert.False(filter.CanSaveNow);
        Assert.Equal("Set My rating to Any first.", filter.SaveProblem);

        filter.SelectedMyRating = filter.MyRatings[0];
        Assert.True(filter.CanSaveNow);
        Assert.Null(filter.SaveProblem);
    }

    [AvaloniaFact]
    public async Task ACanceledName_MakesNothing_AndAFilterNothingMatchesSaysOnlyThatItWasMade()
    {
        Seed();
        var grid = await _world.Grid();
        grid.FilterText = "zzz";
        grid.Filter.SaveCommand.Execute(null);
        Ui.Flush();
        Assert.Single(Library.CollectionRows);
        Assert.False(_world.Menu.Notice.IsOpen);

        _world.NameAnswer = "Later";
        grid.Filter.SaveCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Menu.Notice.IsOpen);
        Assert.Equal("Later created", _world.Menu.Notice.Text);
    }

    [AvaloniaFact]
    public async Task ASharedLibraryTooOldForFilters_SaysSo()
    {
        Seed();
        var grid = await _world.Grid();
        grid.FilterText = "air";
        _world.NameAnswer = "Air";
        Library.EditFailure = new NotSupportedException("Update ReelCabin on the owner's PC.");

        grid.Filter.SaveCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Messages.Count > 0);

        Assert.Equal(["Update ReelCabin on the owner's PC."], _world.Messages);
        Assert.False(_world.Menu.Notice.IsOpen);
    }

    [AvaloniaFact]
    public async Task WithoutCollections_ThereIsNothingToSaveInto()
    {
        Seed();
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false, ManagesFolders = false };

        Assert.False((await _world.Grid()).Filter.CanSaveAsCollection);
    }

    // ---- Auto-add ----

    [AvaloniaFact]
    public async Task APick_IsStoredAtOnce_AndTheMatchesShowAfterWhatWasAddedByHand()
    {
        var page = await Opened();
        Assert.Equal(("Auto-add", false), (page.AutoAdd.ButtonText, page.ShowAutoAddLine));

        page.AutoAdd.SelectedGenre = Genre(page.AutoAdd, "Comedy");
        page.AutoAdd.SelectedType = page.AutoAdd.Types.Single(t => t.Label == "Movies");
        await Ui.WaitUntil(() => page.Items.Count == 3);

        Assert.Equal(["Heat", "Airplane", "Big"], page.Names());
        Assert.Equal(("Auto-add (2)", "Movies · Comedy", true), (page.AutoAdd.ButtonText, page.AutoAddLine, page.ShowAutoAddLine));

        page.CloseCollectionCommand.Execute(null);
        Assert.Equal("3 titles · Auto", Assert.IsType<CollectionTileViewModel>(Assert.Single(page.Items)).CountText);
        Assert.False(page.ShowAutoAddLine);
    }

    [AvaloniaFact]
    public async Task Clear_TurnsAutoAddOff_AndLeavesWhatWasAddedByHand()
    {
        var page = await Opened(new TitleFilter(Text: "e", Genre: "Comedy"));
        Assert.Equal(("e", "Auto-add (2)", "\"e\" · Comedy"), (page.AutoAdd.Text, page.AutoAdd.ButtonText, page.AutoAddLine));

        page.AutoAdd.ClearCommand.Execute(null);
        await Ui.WaitUntil(() => page.Items.Count == 1);

        Assert.Equal(["Heat"], page.Names());
        Assert.Equal(["filter:1:{}"], Stored());
        Assert.Equal(("", "Auto-add", (string?)null), (page.AutoAdd.Text, page.AutoAdd.ButtonText, page.AutoAddLine));
    }

    [AvaloniaFact]
    public async Task PicksMadeFasterThanTheyAreStored_EndWithTheLastOne()
    {
        var page = await Opened();

        foreach (var text in new[] { "a", "ai", "air", "airp" }) page.AutoAdd.Text = text;
        await Ui.WaitUntil(() => page.Names().SequenceEqual(["Heat", "Airplane"]) && Stored().Length == 2);

        Assert.Equal("""filter:1:{"text":"airp"}""", Stored()[^1]);
        Assert.Equal("airp", page.AutoAdd.Text);
    }

    [AvaloniaFact]
    public async Task APickIsStoredInTheCollectionItWasMadeIn_WhenAnotherIsOpenedMeanwhile()
    {
        Seed();
        _world.AddCollection(2, "Other");
        var page = await _world.Collections();
        page.OpenCollection(1);

        page.AutoAdd.Text = "big";
        page.CloseCollection();
        page.OpenCollection(2);
        await Ui.WaitUntil(() => Stored().Length == 1);

        Assert.Equal(["""filter:1:{"text":"big"}"""], Stored());
        Assert.Equal(("", (string?)null), (page.AutoAdd.Text, page.AutoAddLine));
        page.CloseCollection();
        page.OpenCollection(1);
        Assert.Equal("big", page.AutoAdd.Text);
    }

    [AvaloniaFact]
    public async Task APickThatIsNotStored_IsTakenBack()
    {
        var page = await Opened(new TitleFilter(Genre: "Comedy"));
        Library.EditFailure = new NotSupportedException("Update ReelCabin on the owner's PC.");

        page.AutoAdd.Seen = WatchState.Watched;
        await Ui.WaitUntil(() => _world.Messages.Count > 0 && page.AutoAdd.Seen is null);

        Assert.Equal("Comedy", page.AutoAddLine);
        Assert.Equal(4, page.Items.Count);
    }

    [AvaloniaFact]
    public async Task ANameHalfTyped_StoresNothing()
    {
        var page = await Opened();

        page.AutoAdd.Actor = "Leslie";
        Ui.Flush();
        await page.RefreshAsync();
        Assert.Empty(Stored());
        Assert.Equal("Leslie", page.AutoAdd.Actor); // the refresh leaves what is being typed

        page.AutoAdd.Actor = "leslie nielsen";
        await Ui.WaitUntil(() => page.Items.Count == 2);
        Assert.Equal(["Heat", "Airplane"], page.Names());
    }

    [AvaloniaFact]
    public async Task WhatNoTitleHasAnyMore_IsStillAskedFor()
    {
        var filter = new TitleFilter(
            Kind: TitleKind.Movie, Genre: "Western", Actor: "John Wayne", Director: "John Ford", Decade: 1950, MinRating: 7, Runtime: RuntimeBand.UpTo120,
            Language: "uk", Seen: WatchState.Unwatched)
        {
            Tags = [new TitleTag(TitleFields.Keywords, "duel")],
            Votes = new VoteRange(1000, null, RatingSource.Tmdb),
        };
        var page = await Opened(filter);
        await page.RefreshAsync();

        Assert.Equal(filter.ToJson(), page.AutoAdd.Full.ToJson());
        Assert.Equal(
            "Movies · Western · John Wayne · John Ford · 1950s · ★ 7+ · Up to 120 min · Ukrainian · Unwatched · 1,000+ votes · duel", page.AutoAddLine);
        Assert.Empty(Stored());

        page.AutoAdd.Seen = null;
        await Ui.WaitUntil(() => Stored().Length == 1);
        Assert.Equal($"filter:1:{(filter with { Seen = null }).ToJson()}", Stored()[0]);
    }

    [AvaloniaFact]
    public async Task ATitleTakenOut_StaysOut_AndUndoPutsItBack()
    {
        var page = await Opened(new TitleFilter(Genre: "Comedy"));
        Assert.Equal(["Heat", "Airplane", "Big", "Cheers"], page.Names());

        await page.Card("Big").Menu!().Choose(CollectionsViewModel.RemoveEntry);
        Assert.Equal(["Heat", "Airplane", "Cheers"], page.Names());
        Assert.Equal("Big removed from Funny", _world.Menu.Notice.Text);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Contains("Big", page.Names());
    }

    [AvaloniaFact]
    public async Task AFilterNothingMatches_LeavesAnEmptyCollectionThatSaysSo()
    {
        Seed();
        _world.AddCollection(2, "Later");
        var page = await _world.Collections();
        page.OpenCollection(2);
        page.AutoAdd.Text = "zzz";
        Assert.Equal(("Nothing matches", ""), (page.EmptyTitle, page.EmptyHint));
        await Ui.WaitUntil(() => Stored().Length == 1);
        Assert.True(page.ShowEmpty);
    }

    // ---- The panel ----

    [AvaloniaFact]
    public async Task TheAutoAddPanel_HasTheTitleAsARow_AndNoBoxBesideTheButton()
    {
        var page = await Opened(new TitleFilter(Text: "air", Kind: TitleKind.Movie));
        var view = new CollectionsView { DataContext = page };
        var window = new Window { Content = view, Width = 1100, Height = 800 };
        window.Show();
        try
        {
            Ui.Flush();
            var bar = view.GetVisualDescendants().OfType<FilterBar>().Single();
            Assert.True(bar.IsEffectivelyVisible);
            Assert.False(bar.FindControl<TextBox>("FilterBox")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<TextBlock>("AutoAddLine")!.IsEffectivelyVisible);

            var panel = Open(bar);
            Assert.Equal("air", panel.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "TitleRow" && b.IsEffectivelyVisible).Text);
            Assert.False(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveButton").IsEffectivelyVisible);

            Assert.Empty(Overflow.In(panel));
            Frames.Save(TopLevel.GetTopLevel(panel)!, "auto-add-panel");
            bar.FindControl<Button>("FiltersButton")!.Flyout!.Hide();
            Ui.Flush();
            Frames.Save(window, "auto-add-collection");

            page.StartAdding();
            Ui.Flush();
            Assert.False(bar.IsEffectivelyVisible);
            Assert.False(view.FindControl<TextBlock>("AutoAddLine")!.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(75)]
    [InlineData(100)]
    [InlineData(200)]
    public async Task SaveAsCollection_ClosesThePanel_AndItsRowFits(int uiSize)
    {
        Seed();
        await _world.Menu.RefreshCollectionsAsync();
        var grid = new TitleGridViewModel(
            TitleKind.Movie, Library, _world.Hub, Posters.None(), _world.Actions with { Browse = (_, _) => { } }, menu: _world.Menu);
        await grid.RefreshAsync();
        grid.FilterText = "air";
        _world.NameAnswer = "Air";
        var bar = new FilterBar { DataContext = grid.Filter };
        var window = new Window { Content = bar, Width = 1800, Height = 1600 };
        UiSizes.For(new AppSettings { UiSizePercent = uiSize }, 1800, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            Ui.Flush();
            var panel = Open(bar);
            var save = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveButton");
            var clear = panel.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Clear"));
            Assert.True(save.IsEffectivelyEnabled);
            Assert.True(save.Bounds.Right <= clear.Bounds.X);
            Assert.Empty(Overflow.In(panel));
            Frames.Save(TopLevel.GetTopLevel(panel)!, $"save-as-collection-{uiSize}");

            var popup = TopLevel.GetTopLevel(save)!;
            var middle = save.TranslatePoint(new Point(save.Bounds.Width / 2, save.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(middle, MouseButton.Left);
            popup.MouseUp(middle, MouseButton.Left);
            await Ui.WaitUntil(() => _world.Menu.Notice.IsOpen);

            Assert.False(bar.FindControl<Button>("FiltersButton")!.Flyout!.IsOpen);
            Assert.Equal("1 title added to Air", _world.Menu.Notice.Text);
        }
        finally
        {
            window.Close();
        }
    }

    private static Control Open(FilterBar bar)
    {
        var button = bar.FindControl<Button>("FiltersButton")!;
        button.Flyout!.ShowAt(button);
        Ui.Flush();
        return bar.FindControl<StackPanel>("Panel")!;
    }
}
