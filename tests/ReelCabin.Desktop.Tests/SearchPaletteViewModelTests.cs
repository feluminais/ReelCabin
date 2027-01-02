using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class SearchPaletteViewModelTests
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(300);

    private static readonly SearchCandidate Matrix = new(603, TitleKind.Movie, "The Matrix", null, 1999, 50, 8.2, null, null);
    private static readonly SearchCandidate Severance = new(95396, TitleKind.Show, "Severance", null, 2022, 40, 8.4, null, null);

    private sealed class Rig
    {
        public Rig(bool enableBrowse = false, PosterLoader? posters = null, IWatchlist? watchlist = null)
        {
            var actions = new PaletteActions(
                id => Calls.Add($"title:{id}"),
                (id, kind) => Calls.Add($"online:{id}:{kind}"),
                () => Calls.Add("settings"),
                () =>
                {
                    Calls.Add("rescan");
                    return Task.CompletedTask;
                },
                () => Calls.Add("hidden"),
                enableBrowse ? target => BrowseTargets.Add(target) : null);
            Palette = new SearchPaletteViewModel(Search, Library, posters ?? Posters.None(), actions, Hub, Clock, () => Closed++,
                facets: watchlist is null ? null : new LocalFacetSearch(Library, watchlist));
        }

        public FakeLibrary Library { get; } = new();

        public FakeSearch Search { get; } = new();

        public ManualClock Clock { get; } = new();

        public ActivityHub Hub { get; } = new();

        public List<string> Calls { get; } = [];

        public List<BrowseTarget> BrowseTargets { get; } = [];

        public int Closed { get; private set; }

        public SearchPaletteViewModel Palette { get; }

        public IEnumerable<string> Texts => Palette.Rows.Select(r => r.Text);

        /// <summary>Types the text and waits for the library group, which needs no pause.</summary>
        public async Task TypeAsync(string text)
        {
            Palette.Query = text;
            await Ui.WaitUntil(() => Palette.LibraryTask.IsCompleted);
        }

        /// <summary>Lets the 300 ms pause pass and waits for the online group.</summary>
        public async Task PauseAsync()
        {
            Clock.Advance(Pause);
            await Ui.WaitUntil(() => Palette.Settled.IsCompleted);
        }
    }

    private static Rig WithLibrary(params TitleCard[] cards)
    {
        var rig = new Rig();
        rig.Library.LocalSearch = _ => cards;
        return rig;
    }

    [AvaloniaFact]
    public void EmptyQuery_ListsRecentSearches_UnderTheRecentHeader()
    {
        var rig = new Rig();
        rig.Search.Recent.AddRange(["Dune", "Severance"]);

        rig.Palette.Reset();

        Assert.Equal(["Recent", "Dune", "Severance"], rig.Texts);
        Assert.True(rig.Palette.Rows[0].IsHeader);
        Assert.All(rig.Palette.Rows.Skip(1), r => Assert.True(r.IsSelectable));
    }

    [AvaloniaFact]
    public async Task Titles_ShowTheirPoster_AndNothingElseDoes()
    {
        var asked = new List<string>();
        var rig = new Rig(enableBrowse: true, Posters.Local(asked));
        rig.Library.LocalSearch = _ => [FakeLibrary.Card(1, "Heat") with { PosterPath = "/heat.jpg" }, FakeLibrary.Card(2, "Heat wave") with { PosterPath = null }];
        rig.Search.Candidates.Add(Matrix with { Name = "Heat haze", PosterPath = "/haze.jpg" });
        rig.Search.People = [new PersonCandidate(5, "Heather", "Acting")];
        var view = new SearchPalette { DataContext = rig.Palette, Width = 600 };
        var window = new Window { Content = view, Width = 700, Height = 700 };
        window.Show();
        try
        {
            await rig.TypeAsync("heat");
            await Ui.WaitUntil(() => rig.Palette.Rows.Any(r => r.Poster?.PosterLocalPath == "local:/heat.jpg"));
            await rig.PauseAsync();

            // The answer from TMDB makes new rows. The poster already found stays on its title.
            Assert.Equal("local:/heat.jpg", rig.Palette.Rows.Single(r => r.Text == "Heat").Poster!.PosterLocalPath);
            await Ui.WaitUntil(() => rig.Palette.Rows.Any(r => r.Poster?.PosterLocalPath == "local:/haze.jpg"));
            Assert.Equal(["Heat", "Heat haze", "Heat wave"], rig.Palette.Rows.Where(r => r.HasPoster).Select(r => r.Text).Order());
            Assert.Null(rig.Palette.Rows.Single(r => r.Text == "Heat wave").Poster!.PosterLocalPath);
            Assert.Equal(["/haze.jpg", "/heat.jpg"], asked.Order());

            // With and without a picture a row is as tall.
            window.UpdateLayout();
            var heights = view.GetVisualDescendants().OfType<PosterThumb>().Where(t => t.IsEffectivelyVisible)
                .Select(t => t.FindAncestorOfType<Button>()!.Bounds.Height).ToList();
            Assert.Equal(3, heights.Count);
            Assert.Single(heights.Distinct());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APosterStillLooking_IsDropped_WhenItsRowGoes()
    {
        var cancelled = 0;
        var started = 0;
        var posters = new PosterLoader(async (_, _, ct) =>
        {
            Interlocked.Increment(ref started);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref cancelled);
                throw;
            }

            return null;
        });
        var rig = new Rig(posters: posters);
        rig.Library.LocalSearch = text => text == "heat" ? [FakeLibrary.Card(1, "Heat") with { PosterPath = "/heat.jpg" }] : [];
        var window = new Window { Content = new SearchPalette { DataContext = rig.Palette }, Width = 700, Height = 700 };
        window.Show();
        try
        {
            await rig.TypeAsync("heat");
            await Ui.WaitUntil(() => Volatile.Read(ref started) > 0);
            await rig.TypeAsync("heatx");

            await Ui.WaitUntil(() => Volatile.Read(ref cancelled) == Volatile.Read(ref started));
            Assert.DoesNotContain(rig.Palette.Rows, r => r.HasPoster);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ALongList_StaysInsideAShortWindow()
    {
        var rig = WithLibrary([.. Enumerable.Range(1, 5).Select(i => FakeLibrary.Card(i, $"Heat {i}")),
            .. Enumerable.Range(6, 5).Select(i => FakeLibrary.Card(i, $"Heat {i}", TitleKind.Show))]);
        var view = new SearchPalette { DataContext = rig.Palette, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Margin = new Thickness(0, 80, 0, 24) };
        var window = new Window { Content = view, Width = 700, Height = 480 };
        window.Show();
        try
        {
            await rig.TypeAsync("heat");
            Ui.Flush();
            window.UpdateLayout();

            var list = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Content is ItemsControl { Name: "RowList" });
            Assert.True(list.TranslatePoint(new Point(0, list.Bounds.Height), window)!.Value.Y <= 480 - 24);
            Assert.True(list.Extent.Height > list.Viewport.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EmptyQuery_WithNoHistory_ShowsNothing()
    {
        var rig = new Rig();

        rig.Palette.Reset();

        Assert.Empty(rig.Palette.Rows);
    }

    [AvaloniaFact]
    public async Task ChoosingARecentSearch_FillsTheBox_AndKeepsThePaletteOpen()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Dune"));
        rig.Search.Recent.Add("Dune");
        rig.Palette.Reset();

        rig.Palette.Rows[1].OpenCommand.Execute(null);
        await Ui.WaitUntil(() => rig.Palette.LibraryTask.IsCompleted);

        Assert.Equal("Dune", rig.Palette.Query);
        Assert.Equal(0, rig.Closed);
        Assert.Empty(rig.Search.Remembered); // looking a search up again is not opening a result
    }

    [AvaloniaFact]
    public async Task OpeningAnOnlineResult_RemembersTheTrimmedQueryOnce()
    {
        var rig = WithLibrary();
        rig.Search.Candidates.Add(Matrix);
        await rig.TypeAsync("  matrix ");
        await rig.PauseAsync();

        rig.Palette.Rows.Single(r => r.Text == "The Matrix").OpenCommand.Execute(null);

        Assert.Equal(["matrix"], rig.Search.Remembered);
        Assert.Equal(["online:603:Movie"], rig.Calls);
    }

    [AvaloniaFact]
    public async Task OpeningALibraryHit_RemembersTheQueryToo()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat", year: 1995));
        await rig.TypeAsync("heat");

        rig.Palette.Rows.Single(r => r.Text == "Heat").OpenCommand.Execute(null);

        Assert.Equal(["heat"], rig.Search.Remembered);
        Assert.Equal(["title:1"], rig.Calls);
    }

    [AvaloniaFact]
    public async Task TypingPartialText_RemembersNothing()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));

        await rig.TypeAsync("h");
        await rig.TypeAsync("he");
        await rig.TypeAsync("hea");

        Assert.Empty(rig.Search.Remembered);
    }

    [AvaloniaFact]
    public async Task RunningACommand_RemembersNothing()
    {
        var rig = new Rig { };
        rig.Search.CommandList.Add(new PaletteCommand("settings", "Open settings"));
        rig.Palette.Query = ">sett";
        await Ui.WaitUntil(() => rig.Palette.Rows.Count > 0);

        rig.Palette.Rows.Single(r => r.Text == "Open settings").OpenCommand.Execute(null);

        Assert.Empty(rig.Search.Remembered);
        Assert.Equal(["settings"], rig.Calls);
    }

    [AvaloniaFact]
    public async Task OverTheRequestLimit_TheOnlineGroupSaysSo()
    {
        var rig = WithLibrary();
        rig.Search.State = OnlineState.Limited;
        var free = rig.Clock.GetUtcNow().AddMinutes(45);
        rig.Search.Problem = new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb, free);

        await rig.TypeAsync("matrix");
        await rig.PauseAsync();

        Assert.Equal(["Online", $"OMDb request limit reached. Try again at {ProblemText.Clock(free, rig.Clock)}."], rig.Texts);
        Assert.True(rig.Palette.Rows[1].IsNote);
    }

    [AvaloniaFact]
    public async Task AServiceThatAnswersWithAnError_IsNamed_AndIsNotCalledOffline()
    {
        var rig = WithLibrary();
        rig.Search.State = OnlineState.Failed;
        rig.Search.Problem = new MetadataProblem(UnavailableReason.ServerError, ApiService.Tmdb);

        await rig.TypeAsync("matrix");
        await rig.PauseAsync();

        Assert.Equal(["Online", "TMDB isn't answering. Try again later."], rig.Texts);
    }

    [AvaloniaFact]
    public async Task Typing_ShowsLibraryImmediately_OnlineAfter300ms()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat", year: 1995));
        rig.Search.Candidates.Add(Matrix);

        rig.Palette.Query = "mat";
        await Ui.WaitUntil(() => rig.Palette.Rows.Count > 0);

        Assert.Equal(["Movies", "Heat"], rig.Texts);
        Assert.Empty(rig.Search.Queries); // TMDB hears nothing during the pause

        rig.Clock.Advance(Pause - TimeSpan.FromMilliseconds(1));
        Assert.Empty(rig.Search.Queries);

        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Ui.WaitUntil(() => rig.Palette.Rows.Any(r => r.Text == "The Matrix"));

        Assert.Equal(["mat"], rig.Search.Queries);
        Assert.Equal(["Movies", "Heat", "Online movies", "The Matrix"], rig.Texts); // the library leads, though "mat" fits The Matrix better
    }

    [AvaloniaFact]
    public async Task Typing_AgainBeforeThePause_RestartsIt()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));

        rig.Palette.Query = "ma";
        await Ui.WaitUntil(() => rig.Palette.Rows.Count > 0);
        rig.Clock.Advance(TimeSpan.FromMilliseconds(250));
        rig.Palette.Query = "mat";
        await Ui.WaitUntil(() => rig.Clock.PendingTimers == 1);
        rig.Clock.Advance(TimeSpan.FromMilliseconds(250));

        Assert.Empty(rig.Search.Queries); // 500 ms in total, but only 250 ms since the last key

        await rig.PauseAsync();
        Assert.Equal(["mat"], rig.Search.Queries);
    }

    [AvaloniaFact]
    public async Task LibraryTitles_StayFirst_WhenBetterMatchesArriveFromOnline()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "MobLand", TitleKind.Show, year: 2025));
        rig.Search.Candidates.AddRange([
            Matrix with { TmdbId = 1, Name = "The Mob" },
            Matrix with { TmdbId = 2, Name = "Married to the Mob" },
            Severance with { TmdbId = 3, Name = "The Mob" },
        ]);

        await rig.TypeAsync("mob");
        Assert.Equal(["Shows", "MobLand"], rig.Texts);
        await rig.PauseAsync();

        Assert.Equal(["Shows", "MobLand", "Online movies", "The Mob", "Married to the Mob", "Online shows", "The Mob"], rig.Texts);
        Assert.Equal("MobLand", rig.Palette.Selected?.Text);
    }

    [AvaloniaFact]
    public async Task LibraryTitles_ComeBeforeAPersonWhoseNameFitsBetter()
    {
        var rig = new Rig(enableBrowse: true);
        rig.Library.LocalSearch = _ => [FakeLibrary.Card(1, "The Good Heater")];
        rig.Search.People = [new PersonCandidate(5, "Heat", "Acting")];

        await rig.TypeAsync("heat");
        await rig.PauseAsync();

        Assert.Equal(["Movies", "The Good Heater", "People", "Heat"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task SearchMovies_ListsTheLibrarysAndTheOnlineOnes()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"), FakeLibrary.Card(2, "Dark", TitleKind.Show));
        rig.Search.Candidates.AddRange([Matrix, Severance]);
        rig.Palette.Query = ">mov";
        rig.Palette.Rows.Single(r => r.Text == "Search movies").OpenCommand.Execute(null);

        await rig.TypeAsync("he");
        await rig.PauseAsync();

        Assert.Equal(["Movies", "Heat", "Online movies", "The Matrix"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task Sections_SplitMoviesAndShows_AndTagWhatTheLibraryHas()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat", year: 1995), FakeLibrary.Card(2, "Dark", TitleKind.Show, year: 2017));
        rig.Search.Candidates.AddRange([Matrix, Severance]);

        await rig.TypeAsync("he");
        await rig.PauseAsync();

        var rows = rig.Palette.Rows;
        Assert.Equal(["Movies", "Heat", "Shows", "Dark", "Online movies", "The Matrix", "Online shows", "Severance"], rig.Texts);
        Assert.True(rows[0].IsHeader);
        Assert.False(rows[0].IsSelectable);
        Assert.Equal("Library · 1995", rows[1].Detail);
        Assert.True(rows[2].IsHeader);
        Assert.Equal("Library · 2017", rows[3].Detail);
        Assert.True(rows[4].IsHeader);
        Assert.Equal("1999 · ★ 8.2", rows[5].Detail);
        Assert.Equal("2022 · ★ 8.4", rows[7].Detail);
        Assert.All(rows.Where(r => !r.IsHeader), r => Assert.True(r.IsSelectable));
    }

    [AvaloniaFact]
    public async Task OnlineGenres_JoinLocalFacetsWithoutCounts()
    {
        var rig = new Rig(enableBrowse: true);
        rig.Search.Genres = ["Crime", "Comedy"];

        await rig.TypeAsync("cri");
        await rig.PauseAsync();

        var genre = Assert.Single(rig.Palette.Rows, row => row.Text == "Crime");
        Assert.Equal("Online", genre.Detail);
    }

    [AvaloniaFact]
    public async Task ATag_ComesInItsOwnSection_AndOpensItsPage()
    {
        var rig = new Rig(enableBrowse: true, watchlist: new FakeWatchlist());
        rig.Library.TitleCards.Add(FakeLibrary.Card(2, "Heat") with { Facts = new TitleFacts([], [], []) { Keywords = ["heist"] } });

        await rig.TypeAsync("heist");

        Assert.Equal(["Keywords", "heist"], rig.Texts.Take(2));
        Assert.Equal("1 title", rig.Palette.Rows[1].Detail);
        rig.Palette.Rows[1].OpenCommand.Execute(null);

        var target = Assert.Single(rig.BrowseTargets);
        Assert.Equal("heist", target.Name);
        Assert.Equal([new TitleTag(TitleFields.Keywords, "heist")], target.Filters.Single().Tags);
    }

    [AvaloniaFact]
    public async Task FilterTags_CommitAndBrowseWithDirectorAndYearRange()
    {
        var rig = new Rig(enableBrowse: true);
        rig.Search.People = [new PersonCandidate(42, "Cameron", "Directing")];
        rig.Palette.Query = "@directorCameron";
        Assert.Equal(PaletteFilterKind.Director, rig.Palette.ActiveFilter);
        Assert.Equal("Cameron", rig.Palette.Query);

        var commitDirector = rig.Palette.CommitFilterCommand.ExecuteAsync(null);
        rig.Clock.Advance(Pause);
        await commitDirector;
        rig.Palette.Query = "@years 1990 1999";
        await rig.Palette.CommitFilterCommand.ExecuteAsync(null);

        Assert.Equal(["Director: Cameron", "Years: 1990–1999"], rig.Palette.Filters.Select(filter => filter.Text));
        rig.Palette.Rows.Single(row => row.Key == "filters:browse").OpenCommand.Execute(null);

        var target = Assert.Single(rig.BrowseTargets);
        Assert.Equal(42, target.PersonId);
        Assert.False(target.UsePersonCredits);
        var filter = Assert.Single(target.Filters);
        Assert.Equal("Cameron", filter.Director);
        Assert.Equal((1990, 1999), (filter.YearFrom, filter.YearTo));
    }

    [AvaloniaFact]
    public async Task YearsFilter_RejectsReversedRange_AndEscapeCancelsEntry()
    {
        var rig = new Rig();
        rig.Palette.Query = "@years 1999 1990";

        await rig.Palette.CommitFilterCommand.ExecuteAsync(null);

        Assert.Empty(rig.Palette.Filters);
        Assert.Equal("Enter two years in order", rig.Palette.FilterHint);
        rig.Palette.EscapeCommand.Execute(null); // clears the typed value
        rig.Palette.EscapeCommand.Execute(null); // cancels the filter entry
        Assert.Null(rig.Palette.ActiveFilter);
        Assert.Equal(0, rig.Closed);
    }

    [AvaloniaFact]
    public async Task YearsFilter_CanBeTypedOneCharacterAtATime()
    {
        var rig = new Rig();
        foreach (var character in "@years") rig.Palette.Query += character;
        Assert.Equal(PaletteFilterKind.Years, rig.Palette.ActiveFilter);
        rig.Palette.Query += "1990 1999";
        await rig.Palette.CommitFilterCommand.ExecuteAsync(null);
        Assert.Equal("1990 1999", Assert.Single(rig.Palette.Filters).Value);
    }

    [AvaloniaFact]
    public async Task CommittedFilter_DoesNotShowUnfilteredTitleChoices()
    {
        var rig = new Rig(enableBrowse: true);
        rig.Search.Candidates.Add(Matrix);
        rig.Palette.Query = "@year2000";
        await rig.Palette.CommitFilterCommand.ExecuteAsync(null);
        await rig.TypeAsync("Matrix");
        await rig.PauseAsync();

        Assert.Contains(rig.Palette.Rows, row => row.Key == "filters:browse");
        Assert.DoesNotContain(rig.Palette.Rows, row => row.Text == "The Matrix");
    }

    [AvaloniaFact]
    public async Task FilterTypedAfterSearchText_PreservesTheSearch()
    {
        var rig = new Rig(enableBrowse: true);
        rig.Palette.Query = "Matrix @year2000";
        Assert.Equal(PaletteFilterKind.Year, rig.Palette.ActiveFilter);
        await rig.Palette.CommitFilterCommand.ExecuteAsync(null);
        Assert.Equal("Matrix", rig.Palette.Query);
        rig.Palette.Rows.Single(row => row.Key == "filters:browse").OpenCommand.Execute(null);
        var filter = Assert.Single(Assert.Single(rig.BrowseTargets).Filters);
        Assert.Equal("Matrix", filter.Text);
        Assert.Equal((2000, 2000), (filter.YearFrom, filter.YearTo));
    }

    [AvaloniaFact]
    public async Task SameTitle_ShowWithMoreInterestOrLibraryCopyLeads()
    {
        var rig = WithLibrary();
        rig.Search.Candidates.AddRange([
            Matrix with { Name = "The Mentalist", Popularity = 1, VoteCount = 3 },
            Severance with { Name = "The Mentalist", VoteCount = 4000, ShowEpisodes = 151 },
        ]);
        await rig.TypeAsync("mentalist");
        await rig.PauseAsync();
        Assert.Equal("Online shows", rig.Texts.First());
        Assert.Contains("151 episodes", rig.Palette.Selected?.Detail);
        rig.Palette.OpenSelectedCommand.Execute(null);
        Assert.Contains("online:95396:Show", rig.Calls);

        var local = WithLibrary(FakeLibrary.Card(1, "The Mentalist", TitleKind.Show));
        local.Search.Candidates.Add(Matrix with { Name = "The Mentalist" });
        await local.TypeAsync("mentalist");
        await local.PauseAsync();
        Assert.Equal("Shows", local.Texts.First());
        Assert.Contains("Library", local.Palette.Selected?.Detail);
    }

    [AvaloniaFact]
    public async Task VisibleShow_UsesFullSeriesTotalAndEnabledScore()
    {
        var rig = WithLibrary();
        var hit = Severance with { Episodes = 2 };
        rig.Search.Candidates.Add(hit);
        rig.Search.Details = new(hit.TmdbId, hit.Kind, hit.Name, hit.Year, null, null, 8.4, null, null, [],
            ImdbRating: 8.7, Facts: new([], [], [], EpisodeCount: 19));
        await rig.TypeAsync("severance");
        await rig.PauseAsync();
        var row = rig.Palette.Selected!;
        Assert.DoesNotContain("2 episodes", row.Detail);
        var card = PosterCardViewModel.For(hit, Posters.None(), _ => { });
        var visible = new ReelCabin.Core.Settings.RatingVisibility { Tmdb = false };
        card.Limit(visible);
        card.PrepareSearchResult(rig.Search, visible, () => true);
        Assert.Empty(rig.Search.DetailRequests);
        card.RequestPoster();
        card.CancelPoster();
        await card.DetailsTask;
        Assert.Empty(rig.Search.DetailRequests);
        card.RequestPoster();
        row.Poster!.RequestPoster();
        await Task.WhenAll(card.DetailsTask, row.Poster.DetailsTask);
        Assert.Contains("19 episodes", row.Detail);
        Assert.Contains("19 episodes", card.TileSubtitleWithEpisodeCount);
        Assert.Equal(8.7, Assert.Single(card.Ratings).Value);
    }

    // Sixty results of an actor's page are sixty requests, for a number the tiles leave out by default.
    [AvaloniaFact]
    public async Task ATileWithoutEpisodeCounts_AsksForNothing_UntilTheyAreSwitchedOn()
    {
        var rig = WithLibrary();
        var hit = Severance with { Rating = 8.4, ShowEpisodes = null };
        rig.Search.Details = new(hit.TmdbId, hit.Kind, hit.Name, hit.Year, null, null, 8.4, null, null, [], Facts: new([], [], [], EpisodeCount: 19));
        var card = PosterCardViewModel.For(hit, Posters.None(), _ => { });
        var counts = false;
        card.PrepareSearchResult(rig.Search, ReelCabin.Core.Settings.RatingVisibility.All, () => counts);

        card.RequestPoster();
        await card.DetailsTask;
        Assert.Empty(rig.Search.DetailRequests);

        counts = true;
        card.RequestPoster();
        await card.DetailsTask;
        Assert.Single(rig.Search.DetailRequests);
        Assert.Contains("19 episodes", card.TileSubtitleWithEpisodeCount);
    }

    [AvaloniaFact]
    public async Task TheSectionThatAnswersBest_ComesFirst()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Dark", TitleKind.Show), FakeLibrary.Card(2, "Dark City"));
        rig.Search.Candidates.AddRange([Matrix with { Name = "Dark Waters" }, Severance with { Name = "Dark" }]);

        await rig.TypeAsync("dark");
        await rig.PauseAsync();

        // The whole name beats its start, among the library's sections and among the online ones.
        Assert.Equal(["Shows", "Dark", "Movies", "Dark City", "Online shows", "Dark", "Online movies", "Dark Waters"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task PopularPhraseInASubtitle_BeatsObscureNamesakesAndPrefixes()
    {
        var rig = WithLibrary();
        rig.Search.Candidates.AddRange([
            Matrix with { TmdbId = 1, Name = "Mad Max", Popularity = 0 },
            Matrix with { TmdbId = 2, Name = "Mad Max Exposed", Popularity = 1 },
            Matrix with { TmdbId = 3, Name = "Mad Max", Popularity = 10, VoteCount = 4500 },
            Matrix with { TmdbId = 4, Name = "Mad Max: Fury Road", Popularity = 35, VoteCount = 22000 },
            Matrix with { TmdbId = 5, Name = "Furiosa: A Mad Max Saga", Popularity = 24, VoteCount = 4000 },
            Matrix with { TmdbId = 6, Name = "Max Goes Mad", Popularity = 500 },
        ]);
        await rig.TypeAsync("mad max");
        await rig.PauseAsync();

        Assert.Equal(["Online movies", "Mad Max", "Mad Max: Fury Road", "Furiosa: A Mad Max Saga", "Mad Max Exposed", "Show 2 more"], rig.Texts);
        rig.Palette.OpenSelectedCommand.Execute(null);
        Assert.Contains("online:3:Movie", rig.Calls);
    }

    [AvaloniaFact]
    public async Task ALongSection_ListsFour_AndShowsTheRestInPlace()
    {
        var rig = WithLibrary();
        rig.Search.Candidates.AddRange(Enumerable.Range(1, 7).Select(i => Matrix with { TmdbId = i, Name = $"Matrix {i}" }));
        await rig.TypeAsync("matrix");
        await rig.PauseAsync();

        Assert.Equal(["Online movies", "Matrix 1", "Matrix 2", "Matrix 3", "Matrix 4", "Show 3 more"], rig.Texts);

        rig.Palette.MoveUpCommand.Execute(null); // round to the last row
        rig.Palette.OpenSelectedCommand.Execute(null);

        Assert.Equal(8, rig.Palette.Rows.Count);
        Assert.Equal("Matrix 5", rig.Palette.Selected?.Text);
        Assert.Equal(0, rig.Closed);
    }

    [AvaloniaFact]
    public async Task SearchPeople_KeepsTheResultsToPeople_UntilEscapeOrBackspace()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Palette.Query = ">peo";
        rig.Palette.Rows.Single(r => r.Text == "Search people").OpenCommand.Execute(null);

        Assert.Equal(0, rig.Closed);
        Assert.Equal("People", rig.Palette.ScopeText);
        Assert.Equal("Search people", rig.Palette.Placeholder);
        Assert.Equal("", rig.Palette.Query);

        await rig.TypeAsync("heat");
        await rig.PauseAsync();
        Assert.DoesNotContain("Heat", rig.Texts); // a movie, and only people are searched

        rig.Palette.EscapeCommand.Execute(null); // the text
        Assert.Equal("People", rig.Palette.ScopeText);
        rig.Palette.EscapeCommand.Execute(null); // the section
        Assert.Null(rig.Palette.ScopeText);
        Assert.Equal(0, rig.Closed);
    }

    [AvaloniaFact]
    public async Task NothingInTheLibrary_HidesTheLibraryGroup()
    {
        var rig = WithLibrary();
        rig.Search.Candidates.Add(Matrix);

        await rig.TypeAsync("matrix");
        await rig.PauseAsync();

        Assert.Equal(["Online movies", "The Matrix"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task Offline_OnlineGroupShowsOffline()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Search.State = OnlineState.Offline;

        await rig.TypeAsync("heat");
        await rig.PauseAsync();

        Assert.Equal(["Movies", "Heat", "Online", "Offline"], rig.Texts);
        Assert.False(rig.Palette.Rows[^1].IsSelectable); // a note, not a choice
    }

    [AvaloniaFact]
    public async Task NoKey_OnlineGroupShowsKeyMissing()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Search.State = OnlineState.NoKey;

        await rig.TypeAsync("heat");
        await rig.PauseAsync();

        Assert.Equal(["Movies", "Heat", "Online", "Add a TMDB or OMDb key"], rig.Texts);
        Assert.True(rig.Palette.Rows[^1].IsSelectable);

        rig.Palette.Rows[^1].OpenCommand.Execute(null);

        Assert.Equal(["settings"], rig.Calls);
        Assert.Equal(1, rig.Closed);
    }

    [AvaloniaFact]
    public async Task KeyRejected_OnlineGroupSaysSo()
    {
        var rig = WithLibrary();
        rig.Search.State = OnlineState.KeyRejected;
        rig.Search.Problem = new MetadataProblem(UnavailableReason.KeyRejected, ApiService.Omdb);

        await rig.TypeAsync("heat");
        await rig.PauseAsync();

        Assert.Equal(["Online", "OMDb rejected the key. Check it in Settings."], rig.Texts);
        Assert.False(rig.Palette.Rows[^1].IsSelectable);
    }

    [AvaloniaFact]
    public async Task TooShort_HidesTheOnlineGroup()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Search.State = OnlineState.TooShort;

        await rig.TypeAsync("h");
        await rig.PauseAsync();

        Assert.Equal(["Movies", "Heat"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task NothingFound_SaysNoMatches_OnceTheOnlineAnswerIsIn()
    {
        var rig = WithLibrary();
        await rig.TypeAsync("zzz");
        Assert.Null(rig.Palette.EmptyText); // TMDB may still have something

        await rig.PauseAsync();

        Assert.Empty(rig.Palette.Rows);
        Assert.Equal("No matches", rig.Palette.EmptyText);
    }

    [AvaloniaFact]
    public async Task OnlineHitAlreadyInTheLibrary_IsListedOnce_AndOpensTheLibraryPage()
    {
        var rig = WithLibrary(FakeLibrary.Card(7, "The Matrix", year: 1999));
        rig.Search.Candidates.AddRange([Matrix, Severance]);
        rig.Search.LibraryIds[603] = 7; // The Matrix: the local search found it too
        rig.Search.LibraryIds[95396] = 9; // Severance: in the library, but the local search missed it

        await rig.TypeAsync("matrix");
        await rig.PauseAsync();

        Assert.Equal(["Movies", "The Matrix", "Shows", "Severance"], rig.Texts);
        Assert.Equal("Library · 2022 · ★ 8.4", rig.Palette.Rows[3].Detail);

        rig.Palette.Rows[3].OpenCommand.Execute(null);

        Assert.Equal(["title:9"], rig.Calls);
    }

    [AvaloniaFact]
    public async Task GreaterThan_SwitchesToCommands()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Search.CommandList.AddRange([new("rescan", "Rescan library"), new("settings", "Open settings"), new("hidden", "Show hidden items")]);
        await rig.TypeAsync("heat");

        rig.Palette.Query = ">";

        Assert.Equal(["Commands", "Search movies", "Search shows", "Search people", "Rescan library", "Open settings", "Show hidden items"], rig.Texts);

        rig.Palette.Query = ">set";

        Assert.Equal(["Commands", "Open settings"], rig.Texts);
        Assert.Empty(rig.Search.Queries);
        Assert.Equal(0, rig.Clock.PendingTimers); // no search is waiting on the pause any more
    }

    [AvaloniaFact]
    public async Task GreaterThan_StopsAnOnlineSearchThatWasWaiting()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Search.Candidates.Add(Matrix);
        await rig.TypeAsync("heat");

        rig.Palette.Query = ">";
        rig.Clock.Advance(Pause);
        Ui.Flush();

        Assert.Empty(rig.Search.Queries);
    }

    [AvaloniaFact]
    public void Commands_RunTheirAction_AndClose()
    {
        var rig = new Rig();
        rig.Search.CommandList.AddRange([new("rescan", "Rescan library"), new("settings", "Open settings"), new("hidden", "Show hidden items")]);

        foreach (var label in new[] { "Rescan library", "Open settings", "Show hidden items" })
        {
            rig.Palette.Query = ">";
            rig.Palette.Rows.Single(r => r.Text == label).OpenCommand.Execute(null);
        }

        Assert.Equal(["rescan", "settings", "hidden"], rig.Calls);
        Assert.Equal(3, rig.Closed);
    }

    [AvaloniaFact]
    public void Commands_NoneMatching_SaysSo()
    {
        var rig = new Rig();
        rig.Search.CommandList.Add(new("settings", "Open settings"));

        rig.Palette.Query = ">xyz";

        Assert.Empty(rig.Palette.Rows);
        Assert.Equal("No commands", rig.Palette.EmptyText);
    }

    [AvaloniaFact]
    public async Task Enter_OpensSelected()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat", year: 1995));
        rig.Search.Candidates.Add(Matrix);
        await rig.TypeAsync("heat");
        await rig.PauseAsync();

        // A library hit opens its title page.
        Assert.Equal("Heat", rig.Palette.Selected?.Text);
        rig.Palette.OpenSelectedCommand.Execute(null);
        Assert.Equal(["title:1"], rig.Calls);
        Assert.Equal(1, rig.Closed);

        // An online hit opens the details page, which says "Not in library".
        rig.Palette.MoveDownCommand.Execute(null);
        Assert.Equal("The Matrix", rig.Palette.Selected?.Text);
        rig.Palette.OpenSelectedCommand.Execute(null);
        Assert.Equal(["title:1", "online:603:Movie"], rig.Calls);
        Assert.Equal(2, rig.Closed);
    }

    [AvaloniaFact]
    public void Enter_WithNothingSelected_DoesNothing()
    {
        var rig = new Rig();

        rig.Palette.OpenSelectedCommand.Execute(null);

        Assert.Empty(rig.Calls);
        Assert.Equal(0, rig.Closed);
    }

    // Escape peels one layer: the text first, then the palette.
    [AvaloniaFact]
    public void Escape_ClearsTheTextFirst_ThenCloses()
    {
        var rig = new Rig();
        rig.Palette.Query = "hea";

        rig.Palette.EscapeCommand.Execute(null);
        Assert.Equal("", rig.Palette.Query);
        Assert.Equal(0, rig.Closed);

        rig.Palette.EscapeCommand.Execute(null);
        Assert.Equal(1, rig.Closed);
    }

    [AvaloniaFact]
    public async Task Arrows_MoveSelection()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"), FakeLibrary.Card(2, "Dark", TitleKind.Show));
        rig.Search.Candidates.Add(Matrix);
        await rig.TypeAsync("he");
        await rig.PauseAsync();
        // Movies, Heat, Shows, Dark, Online movies, The Matrix
        Assert.Equal(1, rig.Palette.SelectedIndex); // the first choice, not the header

        rig.Palette.MoveDownCommand.Execute(null); // across the section, skipping the "Shows" header
        Assert.Equal("Dark", rig.Palette.Selected?.Text);

        rig.Palette.MoveDownCommand.Execute(null);
        Assert.Equal("The Matrix", rig.Palette.Selected?.Text);

        rig.Palette.MoveDownCommand.Execute(null); // past the end, back to the top
        Assert.Equal("Heat", rig.Palette.Selected?.Text);

        rig.Palette.MoveUpCommand.Execute(null); // and round again
        Assert.Equal("The Matrix", rig.Palette.Selected?.Text);

        rig.Palette.MoveUpCommand.Execute(null);
        Assert.Equal("Dark", rig.Palette.Selected?.Text);
        Assert.Single(rig.Palette.Rows, r => r.IsSelected);
    }

    [AvaloniaFact]
    public async Task Arrows_WithNothingToChoose_Stay()
    {
        var rig = WithLibrary();
        await rig.TypeAsync("zzz");

        rig.Palette.MoveDownCommand.Execute(null);
        rig.Palette.MoveUpCommand.Execute(null);

        Assert.Equal(-1, rig.Palette.SelectedIndex);
    }

    private static Rig WithWatchlistActor()
    {
        var saved = new FakeWatchlist();
        saved.Listed.Add(FakeWatchlist.Entry(1, "The Batman") with { Facts = new TitleFacts([], [new PersonRef(7, "Con O'Neill")], []) });
        return new Rig(enableBrowse: true, watchlist: saved);
    }

    [AvaloniaFact]
    public async Task OnlineArriving_DefaultSelectionStaysAtTheTop_AboveTheLocalPerson()
    {
        var rig = WithWatchlistActor();
        rig.Search.Candidates.AddRange(Enumerable.Range(1, 5).Select(i => Matrix with { TmdbId = i, Name = $"One {i}" }));
        rig.Search.Candidates.Add(Severance with { Name = "One Piece" });
        var view = new SearchPalette { DataContext = rig.Palette };
        var window = new Window { Content = view, Width = 700, Height = 320 };
        window.Show();
        try
        {
            await rig.TypeAsync("One");
            Assert.Equal("Con O'Neill", rig.Palette.Selected?.Text);
            await rig.PauseAsync();
            Ui.Flush();
            window.UpdateLayout();

            var list = view.FindControl<ScrollViewer>("ResultsScroller")!;
            Assert.True(list.Extent.Height > list.Viewport.Height);
            Assert.Equal(0, list.Offset.Y);
            Assert.Equal("One 1", rig.Palette.Selected?.Text);
            Assert.Equal("Actor · 1 saved", rig.Palette.Rows.Single(r => r.Text == "Con O'Neill").Detail);
            rig.Palette.OpenSelectedCommand.Execute(null);
            Assert.Equal(["online:1:Movie"], rig.Calls);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewQuery_ReturnsToTheTop_EvenWhenTheSelectedIndexIsUnchanged()
    {
        var rig = WithLibrary([.. Enumerable.Range(1, 5).Select(i => FakeLibrary.Card(i, $"One {i}"))]);
        var view = new SearchPalette { DataContext = rig.Palette };
        var window = new Window { Content = view, Width = 700, Height = 260 };
        window.Show();
        try
        {
            await rig.TypeAsync("On");
            Ui.Flush();
            window.UpdateLayout();
            var list = view.FindControl<ScrollViewer>("ResultsScroller")!;
            list.Offset = new Vector(0, 120);
            Assert.True(list.Offset.Y > 0);

            await rig.TypeAsync("One");
            Ui.Flush();
            Assert.Equal(0, list.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WatchlistCredit_MergedWithOnlinePerson_DoesNotInflateLibraryCount()
    {
        var facts = new TitleFacts([], [new PersonRef(7, "Con O'Neill")], []);
        var rig = WithWatchlistActor();
        rig.Library.TitleCards.Add(FakeLibrary.Card(2, "Chernobyl", TitleKind.Show) with { Facts = facts });
        rig.Search.People = [new PersonCandidate(7, "Con O'Neill", "Acting")];

        await rig.TypeAsync("Con");
        await rig.PauseAsync();

        Assert.Equal("Actor · 1 in library", Assert.Single(rig.Palette.Rows, r => r.IsSelectable).Detail);
    }

    [AvaloniaFact]
    public async Task OnlineArriving_KeepsAnActorChosenWithTheArrows_WhenTheCreditsMerge()
    {
        var rig = WithWatchlistActor();
        rig.Library.LocalSearch = _ => [FakeLibrary.Card(2, "One Day")];
        rig.Search.People = [new PersonCandidate(7, "Con O'Neill", "Acting")];
        rig.Search.Candidates.Add(Severance with { Name = "One Piece" });

        await rig.TypeAsync("One");
        rig.Palette.MoveDownCommand.Execute(null);
        Assert.Equal("Con O'Neill", rig.Palette.Selected?.Text);
        await rig.PauseAsync();

        Assert.Equal("Con O'Neill", rig.Palette.Selected?.Text);
        Assert.Equal("Actor · 1 saved", rig.Palette.Selected?.Detail);
        rig.Palette.OpenSelectedCommand.Execute(null);
        Assert.Equal(7, Assert.Single(rig.BrowseTargets).PersonId);
    }

    [AvaloniaFact]
    public async Task OnlineArriving_KeepsTheRowTheViewerIsOn()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"), FakeLibrary.Card(2, "Dark"));
        rig.Search.Candidates.Add(Matrix);
        await rig.TypeAsync("he");
        rig.Palette.MoveDownCommand.Execute(null);
        Assert.Equal("Dark", rig.Palette.Selected?.Text);

        await rig.PauseAsync();

        Assert.Equal("Dark", rig.Palette.Selected?.Text);
        Assert.Equal(["Movies", "Heat", "Dark", "Online movies", "The Matrix"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task NewKeystroke_CancelsTheSearchInFlight_AndItsAnswerIsDropped()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        var held = new TaskCompletionSource<SearchResults>();
        CancellationToken heldToken = default;
        rig.Search.OnSearch = (query, ct) =>
        {
            if (query != "he") return Task.FromResult(new SearchResults([], [new OnlineResult(Matrix, null)], OnlineState.Ok));
            heldToken = ct;
            return held.Task;
        };

        await rig.TypeAsync("he");
        rig.Clock.Advance(Pause);
        await Ui.WaitUntil(() => rig.Search.Queries.Count == 1); // the first search is out
        var first = rig.Palette.Settled;

        await rig.TypeAsync("hea");
        Assert.True(heldToken.IsCancellationRequested);
        await rig.PauseAsync();
        Assert.Equal(["Movies", "Heat", "Online movies", "The Matrix"], rig.Texts);

        // The cancelled search answers late. Its answer must not replace the newer one.
        held.SetResult(new SearchResults([], [new OnlineResult(Severance, null)], OnlineState.Ok));
        await Ui.WaitUntil(() => first.IsCompleted);

        Assert.Equal(["Movies", "Heat", "Online movies", "The Matrix"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task ASlowLibraryAnswer_NeverReplacesANewerOne()
    {
        var rig = new Rig();
        var release = new ManualResetEventSlim();
        rig.Library.LocalSearch = query =>
        {
            if (query == "he") release.Wait(TimeSpan.FromSeconds(10)); // the first key's answer is slow
            return [FakeLibrary.Card(query == "he" ? 1 : 2, query == "he" ? "Old" : "New")];
        };

        rig.Palette.Query = "he";
        var slow = rig.Palette.LibraryTask;
        rig.Palette.Query = "hea";
        await Ui.WaitUntil(() => rig.Texts.Contains("New"));
        release.Set();
        await Ui.WaitUntil(() => slow.IsCompleted); // the old answer has arrived, and was dropped

        Assert.Equal(["Movies", "New"], rig.Texts);
    }

    [AvaloniaFact]
    public async Task ClearingTheBox_EmptiesThePalette_AndStopsTheSearch()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        await rig.TypeAsync("heat");

        rig.Palette.Query = "";
        rig.Clock.Advance(Pause);
        Ui.Flush();

        Assert.Empty(rig.Palette.Rows);
        Assert.Null(rig.Palette.EmptyText);
        Assert.Empty(rig.Search.Queries);
    }

    [AvaloniaFact]
    public async Task ASearchThatFails_IsLogged_AndLeavesTheLibraryGroup()
    {
        var rig = WithLibrary(FakeLibrary.Card(1, "Heat"));
        rig.Search.OnSearch = (_, _) => throw new InvalidOperationException("boom");

        await rig.TypeAsync("heat");
        rig.Clock.Advance(Pause);
        await Ui.WaitUntil(() => rig.Hub.Recent.Any(e => e.Level == ActivityLevel.Error));

        Assert.Contains(rig.Hub.Recent, e => e.Message.Contains("boom"));
        Assert.Equal(["Movies", "Heat"], rig.Texts);
    }
}
