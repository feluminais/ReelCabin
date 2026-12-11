using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>The page of a show in the library: the episode graph over the viewer's progress, and the list of one season under it.</summary>
public class LibraryEpisodeMapTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public LibraryEpisodeMapTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub);
        _t.Search.Outcome = new(RefreshState.NotDue);
    }

    // Season 1: watched, half way, no file, missing file. Season 2: three episodes, one hidden. Season 3: one.
    private void AddShow(int nextFile = 32)
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark",
            FakeLibrary.Season(2, 1,
                FakeLibrary.Episode(201, 1, 1, "Secrets", 21, watched: true),
                FakeLibrary.Episode(202, 1, 2, "Lies", 22, position: 600),
                FakeLibrary.Episode(203, 1, 3, "Nobody has this", null),
                FakeLibrary.Episode(204, 1, 4, "Gone", 24, missing: true)),
            FakeLibrary.Season(2, 2,
                FakeLibrary.Episode(205, 2, 1, "Beginnings", 31),
                FakeLibrary.Episode(206, 2, 2, "Endings", 32),
                FakeLibrary.Episode(207, 2, 3, "Hidden one", 33, hidden: true)),
            FakeLibrary.Season(2, 3, FakeLibrary.Episode(208, 3, 1, "Last", 41)));
        _library.Next[2] = nextFile;
    }

    private async Task<TitleViewModel> Loaded()
    {
        var page = _t.Page(2);
        await page.RefreshAsync();
        return page;
    }

    [AvaloniaFact]
    public async Task ShowPage_ListsTheSeasonHoldingTheNextEpisode_AndMarksIt()
    {
        AddShow();

        var page = await Loaded();

        Assert.Equal(2, page.ListedSeason!.Number);
        Assert.Equal(["Beginnings", "Endings", "Hidden one"], page.Rows.OfType<EpisodeItem>().Select(e => e.Name));
        Assert.Equal([false, true, false], page.Rows.OfType<EpisodeItem>().Select(e => e.IsNext));
        Assert.Equal(3 * TitleViewModel.RowHeight, page.ListHeight);
    }

    [AvaloniaFact]
    public async Task Graph_ShowsProgress_PerEpisode_AndSeasonsInOrder()
    {
        AddShow();

        var graph = (await Loaded()).Graph!;

        Assert.True(graph.IsLibrary);
        Assert.Equal(GraphMode.Progress, graph.Mode);
        Assert.Equal([1, 2, 3], graph.Seasons.Select(s => s.Number));
        Assert.Equal(
            [EpisodeState.Watched, EpisodeState.Started, EpisodeState.NoFile, EpisodeState.Missing],
            graph.Seasons[0].Episodes.Select(e => e.State));
        Assert.Equal(600 / 2700.0, graph.Seasons[0].Episodes[1].Progress, 3);
        Assert.Equal(EpisodeState.Unwatched, graph.Seasons[1].Episodes[0].State);
        Assert.True(graph.Seasons[1].Episodes[2].Hidden);
        Assert.Equal(2, graph.SelectedSeason);
    }

    [AvaloniaFact]
    public async Task PressingAnEpisodeInTheGraph_ListsItsSeason_AndAsksForTheRow()
    {
        AddShow();
        var page = await Loaded();
        var asked = new List<string>();
        page.ScrollRequested += e => asked.Add(e.Name);

        page.Graph!.Choose(1, 3);

        Assert.Equal(1, page.ListedSeason!.Number);
        Assert.Equal(["Secrets", "Lies", "Nobody has this", "Gone"], page.Rows.OfType<EpisodeItem>().Select(e => e.Name));
        Assert.Equal(["Nobody has this"], asked);
        Assert.Equal(1, page.Graph.SelectedSeason);

        page.Graph.Choose(3, null); // a season's heading: no row to scroll to
        Assert.Equal(3, page.ListedSeason.Number);
        Assert.Single(asked);
    }

    [AvaloniaFact]
    public async Task TheViewersSeason_SurvivesARefresh()
    {
        AddShow();
        var page = await Loaded();
        page.Graph!.Choose(1, null);

        await page.RefreshAsync();

        Assert.Equal(1, page.ListedSeason!.Number); // not back to the season of the next episode
    }

    [AvaloniaFact]
    public async Task SeasonArrows_StepThroughTheSeasons_AndStopAtTheEnds()
    {
        AddShow(nextFile: 21);
        var page = await Loaded();
        var season = page.ListedSeason!;

        Assert.Equal(1, season.Number);
        Assert.False(season.CanPrevious);
        Assert.True(season.CanNext);
        Assert.False(season.PreviousCommand.CanExecute(null));

        season.NextCommand.Execute(null);
        Assert.Equal(2, page.ListedSeason!.Number);
        page.ListedSeason.NextCommand.Execute(null);
        Assert.Equal(3, page.ListedSeason!.Number);
        Assert.False(page.ListedSeason.CanNext);

        page.ListedSeason.PreviousCommand.Execute(null);
        Assert.Equal(2, page.ListedSeason!.Number);
    }

    [AvaloniaFact]
    public async Task SeasonHeader_SaysHowFarTheViewerIs()
    {
        AddShow(nextFile: 21);
        var page = await Loaded();

        Assert.Equal("1 of 3 watched, 1 without a file", page.ListedSeason!.Summary);

        page.Graph!.Choose(2, null);
        Assert.Equal("0 of 3 watched", page.ListedSeason!.Summary);
    }

    [AvaloniaFact]
    public async Task WatchedEpisodeWithNoFile_IsItsOwnState_InTheGraphAndTheList()
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark",
            FakeLibrary.Season(2, 1,
                FakeLibrary.Episode(201, 1, 1, "Secrets", 21, watched: true),
                FakeLibrary.Episode(202, 1, 2, "Lies", null, watched: true),
                FakeLibrary.Episode(203, 1, 3, "Nobody has this", null)));
        _library.Next[2] = 21;

        var page = await Loaded();

        var cells = page.Graph!.Seasons[0].Episodes;
        Assert.Equal([EpisodeState.Watched, EpisodeState.WatchedNoFile, EpisodeState.NoFile], cells.Select(e => e.State));
        Assert.Equal("Watched · No file", cells[1].StatusText);
        Assert.Equal(["Watched", "Watched · No file", "No file"], page.Rows.OfType<EpisodeItem>().Select(e => e.StatusText));
        // The season line counts the files, as before: an episode watched with no file is one of those without.
        Assert.Equal("1 of 1 watched, 2 without a file", page.ListedSeason!.Summary);
    }

    [AvaloniaFact]
    public async Task Rows_SayWhatIsKnown_InOneLineEach()
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark",
            FakeLibrary.Season(2, 1,
                FakeLibrary.Episode(201, 1, 1, "Secrets", 21) with { AirDate = "2017-12-01" },
                FakeLibrary.Episode(202, 1, 2, "Lies", 22) with { AirDate = null, RuntimeMin = null }));
        _library.Next[2] = 21;

        var rows = (await Loaded()).Rows.OfType<EpisodeItem>().ToList();

        Assert.Equal("1 Dec 2017, 45 min", rows[0].Meta);
        Assert.Equal("", rows[1].Meta);
    }

    [AvaloniaFact]
    public async Task WatchingAnEpisode_ChangesItsCell()
    {
        AddShow();
        var page = await Loaded();
        Assert.Equal(EpisodeState.Unwatched, page.Graph!.Seasons[1].Episodes[0].State);

        await page.ListedSeason!.Episodes[0].ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal(EpisodeState.Watched, page.Graph.Seasons[1].Episodes[0].State);
    }

    [AvaloniaFact]
    public async Task Ratings_ArriveInTheBackground_AndBecomeASecondView()
    {
        AddShow();
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Secrets", 50, null, "Plot.", 9.1, 4000, "/s.jpg")]);
        var page = await Loaded();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => graph.HasRatings);

        Assert.True(graph.ShowModes);
        Assert.Equal(GraphMode.Progress, graph.Mode); // loading ratings does not take the view away
        var episode = graph.Seasons[0].Episodes[0];
        Assert.Equal(9.1, episode.Rating);
        Assert.Equal("Plot.", episode.Overview);
        Assert.Equal(EpisodeState.Watched, episode.State);
        Assert.Contains("Watched", episode.Facts);

        graph.ShowRatingsCommand.Execute(null);
        Assert.Equal(GraphMode.Ratings, graph.Mode);
    }

    [AvaloniaFact]
    public async Task Refresh_ReplacesRatingsAlreadyLoadedByTheLibraryPage()
    {
        AddShow();
        _t.Search.Outcome = new(RefreshState.NotDue);
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Secrets", 50, null, Rating: 8.1)]);
        var page = await Loaded();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => !graph.IsLoading);
        Assert.Equal(8.1, graph.Seasons[0].Episodes[0].Rating);

        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Secrets", 50, null, Rating: 9.1)]);
        _t.Search.Outcome = new(RefreshState.Updated);
        await page.RefreshNowCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => !page.Graph!.IsLoading);

        Assert.Equal(9.1, page.Graph!.Seasons[0].Episodes[0].Rating);
        page.Graph.Choose(1, null);
        Assert.Equal(9.1, Assert.Single(page.ListedSeason!.Episodes[0].Ratings).Value);
    }

    [AvaloniaFact]
    public async Task AChangedMatch_LoadsRatingsForTheNewShow()
    {
        AddShow();
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Secrets", 50, null, Rating: 8.1)]);
        _t.Search.Seasons[(456, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Secrets", 50, null, Rating: 9.2)]);
        var page = await Loaded();
        var oldGraph = page.Graph!;
        await Ui.WaitUntil(() => oldGraph.HasRatings);

        _library.Details[2] = _library.Details[2] with { TmdbId = 456 };
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.HasRatings);

        Assert.NotSame(oldGraph, page.Graph);
        Assert.Equal(9.2, page.Graph!.Seasons[0].Episodes[0].Rating);
        Assert.Contains((456, 1), _t.Search.SeasonRequests);
    }

    [AvaloniaFact]
    public async Task Graph_UsesTheVisibleRatingWhenThePreferredSourceIsHidden()
    {
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 1, "Secrets", 50, null, Rating: 9.1, ImdbRating: 9.1, TmdbRating: 8.2, RatingFrom: RatingSource.Imdb)]);
        var graph = new EpisodeGraphViewModel(102, [1], _t.Search, (_, _) => Task.FromResult<string?>(null),
            ratings: new RatingVisibility { Imdb = false });

        await graph.LoadAsync();

        Assert.Equal(8.2, graph.Seasons[0].Episodes[0].Rating);
    }

    [AvaloniaFact]
    public async Task FailedSeasons_KeepTheRatingsViewAvailable_AndExplainTheFailure()
    {
        AddShow(); // TMDB knows none of the seasons
        var page = await Loaded();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => !graph.IsLoading);

        Assert.True(graph.ShowModes);
        Assert.True(graph.ShowStatus);
        Assert.True(graph.ShowRetry);
        Assert.Equal(GraphMode.Progress, graph.Mode);
        Assert.Equal("This season's ratings didn't load", graph.Seasons[0].Episodes[0].RatingNote);
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal("Couldn't load every episode rating for Dark.", entry.Message);
        Assert.Equal("Seasons 1, 2 and 3 didn't load.", entry.Hint);
        Assert.Equal(new ActivityTarget.LibraryTitle(2).Text, Assert.Single(entry.Links!).Target);
    }

    // The library show on a page whose ratings can be edited: IMDb only, the store of a real shell.
    private TitleViewModel EditablePage(ShellStack stack, TitleNavigation? navigation = null, Func<NamePrompt, Task<string?>>? ask = null)
    {
        stack.Settings.Update(s => s with { TmdbKey = "tmdb", OmdbKey = "omdb", Ratings = RatingVisibility.All with { Tmdb = false } });
        var services = _t.Services() with
        {
            Ratings = new RatingSwitches(stack.Settings),
            EpisodeRatings = stack.Services.GetRequiredService<EpisodeRatingStore>(),
            LeadRating = () => RatingSource.Imdb,
            Dialogs = CardDialogs.None with { AskName = ask ?? (_ => Task.FromResult<string?>("8.4")) },
        };
        return new TitleViewModel(2, services, navigation ?? _t.Navigation());
    }

    [AvaloniaFact]
    public async Task MissingRating_CanBeLocatedEditedReopenedAndRestored()
    {
        AddShow();
        using var stack = new ShellStack();
        var store = stack.Services.GetRequiredService<EpisodeRatingStore>();
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 2, "Lies", 45, null, Rating: 7.4)]) { ShowImdbId = "tt3032476" };
        _t.Search.Seasons[(102, 2)] = new SeasonDetails(2, [new EpisodeDetails(2, 1, "Beginnings", 45, null, ImdbRating: 8.0)]);
        _t.Search.Seasons[(102, 3)] = new SeasonDetails(3, [new EpisodeDetails(3, 1, "Last", 45, null, ImdbRating: 8.0)]);
        var guideOpened = 0;
        var nav = _t.Navigation() with { OpenRatingGuide = () => guideOpened++ };
        var page = EditablePage(stack, nav, prompt =>
        {
            Assert.Equal("Edit IMDb rating", prompt.Heading);
            Assert.Equal("S01E02 · Lies", prompt.Hint);
            Assert.NotNull(prompt.Check("10.1"));
            Assert.NotNull(prompt.Check("0"));
            Assert.Null(prompt.Check("8.4"));
            return Task.FromResult<string?>("8.4");
        });
        var opened = new List<string>();
        var targets = new List<ActivityTarget>();
        var activity = new ActivityPanelViewModel(_hub, opened.Add);
        activity.ConnectNavigation(targets.Add);
        var status = new StatusBarViewModel(_hub);

        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => !graph.IsLoading && activity.Entries.Count > 0);

        // The page lists the episode, and Activity holds one entry for the show with its three links.
        Assert.Equal("S01E02", Assert.Single(graph.MissingRatings).EpisodeCode);
        graph.ManualFixCommand.Execute(null);
        Assert.Equal(1, guideOpened);
        var warning = Assert.Single(activity.Entries);
        Assert.Equal("Dark is missing the IMDb rating of S01E02.", warning.Message);
        Assert.Equal(warning.Message, status.Problem);
        Assert.Equal(["Go to show", "IMDb episode list", "Manual fix"], warning.Links.Select(l => l.Label));
        foreach (var link in warning.Links) link.Command.Execute(null);
        Assert.Equal([new ActivityTarget.LibraryTitle(2), new ActivityTarget.Guide(GuidePage.EpisodeRatings)], targets);
        Assert.Equal(["https://www.imdb.com/title/tt3032476/episodes?season=1"], opened);

        // On the page: the link goes to the episode, and its row's menu edits the rating.
        EpisodeItem? found = null;
        page.ScrollRequested += item => found = item;
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 1000, Content = view };
        window.Show();
        Ui.Flush();
        var graphView = Assert.Single(view.GetVisualDescendants().OfType<EpisodeGraphView>());
        Assert.Equal("1 IMDb rating unavailable", graphView.FindControl<TextBlock>("MissingSummary")!.Text);
        Assert.False(graphView.FindControl<ToggleButton>("MissingToggle")!.IsVisible);
        var missingLink = Assert.Single(graphView.FindControl<ScrollViewer>("MissingList")!.GetVisualDescendants().OfType<Button>(),
            b => b.Classes.Contains("textLink"));
        Assert.Equal("S01E02", missingLink.Content);
        Assert.True(missingLink.IsEffectivelyVisible);
        missingLink.Command!.Execute(missingLink.CommandParameter);
        Assert.Equal("Lies", found?.Name);
        Assert.Equal(1, page.ListedSeason!.Number);
        Ui.Flush();
        var row = Assert.Single(view.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("episodeRow") && ReferenceEquals(b.DataContext, found));
        row.RaiseEvent(new ContextRequestedEventArgs());
        Ui.Flush();
        Assert.True(row.ContextMenu!.IsOpen);
        Assert.Equal("Resume", row.ContextMenu.Items.OfType<MenuItem>().First().Header);
        var edit = Assert.Single(row.ContextMenu.Items.OfType<MenuItem>(), i => (string?)i.Header == "Edit rating");
        await ((IAsyncRelayCommand)edit.Command!).ExecuteAsync(null);
        row.ContextMenu.Close();
        Ui.Flush();

        // The edit shows with its pencil in the row, the cell and the card, and the warning is gone from both places.
        Assert.Empty(graph.MissingRatings);
        Assert.False(graphView.FindControl<StackPanel>("MissingPanel")!.IsVisible);
        Assert.Empty(activity.Entries);
        Assert.Null(status.Problem);
        Assert.Equal(new RatingPick(8.4, RatingSource.Imdb, IsEdited: true), Assert.Single(page.ListedSeason.Episodes[1].Ratings));
        Assert.Contains(row.GetVisualDescendants().OfType<RatingLabel>(), label => label.IsEdited && label.Value == 8.4);
        var cell = graph.Seasons[0].Episodes[1];
        Assert.True(Assert.Single(cell.Ratings!).IsEdited);
        graph.Card.Show(cell);
        Assert.True(graph.Card.IsRatingEdited);
        window.Close();

        // Another visit: the edit is still there, and restoring shows what the provider says by then.
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 2, "Lies", 45, null, Rating: 7.4, ImdbRating: 8.6)]);
        var reopened = EditablePage(stack, nav);
        await reopened.RefreshAsync();
        var reopenedGraph = reopened.Graph!;
        await Ui.WaitUntil(() => !reopenedGraph.IsLoading);
        Assert.True(Assert.Single(reopenedGraph.Seasons[0].Episodes[1].Ratings!).IsEdited);
        Assert.Equal(["Edit rating", "Reset rating"], reopenedGraph.RatingMenu(1, 2).Select(e => e.Header));

        var restore = reopenedGraph.RatingMenu(1, 2)[1];
        await restore.Run!();
        Assert.Equal(new RatingPick(8.6, RatingSource.Imdb), Assert.Single(reopenedGraph.Seasons[0].Episodes[1].Ratings!));
        Assert.Equal(["Edit rating"], reopenedGraph.RatingMenu(1, 2).Select(e => e.Header));
        Assert.Empty(store.ForShow(102));
    }

    [AvaloniaFact]
    public async Task ManyMissingRatings_StartAsACount_ThatOpensAListOfBoundedHeight()
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark", FakeLibrary.Season(2, 1,
            Enumerable.Range(1, 80).Select(n => FakeLibrary.Episode(1000 + n, 1, n, $"Episode {n}", 1000 + n)).ToArray()));
        using var stack = new ShellStack();
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1,
            Enumerable.Range(1, 80).Select(n => new EpisodeDetails(1, n, $"Episode {n}", 45, null, Rating: 7.4)).ToList());
        var page = EditablePage(stack, _t.Navigation() with { OpenRatingGuide = () => { } });
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.MissingRatings.Count == 80);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 700, Height = 900, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var graphView = Assert.Single(view.GetVisualDescendants().OfType<EpisodeGraphView>());
            var toggle = graphView.FindControl<ToggleButton>("MissingToggle")!;
            var list = graphView.FindControl<ScrollViewer>("MissingList")!;
            var plots = graphView.FindControl<Grid>("Plots")!;
            Assert.True(toggle.IsEffectivelyVisible);
            Assert.Equal("80 IMDb ratings unavailable", toggle.Content);
            Assert.False(list.IsVisible);
            var collapsed = plots.TranslatePoint(default, graphView)!.Value.Y;

            // The toggle's label and the link beside it read as one line.
            var link = graphView.FindControl<Button>("ManualFixLink")!;
            var label = toggle.GetVisualDescendants().OfType<TextBlock>().First();
            var linkText = link.GetVisualDescendants().OfType<TextBlock>().First();
            var labelMiddle = label.TranslatePoint(new Point(0, label.Bounds.Height / 2), graphView)!.Value.Y;
            var linkMiddle = linkText.TranslatePoint(new Point(0, linkText.Bounds.Height / 2), graphView)!.Value.Y;
            Assert.InRange(Math.Abs(labelMiddle - linkMiddle), 0, 1.5);

            toggle.IsChecked = true;
            Ui.Flush();
            window.UpdateLayout();
            Assert.True(list.IsEffectivelyVisible);
            Assert.Equal(80, list.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("textLink")));
            Assert.InRange(list.Bounds.Height, 1, 96);
            Assert.InRange(plots.TranslatePoint(default, graphView)!.Value.Y - collapsed, 1, 96 + 6);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnEditSavedWhileSeasonsLoad_IsKept_AndShowsOnceItsSeasonArrives()
    {
        AddShow();
        using var stack = new ShellStack();
        var held = new TaskCompletionSource<SeasonDetails?>();
        _t.Search.OnSeason = (_, season, ct) => season == 1 ? held.Task : Task.FromResult<SeasonDetails?>(null);
        var page = EditablePage(stack);
        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => _t.Search.SeasonRequests.Count > 0);
        Assert.True(graph.IsLoading);

        var edit = Assert.Single(graph.RatingMenu(1, 2));
        await edit.Run!();
        Assert.True(graph.IsLoading);
        Assert.Equal(new RatingPick(8.4, RatingSource.Imdb, IsEdited: true), Assert.Single(graph.Seasons[0].Episodes[1].Ratings!));

        held.SetResult(new SeasonDetails(1, [new EpisodeDetails(1, 2, "Lies", 45, null, ImdbRating: 6.1)]));
        await Ui.WaitUntil(() => !graph.IsLoading);

        Assert.Equal(new RatingPick(8.4, RatingSource.Imdb, IsEdited: true), Assert.Single(graph.Seasons[0].Episodes[1].Ratings!));
        Assert.Equal(8.4, stack.Services.GetRequiredService<EpisodeRatingStore>().ForShow(102).Values.Single());
        Assert.True(graph.CanRetry); // seasons 2 and 3 did not load
    }

    [AvaloniaFact]
    public async Task ALoadStoppedWhileItsEditsAreRead_AsksForNoSeason_AndComingBackLoadsThem()
    {
        AddShow();
        using var stack = new ShellStack();
        for (var season = 1; season <= 3; season++)
            _t.Search.Seasons[(102, season)] = new SeasonDetails(season, [new EpisodeDetails(season, 2, "Lies", 45, null, ImdbRating: 6.1)]);
        var page = EditablePage(stack);
        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => graph.IsComplete && !graph.IsLoading);
        _t.Search.SeasonRequests.Clear();

        var reload = graph.ReloadAsync(); // reads the edits on another thread first
        Assert.True(graph.IsLoading);
        page.Closed();
        Assert.False(graph.IsLoading);
        await reload;

        Assert.Empty(_t.Search.SeasonRequests);
        Assert.Null(graph.Status);
        Assert.False(graph.IsLoading);
        Assert.False(graph.ShowRetry);

        page.Opened();
        await Ui.WaitUntil(() => graph.IsComplete && !graph.IsLoading);
        Assert.Equal(3, _t.Search.SeasonRequests.Count);
        Assert.Null(graph.Status);
    }

    [AvaloniaFact]
    public async Task AnEditDroppedElsewhere_ShowsTheProvidersScoreWhenThePageComesBack()
    {
        AddShow();
        using var stack = new ShellStack();
        var store = stack.Services.GetRequiredService<EpisodeRatingStore>();
        store.Set(102, new EpisodeRatingKey(1, 2, RatingSource.Imdb), 8.4);
        for (var season = 1; season <= 3; season++)
            _t.Search.Seasons[(102, season)] = new SeasonDetails(season, [new EpisodeDetails(season, 2, "Lies", 45, null, ImdbRating: 6.1)]);
        var page = EditablePage(stack);
        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => graph.IsComplete && !graph.IsLoading);
        Assert.Equal(8.4, graph.Seasons[0].Episodes[1].Rating);

        page.Closed();
        store.Set(102, new EpisodeRatingKey(1, 2, RatingSource.Imdb), null); // Settings › Edited ratings, after a check
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 2, "Lies", 45, null, ImdbRating: 6.6)]);
        _t.Search.SeasonRequests.Clear();
        page.Opened();
        await Ui.WaitUntil(() => graph.Seasons[0].Episodes[1].Rating == 6.6);
        await Ui.WaitUntil(() => !graph.IsLoading);

        Assert.Equal([(102, 1)], _t.Search.SeasonRequests);
        Assert.Equal(new RatingPick(6.6, RatingSource.Imdb), Assert.Single(graph.Seasons[0].Episodes[1].Ratings!));
    }

    [AvaloniaTheory]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(175)]
    public async Task EpisodeRows_AlignProviderBadges_WithAndWithoutAnEdit(int scale)
    {
        AddShow(nextFile: 21);
        using var stack = new ShellStack();
        stack.Settings.Update(s => s with { OmdbKey = "omdb", Ratings = RatingVisibility.All with { Tmdb = false } });
        var store = stack.Services.GetRequiredService<EpisodeRatingStore>();
        store.Set(102, new EpisodeRatingKey(1, 1, RatingSource.Imdb), 8.8);
        _t.Search.Seasons[(102, 1)] = new(1,
        [
            new EpisodeDetails(1, 1, "Secrets", 45, null, ImdbRating: 8.5),
            new EpisodeDetails(1, 2, "Lies", 45, null, ImdbRating: 10.0),
        ]);
        var page = new TitleViewModel(2, _t.Services() with
        {
            Ratings = new RatingSwitches(stack.Settings),
            EpisodeRatings = store,
            LeadRating = () => RatingSource.Imdb,
        }, _t.Navigation());
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.ListedSeason?.Episodes.Take(2).All(e => e.Ratings.Count > 0) == true);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1200, Height = 1600, Content = view }; // room for every row
        UiSizes.For(new AppSettings { UiSizePercent = scale, GrowWithWindow = false }, 1200).Apply(window.Resources, 1);
        window.Show();
        try
        {
            Ui.Flush();
            var list = view.FindControl<ItemsControl>("List")!;
            var labels = list.GetVisualDescendants().OfType<RatingLabel>().Where(l => l.Value is not null).ToList();
            var edited = Assert.Single(labels, l => l.IsEdited);
            var provider = Assert.Single(labels, l => l.Value == 10);
            var editedBadge = Assert.Single(edited.Children.OfType<Border>(), b => b.Child is not null);
            var providerBadge = Assert.Single(provider.Children.OfType<Border>(), b => b.Child is not null);
            Assert.InRange(Math.Abs(editedBadge.TranslatePoint(default, list)!.Value.X - providerBadge.TranslatePoint(default, list)!.Value.X), 0, 1);
            Assert.InRange(Math.Abs(edited.TranslatePoint(default, list)!.Value.X - provider.TranslatePoint(default, list)!.Value.X), 0, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1200, true)]
    [InlineData(560, false)]
    public async Task EpisodeRows_KeepEachSourceInItsColumn_AndShowNoRatingsWhereTheyDoNotFit(int width, bool fits)
    {
        AddShow(nextFile: 21);
        _t.Search.Seasons[(102, 1)] = new(1,
        [
            new EpisodeDetails(1, 1, "Secrets", 45, null, Rating: 8.5, ImdbRating: 8.5, TmdbRating: 7.1, RatingFrom: RatingSource.Imdb),
            new EpisodeDetails(1, 2, "Lies", 45, null, Rating: 7.2, TmdbRating: 7.2, RatingFrom: RatingSource.Tmdb),
            new EpisodeDetails(1, 3, "Nobody has this", 45, null, Rating: 9.9, ImdbRating: 9.9, RatingFrom: RatingSource.Imdb),
        ]);
        var page = await Loaded();
        await Ui.WaitUntil(() => page.ListedSeason?.Episodes.Take(3).All(e => e.Ratings.Count > 0) == true);
        var episodes = page.ListedSeason!.Episodes;
        Assert.Equal([2, 1, 1, 0], episodes.Select(e => e.Ratings.Count));
        Assert.All(episodes, e => Assert.Equal([RatingSource.Imdb, RatingSource.Tmdb], e.RatingSlots.Select(s => s.Pick.Source)));
        Assert.Equal([false, false, true, false, false, true, true, true], episodes.SelectMany(e => e.RatingSlots.Select(s => s.IsBlank)));

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = width, Height = 1600, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var list = view.FindControl<ItemsControl>("List")!;
            var hosts = list.GetVisualDescendants().OfType<WholeOrNothing>().ToList();
            Assert.Equal(4, hosts.Count);
            if (!fits)
            {
                Assert.All(hosts, host => Assert.Equal(0, host.Bounds.Width));
                return;
            }

            double Left(RatingLabel label) => label.TranslatePoint(default, list)!.Value.X;
            var labels = hosts.Select(h => h.GetVisualDescendants().OfType<RatingLabel>().ToList()).ToList();
            Assert.All(labels, row => Assert.Equal(2, row.Count));
            Assert.All(labels, row => Assert.InRange(Math.Abs(Left(row[0]) - Left(labels[0][0])), 0, 1));
            Assert.All(labels, row => Assert.InRange(Math.Abs(Left(row[1]) - Left(labels[0][1])), 0, 1));
            Assert.Equal([1, 1, 0, 1, 1, 0, 0, 0], labels.SelectMany(row => row.Select(l => l.Opacity)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EpisodePlots_UseOneRowWhenTheyFit_AndOpenTheSamePlaybackMenu()
    {
        AddShow();
        _t.Search.Seasons[(102, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 2, "Lies", 50, null, Rating: 9.1)]);
        var page = await Loaded();
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 1000, Content = view };
        window.Show();
        Ui.Flush();

        var graphView = view.GetVisualDescendants().OfType<EpisodeGraphView>().Single();
        var progress = graphView.FindControl<EpisodeGraph>("ProgressPlot")!;
        var ratings = graphView.FindControl<EpisodeGraph>("Graph")!;
        var ratingsButton = graphView.FindControl<Button>("RatingsButton")!;
        Assert.True(progress.IsVisible);
        Assert.Equal(GraphMode.Ratings, ratings.Mode);
        var progressOrigin = progress.TranslatePoint(default, window)!.Value;
        var ratingsOrigin = ratings.TranslatePoint(default, window)!.Value;
        Assert.True(progressOrigin.X < ratingsOrigin.X);
        Assert.Equal(progressOrigin.Y, ratingsOrigin.Y);
        Assert.False(ratingsButton.IsEffectivelyVisible);

        ContextMenu OpenMenu(EpisodeGraph graph)
        {
            var cell = graph.CellRect(graph.Layout.Columns[0], 1);
            var at = graph.TranslatePoint(cell.Center, window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Ui.Flush();
            Assert.True(graph.ContextMenu!.IsOpen);
            return graph.ContextMenu;
        }

        var progressMenu = OpenMenu(progress);
        Assert.Equal(["Resume", "Play from start", "Mark watched", "Reset progress", "Media info", "Open in File Explorer"],
            progressMenu.Items.OfType<MenuItem>().Select(i => i.Header));
        Assert.Equal(2, page.ListedSeason!.Number);
        progressMenu.Close();

        var ratingsMenu = OpenMenu(ratings);
        var reset = ratingsMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Reset progress"));
        await ((IAsyncRelayCommand)reset.Command!).ExecuteAsync(null);
        ratingsMenu.Close();
        Assert.Equal(EpisodeState.Unwatched, page.Graph!.Seasons[0].Episodes[1].State);

        window.Width = 450;
        Ui.Flush();
        Assert.False(progress.IsVisible);
        Assert.True(ratingsButton.IsEffectivelyVisible);
        Assert.Equal(GraphMode.Progress, ratings.Mode);
        // The switch is two boxed buttons, the one in use filled.
        var progressButton = graphView.FindControl<Button>("ProgressButton")!;
        Assert.All(new[] { progressButton, ratingsButton }, b =>
        {
            Assert.Contains("modeTab", b.Classes);
            Assert.Equal(new Thickness(1), b.BorderThickness);
            Assert.NotNull(b.Background);
            Assert.True(b.Bounds.Height >= 32);
        });
        Assert.Contains("active", progressButton.Classes);
        Assert.DoesNotContain("active", ratingsButton.Classes);
        ratingsButton.Command!.Execute(null);
        Assert.Equal(GraphMode.Ratings, ratings.Mode);
        Assert.Contains("active", ratingsButton.Classes);
        Assert.DoesNotContain("active", progressButton.Classes);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OfflineShow_GetsTheGraph_WithoutAskingTmdb()
    {
        AddShow();
        _library.Details[2] = _library.Details[2] with { Offline = true };

        var page = await Loaded();

        Assert.NotNull(page.Graph);
        Assert.Empty(_t.Search.SeasonRequests);
    }

    [AvaloniaFact]
    public async Task AMovie_HasNoGraphAndNoSeason()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;

        var page = _t.Page(1);
        await page.RefreshAsync();

        Assert.Null(page.Graph);
        Assert.Null(page.ListedSeason);
        Assert.Empty(page.Rows);
    }

    // The bug this page was rebuilt for: rows of different heights made the scroll bar change size as the list scrolled.
    [AvaloniaFact]
    public async Task ScrollingALongSeason_NeverChangesTheScrollExtent_OrTheRowHeight()
    {
        var names = new[] { "Go", "A very long episode name that keeps going and going until it has no more room in its row whatsoever, really", "Mid length name", "x" };
        var episodes = Enumerable.Range(1, 300)
            .Select(i => FakeLibrary.Episode(i, 1, i, names[i % names.Length], 1000 + i, watched: i % 7 == 0, position: i % 5 == 0 ? 300 : 0, hidden: i % 11 == 0))
            .ToArray();
        _library.Details[2] = FakeLibrary.Show(2, "Long runner", FakeLibrary.Season(2, 1, episodes));
        _library.Next[2] = 1005;
        var page = await Loaded();
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().First();
        var list = view.FindControl<ItemsControl>("List")!;

        var extents = new HashSet<double>();
        var heights = new HashSet<double>();
        for (var y = 0.0; y < scroller.Extent.Height; y += 137)
        {
            scroller.Offset = new Vector(0, y);
            Ui.Flush();
            window.UpdateLayout();
            extents.Add(Math.Round(scroller.Extent.Height, 1));
            foreach (var row in list.ItemsPanelRoot!.Children) heights.Add(Math.Round(row.Bounds.Height, 1));
        }

        Assert.Single(extents);
        Assert.Equal([TitleViewModel.RowHeight], heights);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheNameAndBack_ArePinnedToTheTop_OnceTheHeaderHasScrolledOut()
    {
        var episodes = Enumerable.Range(1, 60).Select(i => FakeLibrary.Episode(i, 1, i, $"Episode {i}", 1000 + i)).ToArray();
        _library.Details[2] = FakeLibrary.Show(2, "Long runner", FakeLibrary.Season(2, 1, episodes));
        _library.Next[2] = 1001;
        var page = await Loaded();
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        var scroller = view.FindControl<ScrollViewer>("PageScroller")!;
        var bar = view.FindControl<Border>("PinnedBar")!;
        Assert.False(bar.IsVisible);

        scroller.Offset = new Vector(0, 900);
        Ui.Flush();
        window.UpdateLayout();
        Assert.True(bar.IsVisible);
        Assert.Equal("Long runner", view.FindControl<TextBlock>("PinnedName")!.Text);
        bar.GetVisualDescendants().OfType<Button>().Single().Command!.Execute(null);
        Assert.Equal(1, _t.WentBack);

        // Its line starts and ends with the page's content, in a window wider than the content and in a narrower one.
        foreach (var width in new[] { 1000, 1400 })
        {
            window.Width = width;
            Ui.Flush();
            window.UpdateLayout();
            var line = view.FindControl<Border>("PinnedLine")!;
            var list = view.FindControl<ItemsControl>("List")!;
            Assert.Equal(list.TranslatePoint(default, view)!.Value.X, line.TranslatePoint(default, view)!.Value.X, 0.5);
            Assert.Equal(list.Bounds.Width, line.Bounds.Width, 0.5);
        }

        window.Width = 1000;
        Ui.Flush();
        window.UpdateLayout();

        // A row above the view, brought into it, stops under the bar.
        var row = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("episodeRow"))
            .MinBy(b => b.TranslatePoint(default, view)!.Value.Y)!;
        scroller.Offset = new Vector(0, scroller.Offset.Y + row.TranslatePoint(new Point(0, 30), scroller)!.Value.Y);
        Ui.Flush();
        window.UpdateLayout();
        row.BringIntoView();
        Ui.Flush();
        window.UpdateLayout();
        var barBottom = bar.TranslatePoint(new Point(0, bar.Bounds.Height), view)!.Value.Y;
        Assert.True(row.TranslatePoint(default, view)!.Value.Y >= barBottom - 0.5);

        scroller.Offset = default;
        Ui.Flush();
        window.UpdateLayout();
        Assert.False(bar.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task PressingALateEpisodeInTheGraph_ScrollsTheListToItsRow()
    {
        var episodes = Enumerable.Range(1, 300).Select(i => FakeLibrary.Episode(i, 1, i, $"Episode {i}", 1000 + i)).ToArray();
        _library.Details[2] = FakeLibrary.Show(2, "Long runner", FakeLibrary.Season(2, 1, episodes));
        _library.Next[2] = 1001;
        var page = await Loaded();
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().First();
        var before = scroller.Offset.Y;

        page.Graph!.Choose(1, 250);
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
        window.UpdateLayout();

        var row = view.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "Episode 250");
        Assert.True(scroller.Offset.Y > before + 5000, $"the page scrolled from {before} to {scroller.Offset.Y}");
        Assert.NotNull(row);
        window.Close();
    }
}
