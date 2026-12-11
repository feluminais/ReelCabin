using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class RatingSwitchesTests : IDisposable
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"reelcabin-ratings-{Guid.NewGuid():N}.json");
    private readonly SettingsStore _store;
    private readonly RatingSwitches _switches;

    public RatingSwitchesTests()
    {
        _store = new SettingsStore(_path);
        _store.Save(new AppSettings { TmdbKey = "t", OmdbKey = "o" });
        _switches = new RatingSwitches(_store);

        _library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Films"));
        _library.Continue.Add(FakeLibrary.Resume(1, "Better Call Saul") with { Rating = 9.0, RatingFrom = RatingSource.Imdb });
        _library.Recent.Add(Rated(2, "Heat"));
        _library.TitleCards.Add(Rated(2, "Heat"));
        _library.TitleCards.Add(Rated(3, "Arcane", TitleKind.Show));
    }

    public void Dispose() => File.Delete(_path);

    private static TitleCard Rated(int id, string name, TitleKind kind = TitleKind.Movie) =>
        FakeLibrary.Card(id, name, kind) with { Rating = 8.0, RatingFrom = RatingSource.Tmdb };

    private static PageActions Actions => new(_ => { }, _ => { }, _ => { });

    private void Switch(Func<RatingVisibility, RatingVisibility> change) => _store.Update(s => s with { Ratings = change(s.Ratings) });

    private HomeViewModel Home() => new(_library, _hub, Posters.None(), Actions, () => { }, () => { }, ratings: _switches);

    private static double? RatingOf(IEnumerable<PosterItemViewModel> items) =>
        Assert.Single(items.OfType<PosterCardViewModel>()).Ratings.Select(r => (double?)r.Value).FirstOrDefault();

    private static (double, RatingSource?)[] RatingsOf(PosterCardViewModel card) => card.Ratings.Select(r => (r.Value, r.Icon)).ToArray();

    [AvaloniaFact]
    public async Task Home_ContinueWatchingAndRecentlyAdded_FollowTheirOwnSwitches()
    {
        var home = Home();
        await home.RefreshAsync();
        Assert.Equal(9.0, RatingOf(home.ContinueWatching));
        Assert.Equal(RatingSource.Imdb, home.ContinueWatching[0].Ratings[0].Icon);
        Assert.Equal(8.0, RatingOf(home.RecentlyAdded));

        Switch(r => r with { ContinueWatching = false });
        await home.RefreshAsync();
        Assert.Null(RatingOf(home.ContinueWatching));
        Assert.Equal(8.0, RatingOf(home.RecentlyAdded));

        Switch(r => r with { ContinueWatching = true, RecentlyAdded = false });
        await home.RefreshAsync();
        Assert.Equal(9.0, RatingOf(home.ContinueWatching)); // the card hidden a moment ago is rebuilt
        Assert.Null(RatingOf(home.RecentlyAdded));
    }

    [AvaloniaTheory]
    [InlineData(ListKind.ContinueWatching)]
    [InlineData(ListKind.RecentlyAdded)]
    public async Task AFullList_FollowsTheSwitchOfItsHomeRow(ListKind kind)
    {
        var list = new ListViewModel(kind, _library, _hub, Posters.None(), Actions, ratings: _switches);
        await list.RefreshAsync();
        Assert.NotNull(RatingOf(list.Items));

        Switch(r => kind == ListKind.ContinueWatching ? r with { ContinueWatching = false } : r with { RecentlyAdded = false });
        await list.RefreshAsync();

        Assert.Null(RatingOf(list.Items));
    }

    [AvaloniaTheory]
    [InlineData(TitleKind.Movie)]
    [InlineData(TitleKind.Show)]
    public async Task AGrid_FollowsItsOwnSwitch(TitleKind kind)
    {
        var grid = new TitleGridViewModel(kind, _library, _hub, Posters.None(), Actions, ratings: _switches);
        await grid.RefreshAsync();

        Switch(r => kind == TitleKind.Movie ? r with { Shows = false } : r with { Movies = false });
        await grid.RefreshAsync();
        Assert.Equal(8.0, RatingOf(grid.Items)); // the other kind's switch

        Switch(r => kind == TitleKind.Movie ? r with { Movies = false } : r with { Shows = false });
        await grid.RefreshAsync();
        Assert.Null(RatingOf(grid.Items));
    }

    [AvaloniaFact]
    public async Task TheWatchlist_FollowsTheSourceSwitchesOnly()
    {
        var watchlist = new FakeWatchlist();
        watchlist.Listed.Add(FakeWatchlist.Entry(7, "Dune") with { Rating = 8.0, RatingFrom = RatingSource.Tmdb });
        var page = new WatchlistViewModel(watchlist, _hub, Posters.None(), _ => { }, (_, _) => { }, _switches);

        Switch(r => r with { ContinueWatching = false, RecentlyAdded = false, Movies = false, Shows = false });
        await page.RefreshAsync();
        Assert.Equal(8.0, RatingOf(page.Items));

        Switch(r => r with { Tmdb = false });
        await page.RefreshAsync();
        Assert.Null(RatingOf(page.Items));
    }

    [AvaloniaFact]
    public async Task ATitlePage_ListsTheSourcesThatAreOn()
    {
        var titles = new Titles(_library, _hub);
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with { TmdbRating = 7.4, ImdbRating = 8.2, RatingFrom = RatingSource.Tmdb };
        Switch(r => r with { Tmdb = false });
        var page = new TitleViewModel(1, titles.Services() with { Ratings = _switches }, titles.Navigation());

        await page.RefreshAsync();

        Assert.Equal([new RatingPick(8.2, RatingSource.Imdb)], page.Ratings);
        Assert.Equal("\u2605 8.2", page.RatingText);
    }

    [AvaloniaFact]
    public async Task WithBothSourcesOff_AShowOutsideTheLibrary_HasNoEpisodeGraph()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.Details = new TitleDetails(66732, TitleKind.Show, "Dark", 2017, null, "A town.", 8.0, "/p.jpg", 60, [1]);
        Switch(r => r with { Tmdb = false, Imdb = false });
        var page = TitleViewModel.Online(66732, TitleKind.Show, titles.Services() with { Ratings = _switches }, titles.Navigation());

        await page.RefreshAsync();

        Assert.Null(page.Graph);
        Assert.Null(page.RatingText);
        Assert.Empty(page.Ratings);
    }

    [AvaloniaFact]
    public async Task AnOpenShow_UpdatesItsGraphAndEpisodeListWhenAProviderIsHidden()
    {
        _library.Details[3] = FakeLibrary.Show(3, "Arcane",
            FakeLibrary.Season(3, 1, FakeLibrary.Episode(301, 1, 1, "Pilot", 31)));
        var titles = new Titles(_library, _hub);
        titles.Search.Outcome = new(RefreshState.NotDue);
        titles.Search.Seasons[(103, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 1, "Pilot", 40, null, Rating: 9.2, ImdbRating: 9.2, TmdbRating: 8.3, RatingFrom: RatingSource.Imdb)]);
        var page = new TitleViewModel(3, titles.Services() with { Ratings = _switches }, titles.Navigation());

        await page.RefreshAsync();
        Assert.Equal(9.2, page.Graph!.Seasons[0].Episodes[0].Rating);

        Switch(r => r with { Imdb = false });
        await page.RefreshAsync();

        Assert.Equal(8.3, page.Graph!.Seasons[0].Episodes[0].Rating);
        Assert.Equal(8.3, Assert.Single(page.ListedSeason!.Episodes[0].Ratings).Value);
    }

    [AvaloniaFact]
    public async Task TheEpisodeGraph_LeavesOutRatingsOfASourceThatIsOff()
    {
        var search = new FakeSearch();
        search.Seasons[(1, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 45, null, null, 7.5, 100, null)]);
        var shown = new EpisodeGraphViewModel(1, [1], search, (_, _) => Task.FromResult<string?>(null), library: true);
        var hidden = new EpisodeGraphViewModel(
            1, [1], search, (_, _) => Task.FromResult<string?>(null), library: true,
            ratings: RatingVisibility.All with { Tmdb = false });
        var episodes = new[] { new LibrarySeason(1, [new LibraryEpisode(1, "Pilot", null, 45, false, EpisodeState.Unwatched, 0, "Not watched")]) };

        foreach (var graph in new[] { shown, hidden })
        {
            graph.SetLibrary(episodes);
            await graph.LoadAsync();
        }

        Assert.True(shown.HasRatings);
        Assert.False(hidden.HasRatings);
        var cell = hidden.Seasons[0].Episodes[0];
        Assert.Null(cell.Rating);
        Assert.Equal(0, cell.VoteCount);
        Assert.Empty(cell.Ratings!);
    }

    [AvaloniaFact]
    public async Task ACard_ShowsBothRatings_TheChosenOneFirst_AndTheOtherWhereOneSourceIsOff()
    {
        _library.Recent[0] = Rated(2, "Heat") with { Rating = 7.9, RatingFrom = RatingSource.Imdb, TmdbRating = 8.0, ImdbRating = 7.9 };
        var home = Home();
        await home.RefreshAsync();
        Assert.Equal([(7.9, RatingSource.Imdb), (8.0, RatingSource.Tmdb)], RatingsOf(Assert.Single(home.RecentlyAdded)));

        Switch(r => r with { Imdb = false });
        await home.RefreshAsync();
        Assert.Equal([(8.0, RatingSource.Tmdb)], RatingsOf(Assert.Single(home.RecentlyAdded)));

        Switch(r => r with { Imdb = true, RecentlyAdded = false });
        await home.RefreshAsync();
        Assert.False(Assert.Single(home.RecentlyAdded).HasRatings);
    }

    [AvaloniaFact]
    public async Task ACard_KeepsItsRating_WithoutTheIconThatIsOff()
    {
        var home = Home();
        await home.RefreshAsync();

        Switch(r => r with { ImdbIcon = false });
        await home.RefreshAsync();

        Assert.Equal([(9.0, null)], RatingsOf(Assert.Single(home.ContinueWatching)));
        Assert.Equal([(8.0, RatingSource.Tmdb)], RatingsOf(Assert.Single(home.RecentlyAdded)));

        Switch(r => r with { ImdbIcon = true });
        await home.RefreshAsync();
        Assert.Equal([(9.0, RatingSource.Imdb)], RatingsOf(Assert.Single(home.ContinueWatching)));
    }

    [AvaloniaFact]
    public async Task ATitlePage_KeepsBothRatings_WithoutTheIconThatIsOff()
    {
        var titles = new Titles(_library, _hub);
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with { TmdbRating = 7.4, ImdbRating = 8.2, RatingFrom = RatingSource.Tmdb };
        Switch(r => r with { TmdbIcon = false });
        var page = new TitleViewModel(1, titles.Services() with { Ratings = _switches }, titles.Navigation());

        await page.RefreshAsync();

        Assert.Equal([(7.4, null), (8.2, RatingSource.Imdb)], page.Ratings.Select(r => (r.Value, r.Icon)));
    }

    [AvaloniaFact]
    public async Task TheEpisodeGraph_KeepsTheRating_WithoutTheIconThatIsOff()
    {
        var search = new FakeSearch();
        search.Seasons[(1, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 45, null, null, 7.5, 100, null)]);
        var graph = new EpisodeGraphViewModel(
            1, [1], search, (_, _) => Task.FromResult<string?>(null), ratings: RatingVisibility.All with { TmdbIcon = false });

        await graph.LoadAsync();

        var cell = graph.Seasons[0].Episodes[0];
        Assert.Equal(7.5, cell.Rating);
        Assert.Null(Assert.Single(cell.Ratings!).Icon);
    }

    [Fact]
    public void AMatchChoice_KeepsTheRating_WithoutTheIconThatIsOff() =>
        Assert.Equal("1999 \u00B7 Movie \u00B7 8.2", MatchChoice.DetailOf(
            1999, TitleKind.Movie, 8.2, RatingSource.Tmdb, RatingVisibility.All with { TmdbIcon = false }));

    [AvaloniaFact]
    public async Task SearchRows_KeepTheRating_WithoutTheIconThatIsOff()
    {
        _library.LocalSearch = _ => [Rated(2, "Heat")];
        var palette = new SearchPaletteViewModel(
            new FakeSearch(), _library, Posters.None(), new PaletteActions(_ => { }, (_, _) => { }, () => { }, () => Task.CompletedTask, () => { }),
            _hub, new ManualClock(), () => { }, ratings: _switches);
        Switch(r => r with { TmdbIcon = false });

        palette.Query = "Heat";
        await Ui.WaitUntil(() => palette.LibraryTask.IsCompleted);

        Assert.Equal("Library \u00B7 2000 \u00B7 \u2605 8.0", palette.Rows.Single(r => r.Text == "Heat").Detail);
    }

    [Fact]
    public void AMatchChoice_LeavesOutARatingOfASourceThatIsOff() =>
        Assert.Equal("1999 \u00B7 Movie", MatchChoice.DetailOf(
            1999, TitleKind.Movie, 8.2, RatingSource.Tmdb, RatingVisibility.All with { Tmdb = false }));

    [AvaloniaFact]
    public async Task SearchRows_LeaveOutARatingOfASourceThatIsOff()
    {
        _library.LocalSearch = _ => [Rated(2, "Heat")];
        var palette = new SearchPaletteViewModel(
            new FakeSearch(), _library, Posters.None(), new PaletteActions(_ => { }, (_, _) => { }, () => { }, () => Task.CompletedTask, () => { }),
            _hub, new ManualClock(), () => { }, ratings: _switches);
        Switch(r => r with { Tmdb = false });

        palette.Query = "Heat";
        await Ui.WaitUntil(() => palette.LibraryTask.IsCompleted);

        Assert.Equal("Library \u00B7 2000", palette.Rows.Single(r => r.Text == "Heat").Detail);
    }

    [AvaloniaFact]
    public void TheSwitches_SayWhenTheRatingsShownChange_AndNotForOtherSettings()
    {
        var changes = 0;
        _switches.Changed += () => changes++;

        _store.Update(s => s with { UiSizePercent = 115 });
        Assert.Equal(0, changes);

        Switch(r => r with { Movies = false });
        Assert.Equal(1, changes);
        Assert.False(_switches.Current.Movies);
    }

    [AvaloniaFact]
    public async Task TheShell_ReloadsHome_WhenASwitchIsFlipped()
    {
        var titles = new Titles(_library, _hub);
        var shell = new MainWindowViewModel(
            _library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub, null,
            new SettingsViewModel(
                _store, new ReelCabin.Core.Players.PlayerDetector(_ => false, () => [], _hub), _hub,
                () => Task.FromResult<string?>(null), _ => { }),
            Posters.None(), titles.Services() with { Ratings = _switches });
        var home = Assert.IsType<HomeViewModel>(shell.CurrentPage);
        await home.RefreshAsync();
        Assert.Equal(8.0, RatingOf(home.RecentlyAdded));

        Switch(r => r with { RecentlyAdded = false });
        Dispatcher.UIThread.RunJobs();

        await Ui.WaitUntil(() => home.RecentlyAdded is [{ HasRatings: false }]);
    }
}
