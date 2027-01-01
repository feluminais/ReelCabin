using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class WatchlistViewModelTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeWatchlist _watchlist = new();
    private readonly FakeSearch _search = new();
    private readonly List<int> _opened = [];
    private readonly List<(int TmdbId, TitleKind Kind)> _online = [];

    private WatchlistViewModel Watchlist() =>
        new(_watchlist, _hub, Posters.None(), _opened.Add, (id, kind) => _online.Add((id, kind)));

    private BrowseViewModel Browse(BrowseTarget target) =>
        new(target, Services(), null, _opened.Add, (id, kind) => _online.Add((id, kind)), () => { });

    private TitleServices Services() => new(
        _library, _search, _hub, Posters.None(), new PlaybackLauncher(new FakePlayback(), _hub, _ => Task.FromResult<bool?>(false)),
        () => null, _ => Task.FromResult(false), _ => Task.FromResult(false), () => Task.CompletedTask)
    {
        Watchlist = _watchlist,
    };

    [AvaloniaFact]
    public async Task Watchlist_MarksDownloadedTitles_AndOpensTheRightPage()
    {
        _watchlist.Listed.Add(FakeWatchlist.Entry(1, "Here", libraryId: 7));
        _watchlist.Listed.Add(FakeWatchlist.Entry(2, "Away", TitleKind.Show));
        var page = Watchlist();

        await page.RefreshAsync();
        foreach (var card in page.Items) card.OpenCommand.Execute(null);

        Assert.Equal(["Downloaded · 2000 · Movie", "2000 · Show"], page.Items.Cast<PosterCardViewModel>().Select(i => i.Subtitle));
        Assert.Equal([7], _opened);
        Assert.Equal([(2, TitleKind.Show)], _online);
    }

    [AvaloniaFact]
    public async Task Watchlist_FiltersAtOnce_AndSaysWhenNothingMatches()
    {
        _watchlist.Listed.Add(FakeWatchlist.Entry(1, "Heat", genres: "Crime"));
        _watchlist.Listed.Add(FakeWatchlist.Entry(2, "Coco", genres: "Animation"));
        var page = Watchlist();
        await page.RefreshAsync();
        Assert.Equal(["Any", "Animation", "Crime"], page.Filter.Genres.Select(g => g.Label));

        page.Filter.SelectedGenre = page.Filter.Genres[2];

        Assert.Equal(["Heat"], page.Items.Select(i => i.Name));
        Assert.Equal("Filters (1)", page.Filter.ButtonText);

        page.Filter.Text = "co";
        Assert.True(page.ShowEmpty);
        Assert.Equal("Nothing matches", page.EmptyTitle);

        page.Filter.ClearCommand.Execute(null);
        Assert.Equal(["Coco"], page.Items.Select(i => i.Name));
    }

    [AvaloniaFact]
    public async Task Watchlist_KeepsAPickedFilter_WhenTheOptionsChange()
    {
        _watchlist.Listed.Add(FakeWatchlist.Entry(1, "Heat", genres: "Crime"));
        _watchlist.Listed.Add(FakeWatchlist.Entry(2, "Coco", genres: "Animation"));
        var page = Watchlist();
        await page.RefreshAsync();
        page.Filter.SelectedGenre = page.Filter.Genres.Single(g => g.Label == "Crime");

        _watchlist.Remove(1, TitleKind.Movie);
        await page.RefreshAsync();

        Assert.Equal("Crime", page.Filter.Current.Genre);
        Assert.Empty(page.Items);
    }

    [AvaloniaFact]
    public async Task Watchlist_RemovesFromTheCardMenu()
    {
        _watchlist.Listed.Add(FakeWatchlist.Entry(1, "Heat"));
        var page = Watchlist();
        await page.RefreshAsync();

        var remove = page.Items[0].MenuEntries().Single(e => e.Header == WatchlistViewModel.RemoveEntry);
        await remove.Run!();

        Assert.Empty(_watchlist.Entries());
    }

    [AvaloniaFact]
    public async Task RemovingFromSaved_CanBeUndone_ForEveryTitleTaken()
    {
        _watchlist.Listed.Add(FakeWatchlist.Entry(1, "Heat"));
        _watchlist.Listed.Add(FakeWatchlist.Entry(2, "Coco"));
        var before = _watchlist.Entries();
        var services = Services();
        var page = new WatchlistViewModel(_watchlist, _hub, Posters.None(), _opened.Add, (_, _) => { }, menu: new CardMenu(services, () => { }));
        await page.RefreshAsync();
        foreach (var card in page.Items.OfType<PosterCardViewModel>().ToList()) page.Selection.Toggle(card);

        await page.Items[0].MenuEntries().Single(e => e.Header == WatchlistViewModel.RemoveEntry).Run!();
        Assert.Empty(_watchlist.Entries());
        Assert.Equal("2 titles removed from Saved", services.Notice.Text);

        await services.Notice.UndoCommand.ExecuteAsync(null);

        Assert.Equal(before.Select(e => (e.TmdbId, e.Added)), _watchlist.Entries().OrderBy(e => e.TmdbId).Select(e => (e.TmdbId, e.Added)));
    }

    [AvaloniaFact]
    public async Task Browse_APerson_ListsTheLibraryApart_ThenTheWatchlist_ThenTmdb_WithoutRepeats()
    {
        var facts = new TitleFacts([], [new PersonRef(5, "Ann")], []);
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { Facts = facts, TmdbId = 100 });
        _library.TitleCards.Add(FakeLibrary.Card(2, "Billed late") with { TmdbId = 150 }); // past the first-billed names
        _library.Recent.AddRange(_library.TitleCards);
        _watchlist.Listed.Add(FakeWatchlist.Entry(200, "Saved") with { Facts = facts });
        _search.Credits = new PersonCredits(
            [Candidate(100, "Owned"), Candidate(150, "Billed late"), Candidate(200, "Saved"), Candidate(300, "Other")], []);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 2, 5)));

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.Equal(["Billed late", "Owned"], page.Items.Select(i => i.Name).Order());
        Assert.Equal(["Saved"], page.WatchlistItems.Select(i => i.Name));
        Assert.Equal(["Other"], page.MoreItems.Select(i => i.Name));
        Assert.True(page.ShowItemsHeader);
        Assert.Equal((BrowseViewModel.LibraryHeader, BrowseViewModel.OthersHeader), (page.ItemsHeader, page.MoreHeader));
        Assert.Equal("2000 · Movie", ((PosterCardViewModel)page.WatchlistItems[0]).Subtitle);
        Assert.Null(page.Note);

        var view = new CardPageView { DataContext = page };
        var window = new Window { Content = view, Width = 1200, Height = 1500 };
        window.Show();
        try
        {
            Ui.Flush();
            SaveBrowseFrame(window, "actor");
            var saved = view.FindControl<Button>("WatchlistToggle")!;
            double Top(string name) => view.FindControl<Button>(name)!.TranslatePoint(default, window)!.Value.Y;
            Assert.True(saved.IsEffectivelyVisible);
            Assert.True(Top("ItemsToggle") < Top("WatchlistToggle"));
            Assert.True(Top("WatchlistToggle") < Top("MoreToggle"));
            Click(window, saved.TranslatePoint(new Point(16, saved.Bounds.Height / 2), window)!.Value);
            Assert.False(view.FindControl<ItemsRepeater>("WatchlistCards")!.IsEffectivelyVisible);
            Assert.True(page.IsItemsExpanded && page.IsMoreExpanded);
            page.Filter.Text = "Saved";
            Assert.False(page.ShowEmpty);
            Assert.True(page.ShowWatchlistHeader);
            Assert.False(page.ShowItemsHeader || page.ShowMoreHeader);
            Assert.False(page.IsWatchlistExpanded);
            page.Filter.Text = "Other";
            Assert.False(saved.IsEffectivelyVisible);
            Assert.False(page.ShowOnlineDivider);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Browse_APerson_MarksVoiceParts_AndOnTheirWholePage_WhatTheyDirected()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "The Simpsons", TitleKind.Show) with { TmdbId = 456 });
        _library.Recent.AddRange(_library.TitleCards);
        _search.Credits = new PersonCredits(
            [Candidate(456, "The Simpsons", TitleKind.Show) with { Role = "Homer Simpson (voice)" }, Candidate(300, "Nobody") with { Role = "Hutch" }],
            [Candidate(400, "Directed") with { Role = "Director" }]);
        var page = Browse(BrowseTarget.Of(new PersonCandidate(5, "Dan", "Acting")));

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.EndsWith("Voice-over", ((PosterCardViewModel)page.Items.Single()).Subtitle);
        Assert.Equal(["2000 · Movie", "2000 · Movie · Director"],
            page.MoreItems.Cast<PosterCardViewModel>().Select(c => c.Subtitle));
    }

    [AvaloniaFact]
    public async Task Browse_ActorSortsEachSection_AndPlacesUnknownValuesLast()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Newer") with { TmdbId = 101, Year = 2020, Rating = 7 });
        _library.TitleCards.Add(FakeLibrary.Card(2, "Higher") with { TmdbId = 102, Year = 1990, Rating = 9 });
        _library.Recent.AddRange(_library.TitleCards);
        _watchlist.Listed.Add(FakeWatchlist.Entry(201, "Saved") with { Year = 2015, Rating = 6 });
        _search.Credits = new PersonCredits(
            [Candidate(101, "Newer"), Candidate(102, "Higher"), Candidate(201, "Saved"),
             Candidate(202, "Unknown") with { Year = null }, Candidate(203, "Classic") with { Year = 1980, Rating = 8 },
             Candidate(204, "Top rated") with { Year = 2005, Rating = 9 }], []);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 2, 5)));

        await page.RefreshAsync();
        await page.CreditsTask;
        Assert.Equal(["Newer", "Higher"], page.Items.Select(c => c.Name));
        Assert.Equal("Saved", Assert.Single(page.WatchlistItems).Name);
        Assert.Equal(["Top rated", "Classic", "Unknown"], page.MoreItems.Select(c => c.Name));

        var view = new CardPageView { DataContext = page };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            var sort = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Classes.Contains("sort"));
            sort.SetCurrentValue(ComboBox.SelectedIndexProperty, 1);
            Assert.Equal(["Higher", "Newer"], page.Items.Select(c => c.Name));
            Assert.Equal(["Classic", "Top rated", "Unknown"], page.MoreItems.Select(c => c.Name));

            sort.SetCurrentValue(ComboBox.SelectedIndexProperty, 2);
            Ui.Flush();
            Assert.Equal(["Higher", "Newer"], page.Items.Select(c => c.Name));
            Assert.Equal(["Top rated", "Classic", "Unknown"], page.MoreItems.Select(c => c.Name));
            Assert.Equal("Highest rated", sort.SelectionBoxItem);
            Assert.Contains(sort.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Highest rated" && t.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Browse_CreditsAndDiscovery_ShowTheSeriesTotalAndRating()
    {
        var hit = Candidate(300, "Sherlock", TitleKind.Show) with { Episodes = 2, ShowEpisodes = 12, Rating = 8.5, VoteCount = 200 };
        _search.Discoveries = [hit];
        _search.Credits = new PersonCredits([hit], []);
        foreach (var target in new[] { BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 1, 5)),
                     BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 1)) })
        {
            var page = Browse(target);
            await page.RefreshAsync();
            await page.CreditsTask;
            await page.DiscoveryTask;
            var card = Assert.IsType<PosterCardViewModel>(Assert.Single(page.MoreItems));
            Assert.Contains("12 episodes", card.TileSubtitleWithEpisodeCount);
            Assert.Equal(8.5, Assert.Single(card.Ratings).Value);
            var view = new PosterCard { DataContext = card };
            var window = new Window { Width = 380, Height = 420, Content = view };
            window.Resources["ShowSeriesEpisodeCounts"] = true;
            window.Show();
            try
            {
                Ui.Flush();
                SaveBrowseFrame(window, "search-card");
                Assert.True(Assert.Single(view.GetVisualDescendants().OfType<ReelCabin.Desktop.Controls.RatingLine>()).IsEffectivelyVisible);
                Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(),
                    b => b.IsEffectivelyVisible && b.Text?.Contains("12 episodes", StringComparison.Ordinal) == true);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task Browse_MinimumVotesLetsYouChooseProvider_WhenBothHaveVotes()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { TmdbId = 101, Rating = 7, ImdbVotes = 500 });
        _watchlist.Listed.Add(FakeWatchlist.Entry(201, "Saved") with { Rating = 8 });
        _search.Credits = new PersonCredits(
            [Candidate(101, "Owned") with { Rating = 7, VoteCount = 100 },
             Candidate(201, "Saved") with { Rating = 8, VoteCount = 50 },
             Candidate(301, "Ten from two votes") with { Rating = 10, VoteCount = 2 },
             Candidate(302, "Broadly rated") with { Rating = 8, VoteCount = 500 },
             Candidate(303, "High TMDB low IMDb") with
             {
                 Rating = 10, RatingFrom = ReelCabin.Core.Settings.RatingSource.Imdb, ImdbVotes = 5, VoteCount = 900,
             }], []);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 1, 5)));

        await page.RefreshAsync();
        await page.CreditsTask;
        page.SortIndex = 2;
        Assert.Equal("20", page.Filter.MinimumVotesText); // a few votes say nothing, so those titles start hidden
        Assert.DoesNotContain(page.MoreItems, c => c.Name == "Ten from two votes");
        Assert.True(page.Filter.ShowVoteSourcePicker);
        Assert.Equal("Votes", page.Filter.VoteFilterLabel);
        Assert.Equal(1, page.Filter.VoteSourceIndex); // LeadRating defaults to TMDB

        var view = new CardPageView { DataContext = page };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            var panel = OpenFilters(view);
            var from = panel.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "VotesFrom");
            var to = panel.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "VotesTo");
            var picker = panel.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "VoteSourcePicker");
            Assert.True(picker.IsEffectivelyVisible);

            from.SetCurrentValue(TextBox.TextProperty, "100");
            to.SetCurrentValue(TextBox.TextProperty, "500");
            Assert.Equal(["Owned"], page.Items.Select(c => c.Name));
            Assert.Equal(["Broadly rated"], page.MoreItems.Select(c => c.Name));
            to.SetCurrentValue(TextBox.TextProperty, "99");
            Assert.NotNull(page.Filter.VoteError);
            from.SetCurrentValue(TextBox.TextProperty, "");
            Assert.Null(page.Filter.VoteError);
            Assert.Equal(["Ten from two votes"], page.MoreItems.Select(c => c.Name));
            from.SetCurrentValue(TextBox.TextProperty, "100");
            to.SetCurrentValue(TextBox.TextProperty, "");
            Assert.Equal(["Owned"], page.Items.Select(c => c.Name));
            Assert.Equal(["High TMDB low IMDb", "Broadly rated"], page.MoreItems.Select(c => c.Name));

            // Switch to IMDb: Owned has 500 IMDb votes, and High TMDB low IMDb with 5 is excluded. Broadly rated has no
            // IMDb count, so its 500 TMDB votes decide.
            picker.SetCurrentValue(ComboBox.SelectedIndexProperty, 0);
            Assert.Equal(["Owned"], page.Items.Select(c => c.Name));
            Assert.Equal(["Broadly rated"], page.MoreItems.Select(c => c.Name));
            Assert.False(page.ShowWatchlistHeader);

            Assert.Equal(1, page.Filter.ActiveCount);
            page.Filter.ClearCommand.Execute(null);
            Assert.True(string.IsNullOrEmpty(from.Text));
            Assert.True(string.IsNullOrEmpty(to.Text));
            Assert.False(page.Filter.HasActive);
            Assert.Equal("Saved", Assert.Single(page.WatchlistItems).Name);
            Assert.Equal(3, page.MoreItems.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Browse_MinimumVotesNamesTheSoleProvider_AndHidesPicker_WhenOnlyOneHasVotes()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { TmdbId = 101, Rating = 7 });
        _search.Credits = new PersonCredits([Candidate(101, "Owned") with { Rating = 7, VoteCount = 150 }], []);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 1, 5)));

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.True(page.Filter.ShowVoteFilter);
        Assert.False(page.Filter.ShowVoteSourcePicker);
        Assert.Equal("TMDB votes", page.Filter.VoteFilterLabel);
    }

    [AvaloniaFact]
    public async Task Browse_KeptRoleFilter_HidesNothingOnAPageWithoutRoles()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Made") with { TmdbId = 101 });
        _search.Credits = new PersonCredits([], [Candidate(101, "Made")]);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Director, "Ann", 1, 5)));
        page.Filters = page.Filters with { MainOnly = true };

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.False(page.Filter.ShowPartFilters);
        Assert.Equal(["Made"], page.Items.Select(c => c.Name));
    }

    [AvaloniaFact]
    public async Task Browse_KeptVoteSource_SurvivesAPageWithOnlyTheOtherSource()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { TmdbId = 101, Rating = 7 });
        _search.Credits = new PersonCredits([Candidate(101, "Owned") with { Rating = 7, VoteCount = 150 }], []);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Actor, "Ann", 1, 5)));
        page.Filters = page.Filters with { VoteSource = 0 };

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.Equal(1, page.Filter.VoteSourceIndex);
        Assert.Equal(0, page.Filters.VoteSource);
    }

    private static StackPanel OpenFilters(CardPageView view)
    {
        Assert.Empty(view.GetVisualDescendants().OfType<Slider>());
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<CheckBox>(),
            box => box.Content is "Main character" or "Secondary character" or "Voice-over" or "On camera");
        var bar = view.GetVisualDescendants().OfType<FilterBar>().Single();
        var button = bar.FindControl<Button>("FiltersButton")!;
        button.Flyout!.ShowAt(button);
        Ui.Flush();
        var panel = bar.FindControl<StackPanel>("Panel")!;
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<CheckBox>(), box => box.Content is "Voice-over" or "On camera");
        return panel;
    }

    [AvaloniaFact]
    public async Task Browse_CreditFiltersShareThePanel_AndClearTogether()
    {
        _watchlist.Listed.Add(FakeWatchlist.Entry(201, "Saved") with { Rating = 8, ImdbVotes = 200 });
        _search.Credits = new PersonCredits(
            [Candidate(201, "Saved") with { Role = "Bird (voice)", Billing = 0, VoteCount = 150 },
             Candidate(202, "Guest") with { Role = "Guest", Billing = 6, VoteCount = 10, Rating = 7 }], []);
        var page = Browse(BrowseTarget.Of(new PersonCandidate(5, "Ann", "Acting")));
        await page.RefreshAsync();
        await page.CreditsTask;
        var view = new CardPageView { DataContext = page };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            var panel = OpenFilters(view);
            var main = panel.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, "Main character"));
            main.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            Ui.Flush();
            SaveBrowseFrame(TopLevel.GetTopLevel(panel)!, "filters");
            Assert.Equal("Filters (2)", page.Filter.ButtonText);
            Assert.Equal("Saved", Assert.Single(page.WatchlistItems).Name);
            Assert.Empty(page.MoreItems);
            var clear = panel.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Clear"));
            Assert.True(clear.IsEffectivelyEnabled);
            clear.Command!.Execute(null);
            Assert.Equal("Filters", page.Filter.ButtonText);
            Assert.True(string.IsNullOrEmpty(page.Filter.MinimumVotesText));
            Assert.False(main.IsChecked);
            Assert.Equal("Guest", Assert.Single(page.MoreItems).Name);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Browse_ActorFiltersByTheSizeOfThePart_AndLeavesAnUnknownSizeOutOfBoth()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Lead") with { TmdbId = 101 });
        _library.Recent.AddRange(_library.TitleCards);
        _search.Credits = new PersonCredits(
            [Candidate(101, "Lead") with { Role = "Alice", Billing = 0 },
             Candidate(202, "Voiced lead") with { Role = "Wren (voice)", Billing = 1 },
             Candidate(203, "Guest", TitleKind.Show) with { Role = "Bird", Episodes = 1, ShowEpisodes = 60 },
             Candidate(204, "Unknown", TitleKind.Show) with { Role = "Fox", Episodes = 5 }], []);
        var page = Browse(BrowseTarget.Of(new PersonCandidate(5, "Ann", "Acting")));
        await page.RefreshAsync();
        await page.CreditsTask;
        Assert.True(page.Filter.ShowPartFilters);
        Assert.Equal(["Guest", "Unknown", "Voiced lead"], page.MoreItems.Select(c => c.Name).Order());

        var view = new CardPageView { DataContext = page };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            var panel = OpenFilters(view);
            CheckBox Box(string label) => panel.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, label) && c.IsEffectivelyVisible);
            var main = Box("Main character");
            var secondary = Box("Secondary character");

            main.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            Assert.Equal(["Lead"], page.Items.Select(c => c.Name));
            Assert.Equal(["Voiced lead"], page.MoreItems.Select(c => c.Name));

            secondary.SetCurrentValue(CheckBox.IsCheckedProperty, true); // either
            Assert.Equal(["Guest", "Voiced lead"], page.MoreItems.Select(c => c.Name).Order());

            main.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            Assert.Equal(["Guest"], page.MoreItems.Select(c => c.Name));
            Assert.Equal(1, page.Filter.ActiveCount);
            page.Filter.ClearCommand.Execute(null);
            Assert.False(page.Filter.HasActive);
            Assert.False(secondary.IsChecked);
            Assert.Equal(3, page.MoreItems.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Browse_AGenre_SplitsTheLibraryFromOnlineResults()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { Facts = new TitleFacts(["Drama"], [], []) });
        _watchlist.Listed.Add(FakeWatchlist.Entry(200, "Saved") with { Facts = new TitleFacts(["Drama"], [], []) });
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 2)));

        await page.RefreshAsync();

        Assert.Equal(["Owned"], page.Items.Select(i => i.Name));
        Assert.Equal(["Saved"], page.MoreItems.Select(i => i.Name));
        Assert.Equal((BrowseViewModel.LibraryHeader, BrowseViewModel.OthersHeader), (page.ItemsHeader, page.MoreHeader));
        Assert.True(page.ShowItemsHeader);
        Assert.True(page.ShowMoreHeader);
    }

    [AvaloniaFact]
    public async Task Browse_GenreSplitsLocalSavedAndOnlineWithoutDuplicates()
    {
        var facts = new TitleFacts(["Drama"], [], []);
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { Facts = facts, TmdbId = 100 });
        _watchlist.Listed.Add(FakeWatchlist.Entry(200, "Saved") with { Facts = facts });
        _search.Discoveries = [Candidate(100, "Owned"), Candidate(200, "Saved"), Candidate(300, "Other"), Candidate(300, "Other")];
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 2)));

        await page.RefreshAsync();
        await page.DiscoveryTask;

        Assert.Equal(["Owned"], page.Items.Select(i => i.Name));
        Assert.Equal(["Saved", "Other"], page.MoreItems.Select(i => i.Name));
        Assert.Null(page.Note);
    }

    [AvaloniaFact]
    public async Task Browse_FiltersBothGroups()
    {
        var facts = new TitleFacts(["Drama"], [], []);
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { Facts = facts, Year = 1995, TmdbId = 100 });
        _search.Discoveries = [Candidate(300, "Online") with { Year = 2015, Rating = 8 }];
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 1)));

        await page.RefreshAsync();
        await page.DiscoveryTask;

        var filter = Assert.IsType<FilterBarViewModel>(page.Filter);
        Assert.Contains(filter.Genres, choice => Equals(choice.Value, "Drama"));
        Assert.Contains(filter.Decades, choice => Equals(choice.Value, 2010));
        Assert.Equal(["Owned"], page.Items.Select(i => i.Name));
        Assert.Equal(["Online"], page.MoreItems.Select(i => i.Name));

        filter.Seen = WatchState.Unwatched;

        Assert.Equal(["Owned"], page.Items.Select(i => i.Name));
        Assert.Empty(page.MoreItems);

        filter.Seen = null;

        filter.SelectedGenre = filter.Genres.Single(choice => Equals(choice.Value, "Drama")); // the page's own genre again

        Assert.Equal(["Owned"], page.Items.Select(i => i.Name));
        Assert.Equal(["Online"], page.MoreItems.Select(i => i.Name));

        filter.ClearCommand.Execute(null);
        Assert.Equal(["Owned"], page.Items.Select(i => i.Name));
        Assert.Equal(["Online"], page.MoreItems.Select(i => i.Name));

        filter.SelectedDecade = filter.Decades.Single(choice => Equals(choice.Value, 2010));

        Assert.Empty(page.Items);
        Assert.Equal(["Online"], page.MoreItems.Select(i => i.Name));
    }

    [AvaloniaFact]
    public async Task Browse_SectionsCollapseIndependently_AndStayCollapsedAfterReloadAndFiltering()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { Facts = new TitleFacts(["Drama"], [], []) });
        _search.Discoveries = [Candidate(300, "Online")];
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 1)));
        await page.RefreshAsync();
        await page.DiscoveryTask;

        var view = new CardPageView { DataContext = page };
        var window = new Window { Content = view, Width = 900, Height = 720 };
        window.Show();
        try
        {
            Ui.Flush();
            var libraryToggle = view.FindControl<Button>("ItemsToggle")!;
            var onlineToggle = view.FindControl<Button>("MoreToggle")!;
            var libraryCards = view.FindControl<ItemsRepeater>("Cards")!;
            var onlineCards = view.FindControl<ItemsRepeater>("MoreCards")!;
            var libraryBounds = libraryToggle.Bounds;
            var libraryPoint = libraryToggle.TranslatePoint(
                new Point(libraryBounds.Width / 2, libraryBounds.Height / 2), window)!.Value;
            SaveBrowseFrame(window, "split");

            Click(window, libraryPoint);
            Assert.False(page.IsItemsExpanded);
            Assert.False(libraryCards.IsVisible);
            Assert.True(onlineCards.IsVisible);
            Assert.Equal(libraryBounds, libraryToggle.Bounds);

            Click(window, libraryPoint);
            Assert.True(page.IsItemsExpanded);
            Assert.True(libraryCards.IsVisible);
            Assert.Equal(libraryBounds, libraryToggle.Bounds);

            Click(window, libraryPoint);
            var currentOnlinePoint = onlineToggle.TranslatePoint(
                new Point(onlineToggle.Bounds.Width / 2, onlineToggle.Bounds.Height / 2), window)!.Value;
            Click(window, currentOnlinePoint);
            Assert.False(page.IsItemsExpanded);
            Assert.False(libraryCards.IsVisible);
            Assert.False(page.IsMoreExpanded);
            Assert.False(onlineCards.IsVisible);
            SaveBrowseFrame(window, "collapsed");

            page.Filter!.Text = "No match";
            await page.RefreshAsync();
            await page.DiscoveryTask;

            Assert.False(page.IsItemsExpanded);
            Assert.False(page.IsMoreExpanded);
            Assert.False(libraryCards.IsVisible);
            Assert.False(onlineCards.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Browse_OnlineMatchWithMissingLocalFactsOpensTheLocalTitle()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { TmdbId = 100, Facts = null });
        _search.Discoveries = [Candidate(100, "Owned")];
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 0)));

        await page.RefreshAsync();
        await page.DiscoveryTask;
        var card = Assert.IsType<PosterCardViewModel>(Assert.Single(page.Items));
        card.OpenCommand.Execute(null);

        Assert.Equal([1], _opened);
        Assert.Empty(_online);
    }

    [AvaloniaFact]
    public async Task Browse_OnlineFailureKeepsLocalResults()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Owned") with { Facts = new TitleFacts(["Drama"], [], []) });
        _search.Problem = new MetadataProblem(UnavailableReason.NoKey, ApiService.Tmdb);
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 1)));

        await page.RefreshAsync();
        await page.DiscoveryTask;

        Assert.Equal("Owned", Assert.Single(page.Items).Name);
        Assert.Equal("Add a TMDB key in Settings", page.Note);
    }

    [AvaloniaFact]
    public async Task Browse_ALibraryChange_KeepsTheOnlineCards_WithoutAskingTmdbAgain()
    {
        var calls = 0;
        _search.OnDiscover = _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new OnlineAnswer<IReadOnlyList<SearchCandidate>>([Candidate(300, "Online")]));
        };
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 0)));
        await page.RefreshAsync();
        await page.DiscoveryTask;
        var shown = new List<int>();
        page.MoreItems.CollectionChanged += (_, _) => shown.Add(page.MoreItems.Count);

        await page.RefreshAsync();
        await page.DiscoveryTask;

        Assert.Equal(1, calls);
        Assert.Equal("Online", Assert.Single(page.MoreItems).Name);
        Assert.DoesNotContain(0, shown);
        Assert.Null(page.Note);
    }

    [AvaloniaFact]
    public async Task Browse_RefreshDropsAnOlderDiscoveryAnswer()
    {
        var old = new TaskCompletionSource<OnlineAnswer<IReadOnlyList<SearchCandidate>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _search.OnDiscover = _ =>
        {
            if (Interlocked.Increment(ref calls) != 1)
                return Task.FromResult(new OnlineAnswer<IReadOnlyList<SearchCandidate>>([Candidate(2, "New")]));
            started.TrySetResult();
            return old.Task;
        };
        var page = Browse(BrowseTarget.Of(new Facet(FacetKind.Genre, "Drama", 0)));

        await page.RefreshAsync();
        var oldDiscovery = page.DiscoveryTask;
        await started.Task;
        await page.RefreshAsync();
        await page.DiscoveryTask;
        old.SetResult(new OnlineAnswer<IReadOnlyList<SearchCandidate>>([Candidate(1, "Old")]));
        await oldDiscovery;

        Assert.Equal("New", Assert.Single(page.MoreItems).Name);
    }

    [AvaloniaFact]
    public async Task Browse_SaysWhenTmdbCannotBeReached()
    {
        var page = Browse(BrowseTarget.Of(new PersonCandidate(5, "Ann", "Acting")));

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.Equal(BrowseViewModel.UnavailableNote, page.Note);
        Assert.False(page.ShowEmpty);
    }

    [AvaloniaTheory]
    [InlineData(UnavailableReason.RateLimited, "TMDB request limit reached. Try again later.")]
    [InlineData(UnavailableReason.KeyRejected, "TMDB rejected the key. Check it in Settings.")]
    [InlineData(UnavailableReason.NoKey, "Add a TMDB key in Settings")]
    [InlineData(UnavailableReason.ServerError, "TMDB isn't answering. Try again later.")]
    [InlineData(UnavailableReason.Refused, "TMDB refused the request")]
    public async Task Browse_SaysWhyTmdbGaveNoCredits(UnavailableReason reason, string note)
    {
        _search.Problem = new MetadataProblem(reason, ApiService.Tmdb);
        var page = Browse(BrowseTarget.Of(new PersonCandidate(5, "Ann", "Acting")));

        await page.RefreshAsync();
        await page.CreditsTask;

        Assert.Equal(note, page.Note);
    }

    private static SearchCandidate Candidate(int id, string name, TitleKind kind = TitleKind.Movie) =>
        new(id, kind, name, null, 2000, 1, null, null, null);

    private static void SaveBrowseFrame(TopLevel window, string name)
    {
        if (Environment.GetEnvironmentVariable("REELCABIN_BROWSE_SHOTS") is not { } folder) return;
        Directory.CreateDirectory(folder);
        window.UpdateLayout();
        using var frame = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
        frame.Save(Path.Combine(folder, $"browse-{name}.png"), PngBitmapEncoderOptions.Default);
    }

    private static void Click(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Ui.Flush();
    }
}
