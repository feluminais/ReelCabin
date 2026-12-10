using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Views;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>The episode graph's source picker: Auto, TMDB, IMDb from OMDb, and the IMDb pack.</summary>
public class EpisodeGraphSourceTests
{
    private readonly ActivityHub _hub = new();
    private readonly Titles _t;

    public EpisodeGraphSourceTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(new FakeLibrary(), _hub);
    }

    // Episode 1: both sources, IMDb's from the pack. Episode 2: both, IMDb's from OMDb. Episode 3: TMDB only.
    private void AddSeason(RatingSource lead = RatingSource.Tmdb)
    {
        EpisodeDetails Episode(int number, double tmdb, double? imdb, ImdbOrigin? from)
        {
            var pick = RatingProjection.Pick(tmdb, imdb, lead)!.Value;
            return new EpisodeDetails(1, number, $"Episode {number}", 45, new DateOnly(2020, 1, number), Rating: pick.Value,
                TmdbRating: tmdb, RatingFrom: pick.Source, ImdbRating: imdb, ImdbFrom: from);
        }

        _t.Search.Seasons[(2190, 1)] = new SeasonDetails(1,
        [
            Episode(1, 7.0, 8.0, ImdbOrigin.File),
            Episode(2, 6.0, 9.0, ImdbOrigin.Omdb),
            Episode(3, 5.0, null, null),
        ]);
    }

    private EpisodeGraphViewModel Graph(
        RatingSource lead = RatingSource.Tmdb, GridSources? sources = null, RatingVisibility? ratings = null,
        Action<GridRatings>? open = null, Action<GridRatings>? save = null) =>
        new(2190, [1], _t.Search, (_, _) => Task.FromResult<string?>(null), library: true, ratings, _hub, "South Park")
        {
            LeadRating = lead,
            Sources = sources ?? GridSources.All,
            OpenSourceSettings = open,
            SaveSource = save,
        };

    [AvaloniaFact]
    public async Task RevisionDuringFirstLoad_DiscardsTheLateAnswer()
    {
        AddSeason();
        var graph = Graph();
        var old = _t.Search.Seasons[(2190, 1)];
        var delayed = new TaskCompletionSource<SeasonDetails?>();
        _t.Search.OnSeason = (_, _, _) => delayed.Task;
        var loading = graph.LoadAsync();
        await Ui.WaitUntil(() => _t.Search.SeasonRequests.Count == 1);

        _t.Search.Seasons[(2190, 1)] = old with { Episodes = [old.Episodes[0] with { ImdbRating = 9.5 }] };
        _t.Search.OnSeason = null;
        graph.Follow(GridSources.All, GridRatings.ImdbPack, 1);
        delayed.SetResult(old);
        await loading;
        await Ui.WaitUntil(() => !graph.IsLoading);

        Assert.Equal([9.5], Cells(graph));
        Assert.Equal(2, _t.Search.SeasonRequests.Count);
    }

    [AvaloniaFact]
    public async Task SelectingASourceWithEnter_KeepsFocusOnItsButton()
    {
        AddSeason();
        var graph = Graph();
        await graph.LoadAsync();
        var window = new Window { Content = new EpisodeGraphView { DataContext = graph }, Width = 850, Height = 600 };
        window.Show();
        Ui.Flush();
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "IMDb"));
        Assert.True(button.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Ui.Flush();
        Assert.Equal(GridRatings.Imdb, graph.ShownSource);
        Assert.Contains("active", button.Classes);
        Assert.Same(button, window.FocusManager!.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public async Task MissingLinks_VirtualizeAndReachTheLastEpisode()
    {
        AddSeason();
        var season = _t.Search.Seasons[(2190, 1)];
        var blank = season.Episodes[0] with { ImdbRating = null, TmdbRating = null, Rating = null };
        _t.Search.Seasons[(2190, 1)] = season with
        {
            Episodes = Enumerable.Range(1, 10000).Select(n => blank with { Number = n }).ToArray(),
        };
        var graph = Graph();
        await graph.LoadAsync();
        var view = new EpisodeGraphView { DataContext = graph };
        var window = new Window { Content = view, Width = 850, Height = 600 };
        window.Show();
        Ui.Flush();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        graph.MissingRatingsExpanded = true;
        Ui.Flush();
        window.UpdateLayout();
        var list = view.FindControl<ScrollViewer>("MissingList")!;
        var count = list.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("textLink"));
        TestContext.Current.TestOutputHelper?.WriteLine($"Missing links: {count} buttons in {elapsed.ElapsedMilliseconds} ms");
        Assert.InRange(count, 1, 240);
        list.ScrollToEnd();
        Ui.Flush();
        window.UpdateLayout();
        Assert.Contains(list.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "S01E10000"));
        window.Close();
    }

    private static double?[] Cells(EpisodeGraphViewModel graph) => graph.Seasons[0].Episodes.Select(e => e.Rating).ToArray();

    [AvaloniaFact]
    public async Task EachSource_ShowsOnlyItsOwnScores_AndSaysWhyACellIsEmpty()
    {
        AddSeason();
        var graph = Graph();
        await graph.LoadAsync();

        Assert.Equal([7.0, 6.0, 5.0], Cells(graph));

        graph.Source = GridRatings.Tmdb;
        Assert.Equal([7.0, 6.0, 5.0], Cells(graph));

        graph.Source = GridRatings.Imdb;
        Assert.Equal([null, 9.0, null], Cells(graph));
        Assert.Equal("No IMDb rating from OMDb", graph.Seasons[0].Episodes[0].RatingNote);

        graph.Source = GridRatings.ImdbPack;
        Assert.Equal([8.0, null, null], Cells(graph));
        Assert.Equal("Not in the IMDb pack", graph.Seasons[0].Episodes[1].RatingNote);

        // Empty cells of one source are not missing ratings: Auto still has a score for every episode.
        Assert.Empty(graph.MissingRatings);
        Assert.Empty(_hub.Recent);
    }

    [AvaloniaFact]
    public async Task Auto_MarksACellThatFellBackToTheOtherSource()
    {
        AddSeason(RatingSource.Imdb);
        var graph = Graph(RatingSource.Imdb);
        await graph.LoadAsync();

        Assert.Equal([8.0, 9.0, 5.0], Cells(graph));
        Assert.Equal([false, false, true], graph.Seasons[0].Episodes.Select(e => e.IsFallback));
        Assert.Equal("From TMDB", graph.FallbackLegend);

        graph.Source = GridRatings.Tmdb;
        Assert.All(graph.Seasons[0].Episodes, e => Assert.False(e.IsFallback));
        Assert.Null(graph.FallbackLegend);
    }

    [AvaloniaFact]
    public async Task Auto_NamesTheSourceItLeadsWith()
    {
        string AutoLabel(EpisodeGraphViewModel graph) => graph.SourceOptions.Single(o => o.Value == GridRatings.Auto).Label;

        AddSeason(RatingSource.Imdb);
        Assert.Equal("Auto (TMDB)", AutoLabel(Graph()));
        Assert.Equal("Auto (IMDb pack)", AutoLabel(Graph(RatingSource.Imdb)));
        Assert.Equal("Auto (IMDb)", AutoLabel(Graph(RatingSource.Imdb, new GridSources(Tmdb: true, Omdb: true, Pack: false))));
        Assert.Equal("Auto", AutoLabel(Graph(RatingSource.Imdb, ratings: new RatingVisibility { Tmdb = false, Imdb = false })));

        // What loaded decides: a show the pack rates leads with the pack even where OMDb filled gaps, and one only
        // OMDb rated leads with OMDb whatever this PC has.
        var graph = Graph(RatingSource.Imdb);
        await graph.LoadAsync();
        Assert.Equal("Auto (IMDb pack)", AutoLabel(graph));

        var season = _t.Search.Seasons[(2190, 1)];
        _t.Search.Seasons[(2190, 1)] = season with { Episodes = [.. season.Episodes.Where(e => e.ImdbFrom != ImdbOrigin.File)] };
        graph = Graph(RatingSource.Imdb);
        await graph.LoadAsync();
        Assert.Equal("Auto (IMDb)", AutoLabel(graph));
    }

    [AvaloniaFact]
    public async Task TheHoverCard_SaysWhereEachScoreCameFrom()
    {
        AddSeason();
        var graph = Graph();
        await graph.LoadAsync();

        graph.Card.Show(graph.Seasons[0].Episodes[0]);
        Assert.Equal(["TMDB API", "IMDb pack"], graph.Card.Ratings.Select(r => r.Origin));

        graph.Card.Show(graph.Seasons[0].Episodes[1]);
        Assert.Equal(["TMDB API", "OMDb API"], graph.Card.Ratings.Select(r => r.Origin));
        Assert.Equal("Edited", CardRating.OriginOf(new RatingPick(8, RatingSource.Imdb, IsEdited: true), imdbFromFile: true));
    }

    [AvaloniaFact]
    public async Task ASourceThisPcHasNotSetUp_OpensSettings_AndKeepsTheCellsAsTheyWere()
    {
        AddSeason();
        var opened = new List<GridRatings>();
        var saved = new List<GridRatings>();
        var graph = Graph(sources: new GridSources(Tmdb: true, Omdb: true, Pack: false), open: opened.Add, save: saved.Add);
        await graph.LoadAsync();

        var pack = graph.SourceOptions.Single(o => o.Value == GridRatings.ImdbPack);
        Assert.False(pack.IsAvailable);
        Assert.Equal("Download the IMDb pack in Settings", pack.Tip);
        graph.PickSourceCommand.Execute(pack);

        Assert.Equal([GridRatings.ImdbPack], opened);
        Assert.Equal(GridRatings.Auto, graph.Source);
        Assert.Empty(saved);

        graph.PickSourceCommand.Execute(graph.SourceOptions.Single(o => o.Value == GridRatings.Imdb));
        Assert.Equal(GridRatings.Imdb, graph.Source);
        Assert.Equal([GridRatings.Imdb], saved);
        Assert.True(graph.SourceOptions.Single(o => o.Value == GridRatings.Imdb).IsSelected);
    }

    [AvaloniaFact]
    public async Task ASavedSourceThatIsNoLongerSetUp_ShowsAuto()
    {
        AddSeason();
        var graph = Graph(sources: new GridSources(Tmdb: true, Omdb: false, Pack: false));
        graph.Source = GridRatings.ImdbPack;
        await graph.LoadAsync();

        Assert.Equal(GridRatings.Auto, graph.ShownSource);
        Assert.Equal(GridRatings.Auto, Assert.Single(graph.SourceOptions, o => o.IsSelected).Value);
        Assert.Equal([7.0, 6.0, 5.0], Cells(graph));

        graph.Follow(GridSources.All, GridRatings.ImdbPack, dataRevision: 0); // the pack was downloaded meanwhile
        Assert.Equal([8.0, null, null], Cells(graph));
    }

    // A show keyed by its IMDb number was found through OMDb. TMDB answers for it once a TMDB key found it there.
    [AvaloniaTheory]
    [InlineData(TitleSource.Tmdb, new[] { "Auto", "IMDb", "TMDB", "IMDb pack" })]
    [InlineData(TitleSource.Omdb, new[] { "Auto", "IMDb", "IMDb pack" })]
    [InlineData(TitleSource.None, new[] { "Auto", "IMDb", "IMDb pack" })]
    public async Task AShowKeyedByItsImdbNumber_IsOfferedTmdb_OnceTmdbAnswersItsSeasons(TitleSource from, string[] offered)
    {
        _t.Search.Seasons[(-944947, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 1, "Winter Is Coming", 60, new DateOnly(2011, 4, 17), Rating: 8.0, TmdbRating: 8.0, RatingFrom: RatingSource.Tmdb)])
        {
            From = from,
        };
        var graph = new EpisodeGraphViewModel(-944947, [1], _t.Search, (_, _) => Task.FromResult<string?>(null), library: true, hub: _hub);

        var before = graph.SourceOptions.ToList();
        Assert.Equal(["Auto", "IMDb", "IMDb pack"], before.Select(o => GridSourceOption.LabelOf(o.Value)));
        await graph.LoadAsync();

        Assert.Equal(offered, graph.SourceOptions.Select(o => GridSourceOption.LabelOf(o.Value)));
        Assert.All(before, option => Assert.Contains(option, graph.SourceOptions)); // the same objects: the picker keeps its focus
    }

    // The switches in Settings say what cards and the Auto view show. The graph still offers every source.
    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ASourceWhoseRatingsAreSwitchedOff_IsStillOffered(bool tmdb, bool imdb)
    {
        var graph = Graph(ratings: new RatingVisibility { Tmdb = tmdb, Imdb = imdb });

        Assert.Equal(["Auto", "IMDb", "TMDB", "IMDb pack"], graph.SourceOptions.Select(o => GridSourceOption.LabelOf(o.Value)));
    }

    [AvaloniaFact]
    public async Task APickedSource_ShowsItsScores_WithItsRatingsSwitchedOff()
    {
        AddSeason();
        var graph = Graph(ratings: new RatingVisibility { Imdb = false });
        graph.Source = GridRatings.ImdbPack;
        await graph.LoadAsync();

        Assert.Equal(GridRatings.ImdbPack, graph.ShownSource);
        Assert.Equal([8.0, null, null], Cells(graph));
        Assert.Equal("Not in the IMDb pack", graph.Seasons[0].Episodes[1].RatingNote);
        // The rows under the graph follow the switches, as cards do.
        Assert.All(graph.RatingsForSeason(1).Values, row => Assert.DoesNotContain(row, r => r.Source == RatingSource.Imdb));

        graph.Source = GridRatings.Auto;
        Assert.Equal([7.0, 6.0, 5.0], Cells(graph));
        Assert.All(graph.Seasons[0].Episodes, e => Assert.DoesNotContain(e.Ratings!, r => r.Source == RatingSource.Imdb));
    }

    [AvaloniaFact]
    public void WithBothSwitchesOff_APickedSourceShowsNothing()
    {
        AddSeason();
        var graph = Graph(ratings: new RatingVisibility { Tmdb = false, Imdb = false });
        graph.Source = GridRatings.ImdbPack;

        Assert.False(graph.ShowModes);
    }

    // The pack answers a season it rates, so OMDb's own scores are asked for only while the IMDb view is shown.
    private void AddSeasonWithOmdbScores()
    {
        AddSeason();
        var plain = _t.Search.Seasons[(2190, 1)];
        _t.Search.SeasonsWithOmdb[(2190, 1)] = plain with
        {
            Episodes = [plain.Episodes[0] with { OmdbRating = 8.3, OmdbVotes = 500 }, plain.Episodes[1], plain.Episodes[2]],
        };
    }

    [AvaloniaFact]
    public async Task PickingImdb_AsksForOmdbsScores_AndShowsThemWhereThePackLeads()
    {
        AddSeasonWithOmdbScores();
        var graph = Graph();
        await graph.LoadAsync();
        Assert.Empty(_t.Search.OmdbScoreRequests); // Auto costs OMDb nothing

        graph.PickSourceCommand.Execute(graph.SourceOptions.Single(o => o.Value == GridRatings.Imdb));
        await Ui.WaitUntil(() => !graph.IsLoading && Cells(graph)[0] is not null);

        Assert.Equal([(2190, 1)], _t.Search.OmdbScoreRequests);
        Assert.Equal([8.3, 9.0, null], Cells(graph));
        Assert.Equal(500, graph.Seasons[0].Episodes[0].VoteCount);
        graph.Card.Show(graph.Seasons[0].Episodes[0]);
        Assert.Equal(["TMDB API", "OMDb API"], graph.Card.Ratings.Select(r => r.Origin));

        graph.Source = GridRatings.ImdbPack;
        Assert.Equal([8.0, null, null], Cells(graph));
        graph.Card.Show(graph.Seasons[0].Episodes[0]);
        Assert.Equal(["TMDB API", "IMDb pack"], graph.Card.Ratings.Select(r => r.Origin));

        graph.Source = GridRatings.Imdb;
        Assert.Equal([8.3, 9.0, null], Cells(graph));
        Assert.Single(_t.Search.OmdbScoreRequests); // the seasons here already came with them
    }

    [AvaloniaFact]
    public async Task AGraphOpenedOnImdb_AsksForOmdbsScoresWithEachSeason()
    {
        AddSeasonWithOmdbScores();
        var graph = Graph();
        graph.Source = GridRatings.Imdb;
        await graph.LoadAsync();

        Assert.Equal([(2190, 1)], _t.Search.SeasonRequests);
        Assert.Equal([(2190, 1)], _t.Search.OmdbScoreRequests);
        Assert.Equal([8.3, 9.0, null], Cells(graph));
    }

    [AvaloniaFact]
    public async Task ImdbChosenInSettings_AsksForOmdbsScoresOfTheSeasonsAlreadyHere()
    {
        AddSeasonWithOmdbScores();
        var graph = Graph();
        graph.Follow(GridSources.All, GridRatings.Auto, dataRevision: 0);
        await graph.LoadAsync();

        graph.Follow(GridSources.All, GridRatings.Imdb, dataRevision: 0);
        await Ui.WaitUntil(() => !graph.IsLoading && Cells(graph)[0] is not null);

        Assert.Equal([(2190, 1)], _t.Search.OmdbScoreRequests);
        Assert.Equal([8.3, 9.0, null], Cells(graph));
    }

    [AvaloniaFact]
    public async Task OmdbScoresThatDidNotCome_AreReported_WithImdbRatingsSwitchedOff()
    {
        AddSeason();
        _t.Search.SeasonsWithOmdb[(2190, 1)] = _t.Search.Seasons[(2190, 1)] with { RatingsIssue = SeasonRatingsIssue.ImdbUnavailable };
        var graph = Graph(ratings: new RatingVisibility { Imdb = false });
        graph.Source = GridRatings.Imdb;
        await graph.LoadAsync();

        Assert.Equal("Some ratings didn't load", graph.Status);
        Assert.True(graph.CanRetry);
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal("Couldn't load every episode rating for South Park.", entry.Message);
        Assert.Equal("Season 1 came without IMDb ratings.", entry.Hint);
    }

    [AvaloniaFact]
    public async Task StoredRatingsThatChanged_LoadTheSeasonsAgain_AndTheMissingCountFollows()
    {
        _t.Search.Seasons[(2190, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Cartman", 22, new DateOnly(1997, 8, 13), Rating: 8.0)]);
        var graph = Graph(RatingSource.Imdb, ratings: RatingVisibility.All with { Tmdb = false },
            sources: new GridSources(Tmdb: true, Omdb: false, Pack: true));
        graph.Follow(new GridSources(Tmdb: true, Omdb: false, Pack: true), GridRatings.Auto, dataRevision: 1);
        await graph.LoadAsync();
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal("The IMDb pack has no rating.", entry.Hint);

        // The pack loaded and gave the episode its score.
        _t.Search.Seasons[(2190, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 1, "Cartman", 22, new DateOnly(1997, 8, 13), ImdbRating: 8.6, ImdbFrom: ImdbOrigin.File)]);
        _t.Search.SeasonRequests.Clear();
        graph.Follow(new GridSources(Tmdb: true, Omdb: false, Pack: true), GridRatings.Auto, dataRevision: 2);
        await Ui.WaitUntil(() => !graph.IsLoading && graph.Seasons[0].Episodes[0].Rating is not null);

        Assert.Equal([(2190, 1)], _t.Search.SeasonRequests);
        Assert.Equal(8.6, graph.Seasons[0].Episodes[0].Rating);
        Assert.Empty(graph.MissingRatings);
        Assert.Empty(_hub.Recent);

        graph.Follow(new GridSources(Tmdb: true, Omdb: false, Pack: true), GridRatings.Auto, dataRevision: 2);
        Assert.Single(_t.Search.SeasonRequests); // the same data: nothing to load
    }
}
