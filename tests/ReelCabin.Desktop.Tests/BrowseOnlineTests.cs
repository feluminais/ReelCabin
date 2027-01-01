using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>A results page asks TMDB with its filters, and the library's filters go on online.</summary>
public sealed class BrowseOnlineTests
{
    private static readonly TitleFacts Heist = new(["Crime"], [], []) { Keywords = ["heist"], AgeRating = "R" };

    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public BrowseOnlineTests()
    {
        _t = new Titles(_library, _hub);
        _library.TitleCards.Add(FakeLibrary.Card(1, "Heat") with { TmdbId = 949, Facts = Heist, Year = 1995 });
        _library.TitleCards.Add(FakeLibrary.Card(2, "Coco") with { TmdbId = 354912, Facts = new TitleFacts(["Family"], [], []), Year = 2017 });
    }

    private static SearchCandidate Hit(int id, string name, double popularity = 1, int year = 2000) =>
        new(id, TitleKind.Movie, name, null, year, popularity, 7, null, null);

    private async Task<BrowseViewModel> Open(BrowseTarget target, FilterPicks? picks = null)
    {
        var page = new BrowseViewModel(target, _t.Services(), null, _ => { }, (_, _) => { }, () => { });
        if (picks is not null) page.Filters = page.Filters with { Panel = picks };
        await page.RefreshAsync();
        await page.DiscoveryTask;
        return page;
    }

    private static IEnumerable<string> Online(BrowseViewModel page) => page.MoreItems.Select(i => i.Name);

    private void Answer(params SearchCandidate[] found) => _t.Search.Discoveries = found;

