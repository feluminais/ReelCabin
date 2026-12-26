using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

public class EpisodeGraphTests
{
    private readonly ActivityHub _hub = new();
    private readonly Titles _t;

    public EpisodeGraphTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(new FakeLibrary(), _hub);
    }

    private static SeasonDetails Season(int number, int episodes, Func<int, double?>? rating = null) =>
        new(number, Enumerable.Range(1, episodes)
            .Select(i => new EpisodeDetails(number, i, $"Episode {i}", 24, null, $"Plot of {number}x{i}.", rating?.Invoke(i) ?? 7.5, 100 + i, $"/s{number}{i}.jpg"))
            .ToList());

    private static TitleDetails Show(int tmdbId, params int[] seasons) =>
        new(tmdbId, TitleKind.Show, "Dark", 2017, null, "A town.", 8.0, "/p.jpg", 60, seasons);

    // One Piece uses continuous episode numbers across 23 seasons.
    private static readonly int[] OnePiece = [61, 16, 14, 39, 13, 52, 33, 35, 73, 45, 26, 14, 101, 58, 62, 50, 56, 55, 74, 14, 197, 67, 25];

    private void AddSeasons(int tmdbId, params int[] episodeCounts)
    {
        for (var i = 0; i < episodeCounts.Length; i++) _t.Search.Seasons[(tmdbId, i + 1)] = Season(i + 1, episodeCounts[i], e => 5 + (e % 50) / 10.0);
    }

    // ---- Layout ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SplitSeason_HasOneClickableHeadingAcrossItsColumns(bool labels)
    {
        var m = GraphMetrics.Compact with { MaxRows = 12 };
        var layout = GraphLayout.Compute([25, 12, 22, 28], 980, m, labels);
        Assert.Equal([0, 1, 2, 3], layout.Headers.Select(h => h.Season));
        foreach (var (season, bounds) in layout.Headers)
        {
            var group = layout.Columns.Where(c => c.Season == season).ToList();
            Assert.Equal(group[0].CellsX, bounds.Left);
            Assert.Equal(group[^1].CellsX + m.CellWidth, bounds.Right);
            Assert.Equal(season, layout.HitTestHeader(bounds.Center));
            Assert.Null(layout.HitTestHeader(new Point(bounds.Right + 1, bounds.Center.Y)));
        }

        var wrapped = GraphLayout.Compute([100], 160, m, labels);
        var heading = Assert.Single(wrapped.Headers);
        Assert.True(heading.Bounds.Right <= 160);
        Assert.Null(wrapped.HitTestHeader(new Point(wrapped.Columns[^1].CellsX + 1, wrapped.Columns[^1].Top - 1)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SplitSeason_LeavesSpaceOnlyBetweenSeasonsAndWrapsWithoutAnIndent(bool labels)
    {
        var m = GraphMetrics.Compact with { MaxRows = 22 };
        int[] counts = [25, 12, 22, 28];
        var layout = GraphLayout.Compute(counts, 980, m, labels);
        Assert.Equal([0, 0, 1, 2, 3, 3], layout.Columns.Select(c => c.Season));
        double Left(GraphLayout.Column c) => c.CellsX - (c.Rail ? m.RailWidth + m.Gap : 0);
        for (var i = 1; i < layout.Columns.Count; i++)
        {
            var previous = layout.Columns[i - 1];
            var current = layout.Columns[i];
            var gap = Left(current) - previous.CellsX - m.CellWidth;
            if (previous.Season == current.Season) Assert.Equal(m.Gap, gap);
            else Assert.True(gap > m.Gap);
        }

        var width = layout.Columns[2].CellsX + m.CellWidth - 1;
        var wrapped = GraphLayout.Compute(counts, width, m, labels);
        Assert.True(wrapped.Size.Width <= width);
        Assert.True(wrapped.Columns[2].Top > wrapped.Columns[1].Top);
        Assert.Equal(0, Left(wrapped.Columns[2]));

        var tight = GraphLayout.Compute(counts, layout.Size.Width - 1, m, labels);
        Assert.True(tight.Columns[4].Top > tight.Columns[3].Top);
        Assert.Equal(tight.Columns[4].Top, tight.Columns[5].Top);
    }

    [Fact]
    public void Layout_SeasonsSideBySide_OnlyTheFirstColumnHasEpisodeLabels()
    {
        var layout = GraphLayout.Compute([10, 10, 10], 980);

        Assert.Equal([true, false, false], layout.Columns.Select(c => c.Rail));
        Assert.Equal([0, 1, 2], layout.Columns.Select(c => c.Season));
        var m = GraphMetrics.Regular;
        Assert.Equal(m.HeaderHeight + 10 * m.Pitch - m.Gap, layout.Size.Height);
    }

    [Fact]
    public void Layout_WithoutLabels_NoColumnHasARail_AndTheCellsMoveLeft()
    {
        var withLabels = GraphLayout.Compute([5, 130], 2000);
        var without = GraphLayout.Compute([5, 130], 2000, labels: false);

        Assert.All(without.Columns, c => Assert.False(c.Rail));
        Assert.Equal(0, without.Columns[0].CellsX);
        Assert.True(without.Size.Width < withLabels.Size.Width);
    }

    [Fact]
    public void Layout_ASeasonLongerThanTheCap_ContinuesInAnotherColumnWithItsOwnLabels()
    {
        var layout = GraphLayout.Compute([5, 130, 5], 2000);
        Assert.Equal(44, layout.Columns[0].LabelCount);

        Assert.Equal(
            [(0, 0, 5, true), (1, 0, 44, false), (1, 44, 43, true), (1, 87, 43, true), (2, 0, 5, true)],
            layout.Columns.Select(c => (c.Season, c.Start, c.Count, c.Rail)));
    }

    [Fact]
    public void SparseAndFourDigitEpisodes_HaveTheirOwnLabelsAndFitANarrowPlot()
    {
        var seasons = new[]
        {
            new GraphSeason(1, [new GraphEpisode(1, 1, "Pilot", null, 0, null, null)]),
            new GraphSeason(23, [new GraphEpisode(23, 1156, "Return", null, 0, null, null),
                new GraphEpisode(23, 1180, "Finale", null, 0, null, null)]),
        };
        var layout = GraphLayout.ForSeasons(seasons, 160, GraphMetrics.Compact, labels: true);
        Assert.True(layout.Size.Width <= 160);
        Assert.True(layout.Metrics.RailWidth >= 42);
        Assert.All(layout.Columns, c => Assert.True(c.Rail));
        Assert.Equal((1, 1), layout.HitTest(layout.CellRect(layout.Columns[1], 1).Center));
    }

    [Fact]
    public void Layout_WrapsIntoBandsInsteadOfGrowingWider()
    {
        var layout = GraphLayout.Compute(Enumerable.Repeat(10, 30).ToList(), 600);

        Assert.True(layout.Size.Width <= 600);
        var bands = layout.Columns.Select(c => c.Top).Distinct().ToList();
        Assert.True(bands.Count > 1);
        Assert.All(layout.Columns.Where(c => c.Top == bands[1]).Take(1), c => Assert.True(c.Rail)); // a band starts with labels
    }

    [Fact]
    public void Layout_OneSeasonOfAThousandAndAHalfEpisodes_StaysInsideTheWidth()
    {
        var layout = GraphLayout.Compute([1500], 980);

        Assert.Equal(25, layout.Columns.Count);
        Assert.True(layout.Size.Width <= 980);
        var m = GraphMetrics.Regular;
        Assert.True(layout.Size.Height < 6 * (m.HeaderHeight + m.MaxRows * m.Pitch));
    }

    [Fact]
    public void Layout_Empty_HasNoSize()
    {
        Assert.Equal(default, GraphLayout.Compute([], 980).Size);
        Assert.Equal(default, GraphLayout.Compute([0, 0], 980).Size);
    }

    [Fact]
    public void HitTest_FindsEveryCellOfALongShow_AndNothingInTheGaps()
    {
        var layout = GraphLayout.Compute(OnePiece, 980);

        var hits = 0;
        foreach (var column in layout.Columns)
        {
            for (var row = 0; row < column.Count; row++)
            {
                var rect = layout.CellRect(column, row);
                Assert.Equal((column.Season, column.Start + row), layout.HitTest(rect.Center));
                Assert.Null(layout.HitTest(new Point(rect.Center.X, rect.Bottom + layout.Metrics.Gap / 2)));
                hits++;
            }
        }

        Assert.Equal(OnePiece.Sum(), hits);
        Assert.True(layout.Size.Width <= 980);
    }

    [Theory]
    [InlineData(3.0, "#6B3FA0")]
    [InlineData(5.0, "#E5483B")]
    [InlineData(6.5, "#F29B1D")]
    [InlineData(7.5, "#F4CF40")]
    [InlineData(8.5, "#2BB567")]
    [InlineData(9.85, "#1E96F0")]
    [InlineData(1.0, "#6B3FA0")]
    [InlineData(10.0, "#1E96F0")]
    public void RatingColors_HitEachBandAtItsMiddle(double rating, string color) =>
        Assert.Equal(Color.Parse(color), RatingColors.At(rating));

    [Fact]
    public void RatingColors_StepATenthByALittle()
    {
        // 7.9 and 8.0 used to fall either side of a yellow/green split.
        var (a, b) = (RatingColors.At(7.9), RatingColors.At(8.0));
        Assert.True(Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 40);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(7.5, true)]
    [InlineData(8.5, true)]
    [InlineData(5.0, true)]
    [InlineData(4.0, false)]
    [InlineData(9.35, false)]
    [InlineData(9.85, true)]
    public void RatingColors_PickReadableText(double? rating, bool dark) => Assert.Equal(dark, RatingColors.DarkText(rating));

    [Fact]
    public void Episode_ColoursByTheNumberItShows()
    {
        var episode = new GraphEpisode(1, 1, "A", 9.66, 10, null, null); // shown as 9.7

        Assert.Equal("9.7", episode.RatingText);
        Assert.Equal(9.7, episode.RoundedRating);
        Assert.Equal("?", new GraphEpisode(1, 1, "A", null, 0, null, null).RatingText);
        Assert.Equal("Season 3 Episode 5", new GraphEpisode(3, 5, "A", 8.2, 1387, null, null).Subtitle);
        Assert.Equal("1,387 votes", new GraphEpisode(3, 5, "A", 8.2, 1387, null, null).Facts);
        Assert.Equal("1 vote", new GraphEpisode(3, 5, "A", 8.2, 1, null, null).Facts);
        Assert.Equal("Watched, 2021-03-12, 24 min", new GraphEpisode(1, 1, "A", null, 0, null, null, EpisodeState.Watched, 0, false, 24, "2021-03-12", "Watched").Facts);
    }

    // ---- The page ----

    [AvaloniaFact]
    public async Task OnlineShow_GetsTheGraphUnderItsHeader_SeasonsInOrder_WithoutSpecials()
    {
        _t.Search.Details = Show(1399, 0, 1, 2, 3);
        AddSeasons(1399, 6, 4, 8);
        var page = _t.OnlinePage(1399, TitleKind.Show);

        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => graph.IsComplete);

        Assert.Empty(page.Rows); // the graph sits above the list, not in it
        Assert.Equal([1, 2, 3], graph.Seasons.Select(s => s.Number));
        Assert.Equal([6, 4, 8], graph.Seasons.Select(s => s.Episodes.Count));
        Assert.DoesNotContain(_t.Search.SeasonRequests, r => r.Season == 0);
        Assert.Null(graph.Status);
        Assert.False(graph.IsLoading);
    }

    [AvaloniaFact]
    public async Task OnlineMovie_AndLibraryTitles_HaveNoGraph()
    {
        _t.Search.Details = new TitleDetails(603, TitleKind.Movie, "The Matrix", 1999, null, "x", 8.2, "/m.jpg", 136, []);
        var movie = _t.OnlinePage(603, TitleKind.Movie);
        await movie.RefreshAsync();

        Assert.Null(movie.Graph);
        Assert.Empty(movie.Rows);
        Assert.Empty(_t.Search.SeasonRequests);
    }

    [AvaloniaFact]
    public async Task ASeasonThatFails_IsReported_AndRetryAsksOnlyForIt()
    {
        _t.Search.Details = Show(1399, 1, 2, 3);
        AddSeasons(1399, 6, 4, 8);
        _t.Search.Seasons.Remove((1399, 2));
        var page = _t.OnlinePage(1399, TitleKind.Show);
        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => !graph.IsLoading);

        Assert.Equal("1 season didn't load", graph.Status);
        Assert.True(graph.ShowRetry);
        Assert.Equal([1, 3], graph.Seasons.Select(s => s.Number));

        _t.Search.SeasonRequests.Clear();
        _t.Search.Seasons[(1399, 2)] = Season(2, 4);
        await graph.LoadCommand.ExecuteAsync(null);

        Assert.Equal([(1399, 2)], _t.Search.SeasonRequests);
        Assert.Equal([1, 2, 3], graph.Seasons.Select(s => s.Number));
        Assert.Null(graph.Status);
        Assert.False(graph.ShowRetry);
    }

    private static readonly RatingVisibility ImdbOnly = RatingVisibility.All with { Tmdb = false };

    // A library show's graph by default: only those report missing ratings to Activity.
    private EpisodeGraphViewModel Graph(int tmdbId, int[] seasons, RatingVisibility? ratings = null, string? name = null, bool library = true) =>
        new(tmdbId, seasons, _t.Search, (_, _) => Task.FromResult<string?>(null), library, ratings, _hub, name);

    [AvaloniaFact]
    public async Task ImdbOnly_ExplainsAndLogsAnEpisodeWithOnlyATmdbScore()
    {
        _t.Search.Seasons[(60059, 2)] = new SeasonDetails(2,
            [new EpisodeDetails(2, 6, "Bali Ha'i", 46, null, Rating: 8.0)]);
        var graph = Graph(60059, [2], ImdbOnly, "Better Call Saul");

        await graph.LoadAsync();

        var episode = Assert.Single(Assert.Single(graph.Seasons).Episodes);
        Assert.Null(episode.Rating);
        Assert.Equal("IMDb rating unavailable", episode.RatingNote);
        Assert.Equal("1 IMDb rating unavailable", graph.MissingRatingsSummary);
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.Equal("Better Call Saul is missing the IMDb rating of S02E06.", entry.Message);
    }

    [AvaloniaTheory]
    [InlineData(true, false, 8.0, null, true, "IMDb ratings didn't load")]
    [InlineData(true, false, null, null, false, "IMDb rating unavailable")]
    [InlineData(true, true, null, null, false, "IMDb and TMDB ratings unavailable")]
    [InlineData(false, true, null, 8.8, false, "TMDB rating unavailable")]
    [InlineData(false, false, 8.0, 8.8, false, "Ratings hidden in Settings")]
    public async Task ABlankCell_SaysWhy(bool imdb, bool tmdb, double? tmdbScore, double? imdbScore, bool imdbFailed, string note)
    {
        _t.Search.Seasons[(60059, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 1, "Uno", 46, null, Rating: tmdbScore, ImdbRating: imdbScore)])
        {
            RatingsIssue = imdbFailed ? SeasonRatingsIssue.ImdbUnavailable : null,
        };
        var graph = Graph(60059, [1], new RatingVisibility { Imdb = imdb, Tmdb = tmdb });

        await graph.LoadAsync();

        var cell = graph.Seasons[0].Episodes[0];
        Assert.Null(cell.Rating);
        Assert.Equal(note, cell.RatingNote);
    }

    [AvaloniaFact]
    public async Task ASeasonThatFailed_AndAnEpisodeNotAiredYet_SayWhyTheyAreBlank()
    {
        var nextYear = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1);
        _t.Search.Seasons[(60059, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Uno", 46, nextYear)]);
        var online = Graph(60059, [1]);
        await online.LoadAsync();
        Assert.Equal($"Airs {nextYear.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}", online.Seasons[0].Episodes[0].RatingNote);
        Assert.Equal("TBR", online.Seasons[0].Episodes[0].RatingText);
        Assert.Empty(online.MissingRatings);

        var library = new EpisodeGraphViewModel(60059, [2], _t.Search, (_, _) => Task.FromResult<string?>(null), library: true, hub: _hub);
        library.SetLibrary([new LibrarySeason(2, [new LibraryEpisode(1, "Switch", null, 46, false, EpisodeState.Unwatched, 0, "")])]);
        Assert.Equal("Ratings are loading", library.Seasons[0].Episodes[0].RatingNote);
        await library.LoadAsync();
        Assert.Equal("This season's ratings didn't load", library.Seasons[0].Episodes[0].RatingNote);
    }

    [AvaloniaFact]
    public async Task ReopeningAShow_DoesNotDuplicateTheActivityWarning()
    {
        _t.Search.Seasons[(60059, 4)] = new SeasonDetails(4,
            [new EpisodeDetails(4, 1, "Smoke", 49, null, Rating: 8.0)]) { ShowImdbId = "tt3032476" };
        var opened = new List<string>();
        var activity = new ActivityPanelViewModel(_hub, opened.Add);
        var status = new StatusBarViewModel(_hub);

        for (var i = 0; i < 2; i++)
        {
            var graph = Graph(60059, [4], ImdbOnly, "Better Call Saul");
            await graph.LoadAsync();
            Assert.Equal("S04E01", Assert.Single(graph.MissingRatings).EpisodeCode);
        }

        Ui.Flush();
        var entry = Assert.Single(activity.Entries);
        Assert.Equal(["Go to show", "IMDb episode list"], entry.Links.Select(l => l.Label));
        entry.Links[1].Command.Execute(null);
        Assert.Equal(["https://www.imdb.com/title/tt3032476/episodes?season=4"], opened);
        Assert.Equal(entry.Message, status.Problem);
    }

    [AvaloniaFact]
    public async Task AShowMissingSixtyRatings_IsOneActivityEntry_ThatFollowsTheCount_AndLeavesWhenTheyArrive()
    {
        for (var season = 1; season <= 3; season++) _t.Search.Seasons[(2190, season)] = Season(season, 20);
        var activity = new ActivityPanelViewModel(_hub);
        var status = new StatusBarViewModel(_hub);
        _hub.Log(ActivityLevel.Info, "before");
        var graph = Graph(2190, [1, 2, 3], ImdbOnly, "South Park");

        await graph.LoadAsync();
        _hub.Log(ActivityLevel.Info, "after");
        Ui.Flush();

        Assert.Equal(60, graph.MissingRatings.Count);
        Assert.True(graph.HasManyMissingRatings);
        Assert.False(graph.ShowMissingRatingLinks); // a count until the viewer opens it
        Assert.Equal("60 IMDb ratings unavailable", graph.MissingRatingsSummary);
        Assert.Equal(["before", "South Park is missing 60 IMDb episode ratings.", "after"], activity.Entries.Select(e => e.Message));
        Assert.Equal("South Park is missing 60 IMDb episode ratings.", status.Problem);

        // Season 3 now has its scores: the entry stays where it is and says 40.
        _t.Search.Seasons[(2190, 3)] = WithImdb(Season(3, 20));
        await graph.ReloadAsync();
        Ui.Flush();
        Assert.Equal(["before", "South Park is missing 40 IMDb episode ratings.", "after"], activity.Entries.Select(e => e.Message));
        Assert.Equal("South Park is missing 40 IMDb episode ratings.", status.Problem);
        Assert.Equal(3, _hub.Recent.Count);

        for (var season = 1; season <= 2; season++) _t.Search.Seasons[(2190, season)] = WithImdb(Season(season, 20));
        await graph.ReloadAsync();
        Ui.Flush();
        Assert.Equal(["before", "after"], activity.Entries.Select(e => e.Message));
        Assert.Null(status.Problem);
        Assert.Empty(graph.MissingRatings);
    }

    [AvaloniaFact]
    public async Task AnEpisodeStillToAir_IsNotMissing_EvenWithEarlyVotesFromTheOtherSource()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        _t.Search.Seasons[(1413, 13)] = new SeasonDetails(13,
        [
            new EpisodeDetails(13, 1, "Aired", 45, today.AddDays(-30), Rating: 7.4),
            new EpisodeDetails(13, 2, "Ahead", 45, today.AddDays(30), Rating: 9.0),
            new EpisodeDetails(13, 3, "Undated", 45, null),
        ]);
        var graph = Graph(1413, [13], ImdbOnly, "American Horror Story");

        await graph.LoadAsync();

        Assert.Equal("S13E01", Assert.Single(graph.MissingRatings).EpisodeCode);
        Assert.Equal(["?", "TBR", "?"], graph.Seasons[0].Episodes.Select(e => e.RatingText));
        Assert.Equal("American Horror Story is missing the IMDb rating of S13E01.", Assert.Single(_hub.Recent).Message);
    }

    [AvaloniaFact]
    public async Task AShowOnlyLookedAtOnline_ListsItsMissingRatingsOnThePage_AndLeavesNothingInActivity()
    {
        _t.Search.Seasons[(1413, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 45, new DateOnly(2011, 10, 5), Rating: 8.0)]);
        var graph = Graph(1413, [1], ImdbOnly, "American Horror Story", library: false);

        await graph.LoadAsync();

        Assert.Equal("1 IMDb rating unavailable", graph.MissingRatingsSummary);
        Assert.Empty(_hub.Recent);
    }

    private static SeasonDetails WithImdb(SeasonDetails season) =>
        season with { Episodes = season.Episodes.Select(e => e with { ImdbRating = 8.1 }).ToList() };

    [AvaloniaFact]
    public async Task ASeasonTheSourceCouldNotGive_LogsWhy()
    {
        _t.Search.Problem = new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb);
        var graph = Graph(1399, [1], name: "Dark");

        await graph.LoadAsync();

        Assert.Equal("Season 1 didn't load. OMDb request limit reached. Try again later.", Assert.Single(_hub.Recent).Hint);
    }

    [AvaloniaFact]
    public async Task SeasonsThatDoNotLoad_AreOneActivityEntryForTheShow_GoneOnceTheyAllArrive()
    {
        _t.Search.Seasons[(1399, 1)] = Season(1, 3);
        var graph = Graph(1399, [1, 2, 3], name: "Dark");

        await graph.LoadAsync();

        Assert.Equal("2 seasons didn't load", graph.Status);
        Assert.True(graph.CanRetry);
        Assert.False(graph.IsLoading);
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal("Couldn't load every episode rating for Dark.", entry.Message);
        Assert.Equal("Seasons 2 and 3 didn't load.", entry.Hint);

        _t.Search.Seasons[(1399, 2)] = Season(2, 3);
        await graph.LoadAsync();
        Assert.Equal("Season 3 didn't load.", Assert.Single(_hub.Recent).Hint);

        _t.Search.Seasons[(1399, 3)] = Season(3, 3);
        await graph.LoadAsync();
        Assert.Empty(_hub.Recent);
        Assert.Null(graph.Status);
        Assert.False(graph.CanRetry);
        Assert.True(graph.IsComplete);
    }

    // ---- One load at a time ----

    // Holds every season request until the test answers it.
    private List<(int Season, TaskCompletionSource<SeasonDetails?> Answer)> HoldSeasons()
    {
        var held = new List<(int, TaskCompletionSource<SeasonDetails?>)>();
        _t.Search.OnSeason = (_, season, _) =>
        {
            var answer = new TaskCompletionSource<SeasonDetails?>();
            held.Add((season, answer));
            return answer.Task;
        };
        return held;
    }

    [AvaloniaFact]
    public async Task Stop_MidLoad_LeavesTheGraphIdle_AndTheStoppedLoadsAnswerIsDropped()
    {
        var held = HoldSeasons();
        var graph = Graph(1399, [1, 2]);

        var load = graph.LoadAsync();
        Assert.True(graph.IsLoading);
        Assert.Equal("Loading 1 of 2", graph.Status);
        graph.Stop();

        Assert.False(graph.IsLoading);
        Assert.Null(graph.Status);
        Assert.False(graph.CanRetry);

        held[0].Answer.SetResult(Season(1, 3));
        await load;
        Assert.Empty(graph.Seasons);
        Assert.Null(graph.Status);
        Assert.False(graph.IsLoading);
        Assert.False(graph.ShowRetry);
        Assert.Single(held); // season 2 was never asked for
        Assert.Empty(_hub.Recent);
    }

    [AvaloniaFact]
    public async Task ALoadStartedWhileTheStoppedOneUnwinds_RunsAlone_AndEndsRight()
    {
        var held = HoldSeasons();
        var graph = Graph(1399, [1, 2]);

        var first = graph.LoadAsync();
        graph.Stop();
        var second = graph.LoadAsync();
        Assert.True(graph.IsLoading);
        Assert.Equal("Loading 1 of 2", graph.Status);

        held[0].Answer.SetResult(Season(1, 3, _ => 1.0)); // the stopped load's answer, after the new load began
        await first;
        Assert.True(graph.IsLoading);
        Assert.Equal("Loading 1 of 2", graph.Status);
        Assert.Empty(graph.Seasons);

        held[1].Answer.SetResult(Season(1, 3, _ => 9.0));
        await Ui.WaitUntil(() => held.Count == 3);
        Assert.Equal("Loading 2 of 2", graph.Status);
        held[2].Answer.SetResult(Season(2, 3));
        await second;

        Assert.False(graph.IsLoading);
        Assert.Null(graph.Status);
        Assert.False(graph.CanRetry);
        Assert.True(graph.IsComplete);
        Assert.Equal(9.0, graph.Seasons[0].Episodes[0].Rating);
        Assert.Equal([1, 1, 2], held.Select(h => h.Season));
    }

    [AvaloniaFact]
    public async Task Reload_MidLoad_AsksForEverySeasonAgain_AndShowsOnlyTheNewAnswers()
    {
        _t.Search.Seasons[(1399, 1)] = Season(1, 3, _ => 5.0);
        var graph = Graph(1399, [1, 2]);
        await graph.LoadAsync(); // season 1 is here, season 2 failed
        Assert.True(graph.CanRetry);

        var held = HoldSeasons();
        var retry = graph.LoadAsync();
        Assert.Equal("Loading 2 of 2", graph.Status);
        var reload = graph.ReloadAsync();
        Assert.Equal("Loading 1 of 2", graph.Status);
        Assert.Equal(5.0, graph.Seasons[0].Episodes[0].Rating); // what is on screen stays until its season arrives

        held[0].Answer.SetResult(Season(2, 3, _ => 1.0));
        await retry;
        Assert.Equal([1], graph.Seasons.Select(s => s.Number));

        held[1].Answer.SetResult(Season(1, 3, _ => 9.0));
        await Ui.WaitUntil(() => held.Count == 3);
        held[2].Answer.SetResult(Season(2, 3, _ => 9.5));
        await reload;

        Assert.Equal([9.0, 9.5], graph.Seasons.Select(s => s.Episodes[0].Rating));
        Assert.False(graph.IsLoading);
        Assert.False(graph.CanRetry);
        Assert.Null(graph.Status);
        Assert.Empty(_hub.Recent);
    }

    [AvaloniaFact]
    public async Task ALoadAskedForTwice_RunsOnce()
    {
        var held = HoldSeasons();
        var graph = Graph(1399, [1]);

        var first = graph.LoadAsync();
        var second = graph.LoadAsync();
        Assert.True(second.IsCompleted);
        held[0].Answer.SetResult(Season(1, 3));
        await first;

        Assert.Single(held);
        Assert.True(graph.IsComplete);
        await graph.LoadAsync(); // nothing is left to ask for
        Assert.Single(held);
        Assert.False(graph.IsLoading);
    }

    [AvaloniaFact]
    public async Task ARequestThatTimesOutOrThrows_IsASeasonThatDidNotLoad()
    {
        _t.Search.OnSeason = (_, season, _) => season == 1
            ? Task.FromException<SeasonDetails?>(new TaskCanceledException("The request timed out."))
            : Task.FromException<SeasonDetails?>(new InvalidOperationException("Broken reply."));
        var graph = Graph(1399, [1, 2], name: "Dark");

        await graph.LoadAsync();

        Assert.False(graph.IsLoading);
        Assert.Equal("2 seasons didn't load", graph.Status);
        Assert.True(graph.ShowRetry);
        Assert.Equal("Seasons 1 and 2 didn't load. Broken reply.", Assert.Single(_hub.Recent).Hint);
    }

    [AvaloniaFact]
    public async Task LeavingThePage_StopsAskingTmdb_AndComingBackFinishesTheRest()
    {
        _t.Search.Details = Show(1399, 1, 2, 3);
        AddSeasons(1399, 6, 4, 8);
        var held = new TaskCompletionSource<SeasonDetails?>();
        _t.Search.OnSeason = (id, season, ct) => season == 2 ? held.Task.WaitAsync(ct) : Task.FromResult<SeasonDetails?>(_t.Search.Seasons[(id, season)]);
        var page = _t.OnlinePage(1399, TitleKind.Show);
        await page.RefreshAsync();
        var graph = page.Graph!;
        await Ui.WaitUntil(() => graph.Seasons.Count == 1);

        page.Closed();
        await Ui.WaitUntil(() => !graph.IsLoading);

        Assert.Equal([1], graph.Seasons.Select(s => s.Number));
        Assert.Null(graph.Status);

        _t.Search.OnSeason = null;
        page.Opened();
        await Ui.WaitUntil(() => graph.IsComplete);
        Assert.Equal([1, 2, 3], graph.Seasons.Select(s => s.Number));
    }

    [AvaloniaFact]
    public async Task AShowWithNoEpisodesListed_SaysSo()
    {
        _t.Search.Details = Show(1399, 1);
        _t.Search.Seasons[(1399, 1)] = new SeasonDetails(1, []);
        var page = _t.OnlinePage(1399, TitleKind.Show);
        await page.RefreshAsync();
        await Ui.WaitUntil(() => !page.Graph!.IsLoading);

        Assert.True(page.Graph!.HasNoEpisodes);
    }

    // ---- The card ----

    [AvaloniaFact]
    public async Task Card_ShowsTheEpisode_AndFetchesTheStillOnlyOnceThePointerRests()
    {
        var asked = new List<string>();
        var card = new EpisodeCardViewModel((path, _) =>
        {
            asked.Add(path);
            return Task.FromResult<string?>("local:" + path);
        });
        var first = new GraphEpisode(1, 1, "Pilot", 8.4, 90, "A town wakes up.", "/a.jpg");
        var second = new GraphEpisode(1, 2, "Second", null, 0, null, "/b.jpg");

        card.Show(first);
        card.Show(second); // the pointer moved on before the delay
        Assert.True(card.IsVisible);
        Assert.Equal("Second", card.Title);
        Assert.False(card.HasOverview);
        Assert.Empty(asked);

        await Ui.WaitUntil(() => card.StillLocalPath is not null);
        Assert.Equal(["/b.jpg"], asked);
        Assert.Equal("local:/b.jpg", card.StillLocalPath);

        card.Show(null);
        Assert.False(card.IsVisible);
        Assert.Null(card.StillLocalPath);
    }

    // ---- The view, on a show with over a thousand episodes ----

    [AvaloniaFact]
    public async Task HoverCard_DrawsOverTheContentBelowTheGraph()
    {
        var library = new FakeLibrary();
        var titles = new Titles(library, _hub);
        var episodes = Enumerable.Range(1, 16).Select(i => FakeLibrary.Episode(i, 1, i, $"Episode {i}", i)).ToArray();
        library.Details[2] = FakeLibrary.Show(2, "Dark", FakeLibrary.Season(2, 1, episodes));
        var season = Season(1, episodes.Length);
        titles.Search.Seasons[(102, 1)] = season with
        {
            Episodes = season.Episodes.Select(e => e with
            {
                Overview = "Jimmy struggles to cope with Chuck's tragic death. Mike ponders his role at Madrigal. "
                    + "Howard makes a startling confession. Kim tries to find time to help Jimmy while keeping up with her own work.",
            }).ToList(),
        };
        var page = titles.Page(2);
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.IsComplete);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 800, Height = 640, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var graphView = view.GetVisualDescendants().OfType<EpisodeGraphView>().Single();
            var graph = graphView.FindControl<EpisodeGraph>("Graph")!;
            var box = graphView.FindControl<Border>("CardBox")!;
            var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            var row = view.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("episodeRow"));
            row.Background = Brushes.Lime;
            box.Background = Brushes.Magenta;
            var column = graph.Layout.Columns[^1];
            var cell = graph.CellRect(column, column.Count - 1);
            scroller.Offset = new Vector(0, graph.TranslatePoint(cell.Center, window)!.Value.Y - 300);
            Ui.Flush();
            window.MouseMove(graph.TranslatePoint(cell.Center, window)!.Value);
            window.UpdateLayout();

            Assert.True(box.IsEffectivelyVisible);
            var card = new Rect(box.TranslatePoint(default, window)!.Value, box.Bounds.Size);
            var hovered = new Rect(graph.TranslatePoint(cell.Position, window)!.Value, cell.Size);
            Assert.False(card.Intersects(hovered), "The card must leave the hovered episode visible.");
            var rowTop = row.TranslatePoint(default, window)!.Value.Y;
            var sample = new Point(card.Right - 8, rowTop + 8);
            Assert.True(card.Contains(sample), "The card must extend over the episode list.");
            using var pixels = Frame(window);
            Assert.Equal(SKColors.Magenta, pixels.GetPixel((int)sample.X, (int)sample.Y));
            Assert.Equal(SKColors.Magenta, pixels.GetPixel((int)sample.X, (int)(card.Bottom - 8)));
            Assert.Contains(row, Assert.IsAssignableFrom<Visual>(window.InputHitTest(sample)).GetSelfAndVisualAncestors());

            scroller.Offset += new Vector(0, 30);
            Ui.Flush();
            Assert.False(box.IsVisible);

            window.MouseMove(graph.TranslatePoint(cell.Center, window)!.Value);
            Assert.True(box.IsVisible);
            view.IsVisible = false;
            window.UpdateLayout();
            Assert.False(box.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    // A library show with a short overview leaves the page narrower than its cap, so the page takes the width of
    // what is on it. The Progress and Ratings split must not change the width it was split from.
    [AvaloniaFact]
    public async Task ProgressAndRatings_OnANarrowPage_KeepOneWidth_AndTheHover()
    {
        var library = new FakeLibrary();
        var titles = new Titles(library, _hub);
        var episodes = Enumerable.Range(1, 6).Select(i => FakeLibrary.Episode(i, 1, i, $"Episode {i}", i)).ToArray();
        library.Details[2] = FakeLibrary.Show(2, "Dark", FakeLibrary.Season(2, 1, episodes));
        titles.Search.Seasons[(102, 1)] = Season(1, episodes.Length);
        var page = titles.Page(2);
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.IsComplete);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1100, Height = 700, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var graphView = view.GetVisualDescendants().OfType<EpisodeGraphView>().Single();
            var plots = graphView.FindControl<Grid>("Plots")!;
            var plot = graphView.FindControl<EpisodeGraph>("ProgressPlot")!;
            var changes = 0;
            plots.SizeChanged += (_, e) => { if (e.WidthChanged) changes++; };
            for (var i = 0; i < 5; i++)
            {
                Ui.Flush();
                window.UpdateLayout();
            }

            Assert.Equal(0, changes);
            Assert.True(plot.IsEffectivelyVisible, "the progress plot shows beside the ratings");
            var cell = plot.CellRect(plot.Layout.Columns[0], 0);
            window.MouseMove(plot.TranslatePoint(cell.Center, window)!.Value);
            Ui.Flush();
            Assert.True(graphView.FindControl<Border>("CardBox")!.IsVisible, "the hover card stays");
        }
        finally
        {
            window.Close();
        }
    }

    // A progress graph's first cells sit at the page's left edge, and the ring around a hovered one draws past that edge.
    [AvaloniaFact]
    public void HoverRing_OnACellAtThePagesLeftEdge_ShowsOnBothSides()
    {
        var graph = new EpisodeGraph
        {
            Mode = GraphMode.Progress,
            IsCompact = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            Seasons = [new GraphSeason(1, [new GraphEpisode(1, 1, "Pilot", null, 0, null, null, EpisodeState.Unwatched)])],
        };
        var scroller = new ScrollViewer { Content = graph };
        scroller.Classes.Add("page");
        var window = new Window { Width = 400, Height = 300, Content = new Border { Padding = new Thickness(32, 12, 32, 0), Child = scroller } };
        window.Show();
        try
        {
            Ui.Flush();
            var cell = graph.CellRect(graph.Layout.Columns[0], 0);
            var at = graph.TranslatePoint(cell.Position, window)!.Value;
            graph.Hover((0, 0));
            Ui.Flush();

            using var pixels = Frame(window);
            var y = (int)(at.Y + cell.Height / 2);
            var left = pixels.GetPixel((int)Math.Floor(at.X - 1.5), y);
            var right = pixels.GetPixel((int)Math.Floor(at.X + cell.Width + 1.5), y);
            var page = pixels.GetPixel((int)(at.X + cell.Width + 8), y);

            Assert.True(Distance(right, page) > 100, $"The ring shows on the right: {right} against the page {page}");
            Assert.True(Distance(left, right) <= 30, $"The ring's left side is {left}, its right side {right}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(GraphMode.Ratings)]
    [InlineData(GraphMode.Progress)]
    public void EverySeason_HasTheSameLineUnderItsHeading_AlongItsCells(GraphMode mode)
    {
        static GraphSeason Plotted(int number, int episodes) => new(number,
            [.. Enumerable.Range(1, episodes).Select(e => new GraphEpisode(number, e, "", null, 0, null, null, EpisodeState.Unwatched))]);

        var graph = new EpisodeGraph { Mode = mode, IsCompact = true, Seasons = [Plotted(1, 40), Plotted(2, 5), Plotted(3, 30)] };
        var window = new Window { Width = 900, Height = 700, Content = graph };
        window.Show();
        try
        {
            using var pixels = Frame(window);
            Assert.Equal(3, graph.Layout.Headers.Count);
            var page = pixels.GetPixel(1, 1);
            var lines = graph.Layout.Headers.Select(h =>
            {
                var left = At(new Point(h.Bounds.X + 8, h.Bounds.Bottom - 3));
                Assert.Equal(left, At(new Point(h.Bounds.Right - 8, h.Bounds.Bottom - 3)));
                return left;
            }).ToList();

            Assert.All(lines, line => Assert.True(Distance(line, lines[0]) <= 6, $"One season's line is {line}, the first one's {lines[0]}"));
            Assert.True(Distance(lines[0], page) > 100, $"The line shows: {lines[0]} against the page {page}");

            SKColor At(Point point)
            {
                var at = graph.TranslatePoint(point + new Point(EpisodeGraph.RingPad, EpisodeGraph.RingPad), window)!.Value;
                return pixels.GetPixel((int)at.X, (int)at.Y);
            }
        }
        finally
        {
            window.Close();
        }
    }

    // The progress graph hides when the page is too narrow for both. Avalonia draws a hidden control without measuring it.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherShow_WhileTheGraphIsHidden_IsWhatTheGraphDrawsWhenItReturns(bool hideParent)
    {
        static GraphSeason Plotted(int number, int episodes, EpisodeState state) => new(number,
            [.. Enumerable.Range(1, episodes).Select(e => new GraphEpisode(number, e, "", null, 0, null, null, state))]);

        var graph = new EpisodeGraph
        {
            Mode = GraphMode.Progress,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Seasons = [Plotted(1, 8, EpisodeState.Unwatched), Plotted(2, 9, EpisodeState.Unwatched)],
        };
        var parent = new Border { Child = graph };
        Control hidden = hideParent ? parent : graph;
        var window = new Window { Width = 400, Height = 400, Content = parent };
        window.Show();
        try
        {
            Frame(window).Dispose();

            hidden.IsVisible = false;
            graph.Seasons = [Plotted(1, 3, EpisodeState.Unwatched)];
            Frame(window).Dispose();
            Assert.Null(graph.CellFor(1, 8));

            hidden.IsVisible = true;
            Frame(window).Dispose();
            Assert.Equal(3, Assert.Single(graph.Layout.Columns).Count);

            // The same size as before, so nothing but the new seasons asks for a redraw.
            hidden.IsVisible = false;
            graph.Seasons = [Plotted(1, 3, EpisodeState.Watched)];
            Frame(window).Dispose();
            hidden.IsVisible = true;
            using var pixels = Frame(window);
            var cell = graph.CellRect(graph.Layout.Columns[0], 0);
            var at = graph.TranslatePoint(cell.Position + new Point(4, 4), window)!.Value;
            var accent = Assert.IsAssignableFrom<ISolidColorBrush>(graph.FindResource(graph.ActualThemeVariant, "AccentBrush")).Color;
            Assert.Equal(new SKColor(accent.R, accent.G, accent.B), pixels.GetPixel((int)at.X, (int)at.Y));
        }
        finally
        {
            window.Close();
        }
    }

    // In a real TitleView inside MainWindow, the Progress graph's first cell is at the page's left edge and its hover ring
    // stays inside ProgressPlot.Bounds so the compositor never clips the left edge even after a partial invalidation.
    [AvaloniaFact]
    public async Task HoverRing_InTitleViewInsideMainWindow_ShowsOnBothSides()
    {
        var library = new FakeLibrary();
        var titles = new Titles(library, _hub);
        var episodes = Enumerable.Range(1, 6).Select(i => FakeLibrary.Episode(i, 1, i, $"Episode {i}", i)).ToArray();
        library.Details[2] = FakeLibrary.Show(2, "Brassic", FakeLibrary.Season(2, 1, episodes));
        titles.Search.Seasons[(102, 1)] = Season(1, episodes.Length);
        var page = titles.Page(2);
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.IsComplete);
        var window = new MainWindow
        {
            Width = 1100,
            Height = 700,
            Content = new ContentControl { Margin = new Thickness(32, 12, 32, 0), ClipToBounds = false, Content = new TitleView { DataContext = page } },
        };
        window.Show();
        try
        {
            Ui.Flush();
            var graphView = window.GetVisualDescendants().OfType<EpisodeGraphView>().Single();
            var plot = graphView.FindControl<EpisodeGraph>("ProgressPlot")!;
            Assert.True(plot.IsEffectivelyVisible);

            var cell = plot.CellRect(plot.Layout.Columns[0], 0);
            Assert.True(cell.X >= EpisodeGraph.RingPad, $"Cell left {cell.X} leaves room for ring inside bounds");
            var at = plot.TranslatePoint(cell.Position, window)!.Value;

            using (Frame(window)) { } // prime frame before hover, then trigger hover
            window.MouseMove(plot.TranslatePoint(cell.Center, window)!.Value);
            Ui.Flush();

            using var pixels = Frame(window);
            var y = (int)(at.Y + cell.Height / 2);
            var left = pixels.GetPixel((int)Math.Floor(at.X - 1.5), y);
            var right = pixels.GetPixel((int)Math.Floor(at.X + cell.Width + 1.5), y);
            var pageBg = pixels.GetPixel((int)(at.X + cell.Width + 8), y);

            Assert.True(Math.Abs(right.Red - pageBg.Red) + Math.Abs(right.Green - pageBg.Green) + Math.Abs(right.Blue - pageBg.Blue) > 100);
            Assert.True(Math.Abs(left.Red - right.Red) + Math.Abs(left.Green - right.Green) + Math.Abs(left.Blue - right.Blue) <= 30,
                $"Left side {left}, right side {right}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(320, 140)]
    [InlineData(820, 220)]
    public async Task HoverCard_LeavesItsCellVisible_WhenItCannotFitAboveOrBelow(int width, int height)
    {
        var season = Season(1, 24);
        _t.Search.Seasons[(60059, 1)] = season with
        {
            Episodes = season.Episodes.Select(e => e with
            {
                Overview = "Jimmy struggles to cope with Chuck's tragic death. Mike ponders his role at Madrigal. "
                    + "Howard makes a startling confession. Kim tries to find time to help Jimmy while keeping up with her own work.",
            }).ToList(),
        };
        var model = new EpisodeGraphViewModel(60059, [1], _t.Search, (_, _) => Task.FromResult<string?>(null));
        await model.LoadAsync();
        var view = new EpisodeGraphView { DataContext = model };
        var scroller = new ScrollViewer { Content = view };
        var window = new Window { Width = width, Height = height, Content = scroller };
        window.Show();
        try
        {
            Ui.Flush();
            var graph = view.FindControl<EpisodeGraph>("Graph")!;
            var cell = Assert.IsType<Rect>(graph.CellFor(1, 15));
            var origin = graph.TranslatePoint(cell.Position, scroller)!.Value;
            scroller.Offset = new Vector(0, origin.Y - (scroller.Viewport.Height - cell.Height) / 2);
            Ui.Flush();
            window.UpdateLayout();

            graph.Hover((0, 14));
            window.UpdateLayout();
            var box = view.FindControl<Border>("CardBox")!;
            var card = new Rect(box.TranslatePoint(default, scroller)!.Value, box.Bounds.Size);
            var hovered = new Rect(graph.TranslatePoint(cell.Position, scroller)!.Value, cell.Size);

            Assert.True(box.IsEffectivelyVisible);
            Assert.False(card.Intersects(hovered), $"Hover card {card} covers episode cell {hovered}.");
            Assert.True(card.Top >= -1 && card.Bottom <= scroller.Viewport.Height + 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(700, 420)]
    [InlineData(420, 300)]
    public async Task HoverCard_NeverCoversItsCell_WhereverTheCellStandsInTheWindow(int width, int height)
    {
        const string plot = "Jimmy struggles to cope with Chuck's tragic death. Mike ponders his role at Madrigal. "
            + "Howard makes a startling confession. Kim tries to find time to help Jimmy while keeping up with her own work.";
        var numbers = Enumerable.Range(1, 12).ToArray();
        foreach (var number in numbers)
        {
            var season = Season(number, 24);
            _t.Search.Seasons[(60059, number)] = season with { Episodes = season.Episodes.Select(e => e with { Overview = plot }).ToList() };
        }

        var model = new EpisodeGraphViewModel(60059, numbers, _t.Search, (_, _) => Task.FromResult<string?>(null));
        await model.LoadAsync();
        var view = new EpisodeGraphView { DataContext = model };
        var scroller = new ScrollViewer { Content = view };
        var window = new Window { Width = width, Height = height, Content = scroller };
        window.Show();
        try
        {
            Ui.Flush();
            var graph = view.FindControl<EpisodeGraph>("Graph")!;
            var box = view.FindControl<Border>("CardBox")!;
            var checkedCells = 0;
            foreach (var column in graph.Layout.Columns)
            {
                foreach (var row in new[] { 0, column.Count / 2, column.Count - 1 })
                {
                    var cell = graph.CellRect(column, row);
                    var top = graph.TranslatePoint(cell.Position, view)!.Value.Y;
                    var room = scroller.Viewport.Height - cell.Height;

                    // The cell at the top edge of what is on screen, in the middle, and at the bottom edge.
                    foreach (var offset in new[] { top, top - room / 2, top - room })
                    {
                        graph.Hover(null);
                        scroller.Offset = new Vector(0, Math.Max(0, offset));
                        Ui.Flush();
                        window.UpdateLayout();
                        var hovered = new Rect(graph.TranslatePoint(cell.Position, scroller)!.Value, cell.Size);
                        if (hovered.Top < 0 || hovered.Bottom > scroller.Viewport.Height) continue; // the page ends before it gets there

                        graph.Hover((column.Season, column.Start + row));
                        window.UpdateLayout();
                        var card = new Rect(box.TranslatePoint(default, scroller)!.Value, box.Bounds.Size);

                        Assert.True(box.IsEffectivelyVisible);
                        Assert.False(card.Intersects(hovered), $"The card {card} covers the cell {hovered}.");
                        Assert.True(card.Left >= -1 && card.Right <= scroller.Viewport.Width + 1, $"The card {card} leaves the window sideways.");
                        Assert.True(card.Top >= -1 && card.Bottom <= scroller.Viewport.Height + 1, $"The card {card} leaves the window.");
                        checkedCells++;
                    }
                }
            }

            Assert.True(checkedCells >= graph.Layout.Columns.Count * 3, $"Only {checkedCells} cells were on screen to check.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Mentalist_SeasonReflowsOnHeightAndWidthChangesInsideAScrollingPage()
    {
        AddSeasons(5920, 23, 23, 24, 24, 22, 22, 13);
        var model = Graph(5920, [1, 2, 3, 4, 5, 6, 7], name: "The Mentalist", library: false);
        await model.LoadAsync();
        var view = new EpisodeGraphView { DataContext = model };
        var scroller = new ScrollViewer { Content = view };
        var window = new Window { Width = 980, Height = 760, Content = scroller };
        window.Show();
        try
        {
            Ui.Flush();
            var graph = view.FindControl<EpisodeGraph>("Graph")!;
            Assert.Equal([8, 8, 7], graph.Layout.Columns.Select(c => c.Count));
            Assert.True(graph.Layout.Size.Height < scroller.Bounds.Height / 2);
            window.Height = 480;
            Ui.Flush();
            Assert.True(graph.Layout.Columns.Count > 3);
            Assert.True(graph.Layout.Size.Height < scroller.Bounds.Height / 2);
            window.Width = 310;
            Ui.Flush();
            Assert.True(graph.Layout.Size.Width <= 310);
            Assert.Equal(3, graph.Layout.Columns.Count);
            Assert.Single(graph.Layout.Columns.Select(c => c.Top).Distinct());
            Assert.Equal(23, graph.Layout.Columns.Sum(c => c.Count));
            for (var i = 1; i <= 23; i++)
            {
                var rect = graph.CellFor(1, i);
                Assert.NotNull(rect);
                Assert.Equal(i, graph.EpisodeAt(rect.Value.Center)!.Number);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LongShow_FillsTheWidth_DrawsFast_AndTheCardFollowsThePointer()
    {
        _t.Search.Details = Show(37854, Enumerable.Range(1, OnePiece.Length).ToArray());
        var offset = 0;
        for (var i = 1; i <= OnePiece.Length; i++)
        {
            var season = Season(i, OnePiece[i - 1]);
            _t.Search.Seasons[(37854, i)] = season with
            {
                Episodes = season.Episodes.Select(e => e with { Number = e.Number + offset }).ToList(),
            };
            offset += season.Episodes.Count;
        }
        var page = _t.OnlinePage(37854, TitleKind.Show);
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.IsComplete);

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        var graphView = view.GetVisualDescendants().OfType<EpisodeGraphView>().Single();
        var graph = graphView.GetVisualDescendants().OfType<EpisodeGraph>().Single(g => g.IsVisible);
        window.UpdateLayout();

        Assert.Equal(OnePiece.Sum(), page.Graph!.Seasons.Sum(s => s.Episodes.Count));
        Assert.True(graph.Layout.Size.Width <= graph.Bounds.Width + 1, "the graph never needs a sideways scroll");

        var picker = graphView.FindControl<ComboBox>("SeasonPicker")!;
        Assert.True(picker.IsVisible);
        Assert.Equal(1, Assert.Single(graph.Seasons!).Number);
        Assert.True(graph.Layout.Size.Height < window.Height / 2);
        Assert.Single(graph.Layout.Columns.Select(c => c.Top).Distinct());
        picker.SelectedIndex = 21;
        Ui.Flush();
        Assert.Equal(21, Assert.Single(graph.Seasons!).Number);
        Assert.NotNull(graph.CellFor(21, 1088));
        Assert.All(graph.Layout.Columns, c => Assert.True(c.Rail));
        page.Graph.Choose(2, 62);
        Ui.Flush();
        Assert.NotNull(graph.CellFor(2, 62));
        picker.SelectedIndex = 0;
        Ui.Flush();
        Assert.Equal(23, graph.Seasons!.Count);

        var column = graph.Layout.Columns[0];
        graph.Hover((column.Season, column.Start + 4));
        var box = graphView.FindControl<Border>("CardBox")!;
        Assert.True(box.IsVisible);
        Assert.Contains("Episode 5", box.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.True(double.IsFinite(Canvas.GetLeft(box)) && double.IsFinite(Canvas.GetTop(box)));

        graph.Hover(null);
        Assert.False(box.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SeasonPicker_FormatsNamedSeasons_ScrollsLongOnes_AndShowsTooltipOnHover()
    {
        const string longName = "Thousand-Year Blood War: The Separation and The Conflict";
        const string expectedLabel = $"S2: {longName}";
        _t.Search.Details = new TitleDetails(
            30984, TitleKind.Show, "Bleach", 2004, null, null, 8.3, null, 24, [1, 2])
        {
            SeasonNames = new Dictionary<int, string> { [2] = longName },
        };
        _t.Search.Seasons[(30984, 1)] = Season(1, 40);
        _t.Search.Seasons[(30984, 2)] = Season(2, 40) with { Name = longName };

        var page = _t.OnlinePage(30984, TitleKind.Show);
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph!.IsComplete);

        Assert.Equal(["All seasons", "Season 1", expectedLabel], page.Graph!.SeasonChoices.Select(c => c.Label));

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Resources["ScrollLongText"] = true;
        window.Show();
        Ui.Flush();
        window.UpdateLayout();

        var graphView = view.GetVisualDescendants().OfType<EpisodeGraphView>().Single();
        var picker = graphView.FindControl<ComboBox>("SeasonPicker")!;
        Assert.True(picker.IsVisible);

        // Short season ("Season 1") fits with no scrolling and no tooltip.
        picker.SelectedIndex = 1;
        Ui.Flush();
        window.UpdateLayout();
        var shortMarquee = picker.GetVisualDescendants().OfType<Marquee>().Single();
        Assert.False(shortMarquee.IsCut);
        Assert.Equal(0, shortMarquee.Overflow);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.MouseMove(picker.TranslatePoint(new Point(20, 12), window)!.Value);
        Ui.Flush();
        Assert.Null(ToolTip.GetTip(picker));

        // Long named season ("S2: ...") overflows, scrolls, and shows its full label on hover.
        picker.SelectedIndex = 2;
        Ui.Flush();
        window.UpdateLayout();
        var longMarquee = picker.GetVisualDescendants().OfType<Marquee>().Single();
        Assert.True(longMarquee.IsCut);
        Assert.True(longMarquee.Overflow > 0);

        window.MouseMove(new Point(0, 0));
        Ui.Flush();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.MouseMove(picker.TranslatePoint(new Point(20, 12), window)!.Value);
        Ui.Flush();
        Assert.Equal(expectedLabel, ToolTip.GetTip(picker));

        window.Close();
    }

    // ---- Progress tiles ----

    [AvaloniaFact]
    public void NoFileTile_StandsOutFromThePage_OnEveryTheme()
    {
        var graph = new EpisodeGraph
        {
            Mode = GraphMode.Progress,
            Seasons =
            [
                new GraphSeason(1,
                [
                    new GraphEpisode(1, 1, "Pilot", null, 0, null, null, EpisodeState.NoFile),
                    new GraphEpisode(1, 2, "Second", null, 0, null, null, EpisodeState.Unwatched),
                ]),
            ],
        };
        var window = new Window { Width = 400, Height = 300, Content = graph };
        var app = Application.Current!;
        var original = app.RequestedThemeVariant;
        window.Show();
        try
        {
            foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark, Appearance.StarPlatinum, Appearance.Haze, Appearance.Gruvbox })
            {
                app.RequestedThemeVariant = variant;
                Ui.Flush();
                window.UpdateLayout();

                var cell = graph.CellRect(graph.Layout.Columns[0], 0);
                var at = graph.TranslatePoint(cell.Position, window)!.Value;
                using var pixels = Frame(window);
                var y = (int)(at.Y + cell.Height / 2);
                var page = pixels.GetPixel((int)at.X + 4, y);
                var best = Enumerable.Range((int)at.X - 1, 4).Max(x => Contrast(pixels.GetPixel(x, y), page));

                Assert.True(best >= 3.0, $"{variant}: the No file outline has contrast {best:0.00} against the page");
            }
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = original;
        }
    }

    [AvaloniaFact]
    public void WatchedNoFileTile_IsAnAccentOutline_OnEveryTheme()
    {
        var graph = new EpisodeGraph
        {
            Mode = GraphMode.Progress,
            Seasons =
            [
                new GraphSeason(1,
                [
                    new GraphEpisode(1, 1, "Pilot", null, 0, null, null, EpisodeState.WatchedNoFile),
                    new GraphEpisode(1, 2, "Second", null, 0, null, null, EpisodeState.Unwatched),
                ]),
            ],
        };
        var window = new Window { Width = 400, Height = 300, Content = graph };
        var app = Application.Current!;
        var original = app.RequestedThemeVariant;
        window.Show();
        try
        {
            foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark, Appearance.StarPlatinum, Appearance.Haze, Appearance.Gruvbox })
            {
                app.RequestedThemeVariant = variant;
                Ui.Flush();
                window.UpdateLayout();
                Assert.True(graph.TryFindResource("AccentBrush", graph.ActualThemeVariant, out var accent));
                var accentColor = ((ISolidColorBrush)accent!).Color;

                var cell = graph.CellRect(graph.Layout.Columns[0], 0);
                var at = graph.TranslatePoint(cell.Position, window)!.Value;
                using var pixels = Frame(window);
                var y = (int)(at.Y + cell.Height / 2);
                var page = pixels.GetPixel((int)at.X + 4, y);
                var edge = Enumerable.Range((int)at.X - 1, 4).Select(x => pixels.GetPixel(x, y)).MaxBy(c => Contrast(c, page));

                Assert.True(Contrast(edge, page) >= 3.0, $"{variant}: the outline has contrast {Contrast(edge, page):0.00} against the page");
                Assert.True(
                    Math.Abs(edge.Red - accentColor.R) + Math.Abs(edge.Green - accentColor.G) + Math.Abs(edge.Blue - accentColor.B) <= 60,
                    $"{variant}: the outline is {edge}, not the accent {accentColor}");
            }
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = original;
        }
    }

    [AvaloniaFact]
    public void WatchedNoFileLegend_IsTheTilesOutline_AfterWatched()
    {
        var view = new EpisodeGraphView();
        var window = new Window { Width = 600, Height = 400, Content = view };
        window.Show();
        try
        {
            var labels = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Equal(labels.IndexOf("Watched") + 1, labels.IndexOf("Watched, no file"));

            var label = view.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "Watched, no file");
            var swatch = ((Panel)label.Parent!).Children.OfType<Border>().Single();
            Assert.Null(swatch.Background);
            Assert.Equal(new Thickness(1), swatch.BorderThickness);
            Assert.True(view.TryFindResource("AccentBrush", view.ActualThemeVariant, out var accent));
            Assert.Equal(((ISolidColorBrush)accent!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(swatch.BorderBrush).Color);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NoFileLegend_IsTheTilesOutline()
    {
        var view = new EpisodeGraphView();
        var window = new Window { Width = 600, Height = 400, Content = view };
        window.Show();
        try
        {
            var label = view.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "No file");
            var swatch = ((Panel)label.Parent!).Children.OfType<Border>().Single();

            Assert.Null(swatch.Background);
            Assert.Equal(new Thickness(1), swatch.BorderThickness);
            Assert.Equal(EpisodeGraph.NoFileOpacity, swatch.Opacity);
            Assert.True(view.TryFindResource("MutedTextBrush", view.ActualThemeVariant, out var muted));
            Assert.Equal(((ISolidColorBrush)muted!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(swatch.BorderBrush).Color);
        }
        finally
        {
            window.Close();
        }
    }

    private static SKBitmap Frame(Window window)
    {
        using var frame = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
        using var png = new MemoryStream();
        frame.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;
        return SKBitmap.Decode(png);
    }

    private static int Distance(SKColor a, SKColor b) => Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);

    // WCAG 2 contrast ratio of two opaque colours.
    private static double Contrast(SKColor a, SKColor b)
    {
        double Luminance(SKColor c)
        {
            static double Channel(byte v)
            {
                var s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(c.Red) + 0.7152 * Channel(c.Green) + 0.0722 * Channel(c.Blue);
        }

        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