    [AvaloniaFact]
    public async Task AKeywordsPage_ListsTheOnlineTitlesToo_TheMostPopularFirst()
    {
        Answer(Hit(1, "Less", 2), Hit(2, "More", 9), Hit(949, "Heat"));

        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Keyword, "heist", 1)));

        Assert.Equal(["Heat"], page.Items.Select(i => i.Name));
        Assert.Equal(["More", "Less"], Online(page));
        Assert.Equal([new TitleTag(TitleFields.Keywords, "heist")], _t.Search.Discovered.Single().Filter.Tags);
    }

    [AvaloniaFact]
    public async Task AnAnswerWithSomeMissing_IsShown_AndAskedForAgainOnceAMinuteAtMost()
    {
        var missing = new MetadataProblem(UnavailableReason.ServerError, ApiService.Tmdb);
        _t.Search.OnDiscover = _ => Task.FromResult(new OnlineAnswer<IReadOnlyList<SearchCandidate>>([Hit(1, "First page")], missing));
        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Keyword, "heist", 1)));
        Assert.Equal(["First page"], Online(page));
        Assert.Equal("TMDB isn't answering. Try again later.", page.Note);

        _t.Clock.Advance(TimeSpan.FromSeconds(40));
        await Reopen(page);
        Assert.Single(_t.Search.Discovered);
        Assert.Equal("TMDB isn't answering. Try again later.", page.Note);

        _t.Search.OnDiscover = null;
        Answer(Hit(1, "First page", 2), Hit(2, "Second page"));
        _t.Clock.Advance(TimeSpan.FromSeconds(40));
        await Reopen(page);
        Assert.Equal(["First page", "Second page"], Online(page));
        Assert.Null(page.Note);
    }

    private static async Task Reopen(BrowseViewModel page)
    {
        await page.RefreshAsync();
        await page.DiscoveryTask;
    }

    [AvaloniaFact]
    public async Task ASeriesPage_AsksNothing_AndSaysNothing()
    {
        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Collection, "Heat Collection", 1)));

        Assert.Empty(_t.Search.Discovered);
        Assert.Null(page.Note);
    }

    [AvaloniaFact]
    public async Task APick_AsksAgainWithBoth_AndShowsOnlyWhatTmdbConfirms()
    {
        Answer(Hit(1, "Any crime"));
        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Genre, "Crime", 1)));
        Answer(Hit(2, "A heist"));
        var keyword = page.Filter.MoreFilters.Single(f => f.Field == TitleFields.Keywords);

        keyword.Text = "heist";
        Assert.Empty(Online(page)); // nobody has said yet that the first one is about a heist
        Assert.Equal(BrowseViewModel.LoadingNote, page.Note);
        await page.DiscoveryTask;

        Assert.Equal(["A heist"], Online(page));
        Assert.Equal(["Heat"], page.Items.Select(i => i.Name));
        Assert.Null(page.Note);
        var asked = _t.Search.Discovered[^1].Filter;
        Assert.Equal(("Crime", new TitleTag(TitleFields.Keywords, "heist")), (asked.Genre, asked.Tags.Single()));

        page.Filter.Text = "zzz"; // typed text narrows what is there
        page.Filter.Text = "";
        page.Filter.Seen = WatchState.Unwatched;
        page.Filter.Seen = null;
        await page.DiscoveryTask;
        Assert.Equal(2, _t.Search.Discovered.Count);
    }

    [AvaloniaFact]
    public async Task AYear_FiltersWhatIsThereAtOnce_AndAsksForMore()
    {
        Answer(Hit(1, "Old", year: 1994), Hit(2, "New", year: 2020));
        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Genre, "Crime", 1)));
        Answer(Hit(1, "Old", year: 1994), Hit(3, "Also old", year: 1991));

        page.Filter.SelectedDecade = page.Filter.Decades.Single(d => Equals(d.Value, 1990));
        Assert.Equal(["Old"], Online(page));
        await page.DiscoveryTask;

        Assert.Equal(["Old", "Also old"], Online(page));
    }

    [AvaloniaFact]
    public async Task TheOrder_IsTmdbsToo()
    {
        Answer(Hit(1, "Popular", 9));
        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Genre, "Crime", 1)));
        Assert.Equal(["Most popular", "Newest first", "Oldest first", "Highest rated"], page.SortLabels);
        Answer(Hit(2, "Newest", year: 2026), Hit(3, "Newer", year: 2025));

        page.SortIndex = 1;
        await page.DiscoveryTask;

        Assert.Equal(DiscoverOrder.Newest, _t.Search.Discovered[^1].Order);
        Assert.Equal(["Newest", "Newer"], Online(page));
    }

    [AvaloniaFact]
    public async Task APersonsPage_AsksOnlyForWhatTheCreditsDontSay()
    {
        _t.Search.Credits = new PersonCredits([Hit(1, "Heist film"), Hit(2, "Romance"), Hit(949, "Heat")], []);
        var page = await Open(BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 1, 5)));
        await page.CreditsTask;
        page.Filter.MinimumVotesText = null;
        Assert.Empty(_t.Search.Discovered);
        Assert.Equal(["Newest first", "Oldest first", "Highest rated"], page.SortLabels);
        Answer(Hit(1, "Heist film"));

        page.Filter.MoreFilters.Single(f => f.Field == TitleFields.Keywords).Text = "heist";
        await page.DiscoveryTask;

        Assert.Equal((5, true), (_t.Search.Discovered.Single().PersonId, _t.Search.Discovered.Single().Acting));
        Assert.Equal(["Heist film"], Online(page));
        Assert.Equal(["Heat"], page.Items.Select(i => i.Name));
    }

    [AvaloniaFact]
    public async Task WithoutAKey_ThePageSaysWhichOneIsNeeded()
    {
        _t.Search.Problem = new MetadataProblem(UnavailableReason.NoKey, ApiService.Tmdb);

        var page = await Open(BrowseTarget.Online(TitleKind.Movie));

        Assert.Equal("Add a TMDB key in Settings", page.Note);
    }

    [AvaloniaFact]
    public async Task FindOnline_OpensTheOnlineTitles_WithTheSamePicks()
    {
        (BrowseTarget Target, FilterPicks Picks)? opened = null;
        var grid = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(),
            new PageActions(_ => { }, _ => { }, _ => { }, Browse: (target, picks) => opened = (target, picks)));
        await grid.RefreshAsync();
        grid.Filter.SelectedGenre = grid.Filter.Genres.Single(g => Equals(g.Value, "Crime"));
        grid.Filter.Seen = WatchState.Watched;

        grid.Filter.OpenOnlineCommand.Execute(null);

        Answer(Hit(7, "Online crime"), Hit(949, "Heat"));
        var page = await Open(opened!.Value.Target, opened.Value.Picks);
        Assert.Equal(("Movies online", false), (page.Title, page.IsItemsExpanded));
        Assert.Equal(["Online crime"], Online(page));
        Assert.Equal(["Heat"], page.Items.Select(i => i.Name));
        Assert.Equal((TitleKind.Movie, "Crime"), (_t.Search.Discovered.Single().Filter.Kind, _t.Search.Discovered.Single().Filter.Genre));
        Assert.False(page.Filter.CanFindOnline);
        Assert.Equal(1, page.Filter.ActiveCount);

        var window = new Window { Content = new CardPageView { DataContext = page }, Width = 1000, Height = 720 };
        window.Show();
        Ui.Flush();
        Frames.Save(window, "browse-online");
        window.Close();
    }

    [AvaloniaFact]
    public async Task FindOnline_ClosesThePanel()
    {
        var grid = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(),
            new PageActions(_ => { }, _ => { }, _ => { }, Browse: (_, _) => { }));
        await grid.RefreshAsync();
        var bar = new FilterBar { DataContext = grid.Filter };
        var window = new Window { Content = bar, Width = 1000, Height = 900 };
        window.Show();
        var button = bar.FindControl<Button>("FiltersButton")!;
        button.Flyout!.ShowAt(button);
        Ui.Flush();
        var panel = bar.FindControl<StackPanel>("Panel")!;
        Frames.Save(TopLevel.GetTopLevel(panel)!, "filters-find-online");

        panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FindOnlineButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Flush();

        Assert.False(button.Flyout.IsOpen);
        window.Close();
    }
}
