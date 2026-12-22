using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>Settings › Edited ratings, over a real database with a provider the test answers for.</summary>
public sealed class EditedRatingsViewModelTests : IDisposable
{
    private const int Show = 1399;
    private const string ImdbId = "tt0944947";

    private readonly ShellStack _stack = new();
    private readonly Provider _provider = new();
    private readonly EpisodeRatingStore _edits;
    private readonly MetadataCache _cache;
    private readonly ActivityHub _hub = new();
    private readonly UndoNoticeViewModel _notice = new();
    private readonly EditedRatingsViewModel _vm;

    public EditedRatingsViewModelTests()
    {
        _edits = _stack.Services.GetRequiredService<EpisodeRatingStore>();
        _cache = new MetadataCache(_provider, _stack.Services.GetRequiredService<MetadataCacheStore>(), (_, _) => true,
            () => RatingSource.Imdb, _provider, imdbWanted: () => true);
        _vm = new EditedRatingsViewModel(_edits, _cache, _hub, () => new GridSources(Tmdb: true, Omdb: true, Pack: false),
            omdb: _provider, answers: new SourceAnswerStore(_stack.Services.GetRequiredService<LibraryDatabase>()), notice: _notice);
    }

    public void Dispose() => _stack.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Two seasons stored: IMDb has S01E01 at 9.0 and nothing for S01E02. Season 2 has one episode at 8.0.
    private async Task StoreShow()
    {
        _provider.Imdb[(1, 1)] = 9.0;
        _provider.Imdb[(2, 1)] = 8.0;
        await _cache.GetTitleAsync(Show, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(Show, 1, Ct);
        await _cache.GetSeasonAsync(Show, 2, Ct);
        _provider.SeasonCalls.Clear();
        _provider.ImdbSeasonCalls.Clear();
    }

    private static EpisodeRatingKey Imdb(int season, int episode) => new(season, episode, RatingSource.Imdb);

    private EditedRatingRow Row(int season, int episode) =>
        Assert.Single(_vm.Rows, r => r.Edit.Episode.Season == season && r.Edit.Episode.Episode == episode);

    [AvaloniaFact]
    public async Task Load_ListsEveryEdit_WithEachSourceScore_AndAsksOmdbOncePerSeason()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 2), 7.5);
        _edits.Set(Show, Imdb(1, 1), 9.5);
        _edits.Set(Show, new EpisodeRatingKey(2, 1, RatingSource.Tmdb), 6.0);

        Assert.False(_vm.IsEmpty); // nothing is known before the first load
        await _vm.LoadAsync();

        Assert.Equal(
        [
            ("Game of Thrones", "S01E01 · Winter Is Coming", "9.5", "Reset to 9.0", "TMDB 7.0 · OMDb 9.0"),
            ("Game of Thrones", "S01E02 · The Kingsroad", "7.5", "Reset", "TMDB 7.0 · OMDb N/A"),
            ("Game of Thrones", "S02E01 · The North Remembers", "6.0", "Reset to 7.0", "TMDB 7.0 · OMDb 8.0"),
        ], _vm.Rows.Select(r => (r.Show, r.Episode, r.Draft, r.ResetLabel, r.SourceLine)));
        Assert.Empty(_provider.SeasonCalls);
        Assert.Equal([1, 2], _provider.ImdbSeasonCalls);
        Assert.Null(_vm.Status);
        Assert.False(_vm.IsBusy);

        // OMDb's answers are kept: the next look asks nobody.
        await _vm.LoadAsync();
        Assert.Equal([1, 2], _provider.ImdbSeasonCalls);
        Assert.Equal("TMDB 7.0 · OMDb 9.0", Row(1, 1).SourceLine);
    }

    [AvaloniaFact]
    public async Task Load_FetchesAShowNeverStored_Once()
    {
        _edits.Set(4242, Imdb(2, 1), 5.0);

        await _vm.LoadAsync();

        var row = Assert.Single(_vm.Rows);
        Assert.Equal("Game of Thrones", row.Show);
        Assert.Equal([2], _provider.SeasonCalls);

        await _vm.LoadAsync();
        Assert.Equal([2], _provider.SeasonCalls);
    }

    [AvaloniaFact]
    public async Task ASourceThatDoesNotAnswer_ShowsNA_AndTheLoadSaysSo()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        _provider.FailImdb = true;

        await _vm.LoadAsync();

        Assert.Equal("TMDB 7.0 · OMDb N/A", Row(1, 1).SourceLine);
        Assert.Equal("Some ratings couldn't be loaded.", _vm.Status);
    }

    [AvaloniaFact]
    public async Task WithNoEdits_ThePageSaysSo_AndThereIsNothingToCheck()
    {
        await _vm.LoadAsync();

        Assert.True(_vm.IsEmpty);
        Assert.False(_vm.CheckProvidersCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task CheckProviders_AsksOncePerSeason_AndShowsWhatTheySayNow()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        _edits.Set(Show, Imdb(1, 2), 7.5);
        _edits.Set(Show, Imdb(2, 1), 8.5);
        await _vm.LoadAsync();
        _provider.SeasonCalls.Clear();
        _provider.ImdbSeasonCalls.Clear();
        _provider.Imdb[(1, 2)] = 8.8; // IMDb has it by now

        await _vm.CheckProvidersCommand.ExecuteAsync(null);

        Assert.Equal([1, 2], _provider.SeasonCalls);
        Assert.Equal([1, 2], _provider.ImdbSeasonCalls); // OMDb's part of the refresh is kept, not asked twice
        Assert.Equal(["OMDb 9.0", "OMDb 8.8", "OMDb 8.0"], _vm.Rows.Select(r => r.Sources[1].ToString()));
        Assert.Equal("Reset to 8.8", Row(1, 2).ResetLabel);
        Assert.Equal("Providers checked.", _vm.Status);
        Assert.Empty(_hub.Recent);
    }

    [AvaloniaFact]
    public async Task ASeasonThatCouldNotBeChecked_IsCounted_AndTheOthersStillAre()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        _edits.Set(Show, Imdb(2, 1), 8.5);
        await _vm.LoadAsync();
        _provider.FailSeason = 1;

        await _vm.CheckProvidersCommand.ExecuteAsync(null);

        Assert.Equal("1 season couldn't be checked.", _vm.Status);
        Assert.Equal("Couldn't check every edited rating with its provider.", Assert.Single(_hub.Recent).Message);

        _provider.FailSeason = null;
        await _vm.CheckProvidersCommand.ExecuteAsync(null);
        Assert.Equal("Providers checked.", _vm.Status);
        Assert.Empty(_hub.Recent);
    }

    [AvaloniaFact]
    public async Task TypingARating_SavesIt_AndAnInvalidOneGoesBack()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        await _vm.LoadAsync();
        var row = Row(1, 1);

        row.Draft = "6,25";
        await _vm.SaveDraftAsync(row);
        Assert.Equal(6.3, _edits.ForShow(Show)[Imdb(1, 1)]);
        Assert.Equal("6.3", row.Draft);
        Assert.Equal("Game of Thrones S01E01 saved.", _vm.Status);

        row.Draft = "11";
        await _vm.SaveDraftAsync(row);
        Assert.Equal(6.3, _edits.ForShow(Show)[Imdb(1, 1)]);
        Assert.Equal("6.3", row.Draft);
        Assert.Equal("Enter a number from 1 to 10.", _vm.Status);
    }

    [AvaloniaFact]
    public async Task Reset_DropsTheEdit_AndTheRow()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        _edits.Set(Show, Imdb(1, 2), 7.5);
        await _vm.LoadAsync();

        await _vm.ResetCommand.ExecuteAsync(Row(1, 1));
        Assert.Equal("Game of Thrones S01E01 now shows the IMDb rating.", _vm.Status);

        await _vm.ResetCommand.ExecuteAsync(Row(1, 2)); // no provider score: the episode shows none
        Assert.Empty(_edits.ForShow(Show));
        Assert.Empty(_vm.Rows);
        Assert.Equal("Game of Thrones S01E02 has no IMDb rating now.", _vm.Status);
    }

    [AvaloniaFact]
    public async Task UndoingAReset_PutsTheEditBack()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        await _vm.LoadAsync();
        await _vm.ResetCommand.ExecuteAsync(Row(1, 1));
        Assert.Equal("Game of Thrones S01E01 edit removed", _notice.Text);

        await _notice.UndoCommand.ExecuteAsync(null);

        Assert.Equal(9.5, _edits.ForShow(Show)[Imdb(1, 1)]);
        Assert.Equal("9.5", Row(1, 1).Draft);
        Assert.Null(_vm.Status);
    }

    [AvaloniaFact]
    public async Task Reset_WithAScoreThatChangedSinceTheRowWasBuilt_KeepsTheEdit_AndShowsTheNewScore()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        await _vm.LoadAsync();
        var stale = Row(1, 1);
        _provider.Imdb[(1, 1)] = 6.5;
        await _cache.RefreshEpisodeRatingsAsync(Show, 1, Ct); // a title page refreshed the season meanwhile

        await _vm.ResetCommand.ExecuteAsync(stale);

        Assert.Equal(9.5, _edits.ForShow(Show)[Imdb(1, 1)]);
        Assert.Equal("Reset to 6.5", Row(1, 1).ResetLabel);
        Assert.Equal("That rating changed. The list is up to date now.", _vm.Status);
    }

    [AvaloniaFact]
    public async Task Reset_WithAnEditChangedSinceTheRowWasBuilt_KeepsTheNewEdit()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        await _vm.LoadAsync();
        var stale = Row(1, 1);
        _edits.Set(Show, Imdb(1, 1), 3.0);

        await _vm.ResetCommand.ExecuteAsync(stale);

        Assert.Equal(3.0, _edits.ForShow(Show)[Imdb(1, 1)]);
        Assert.Equal("3.0", Row(1, 1).ManualScore);
    }

    [AvaloniaFact]
    public async Task LeavingSettings_StopsACheckInProgress_AndTheListStaysAsItWas()
    {
        await StoreShow();
        _edits.Set(Show, Imdb(1, 1), 9.5);
        _edits.Set(Show, Imdb(2, 1), 8.5);
        await _vm.LoadAsync();
        var before = _vm.Rows;
        _provider.SeasonCalls.Clear();
        _provider.Hold = new TaskCompletionSource();

        var check = _vm.CheckProvidersCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => _provider.SeasonCalls.Count == 1);
        Assert.Equal("Checking 1 of 2…", _vm.Status);
        Assert.False(_vm.ResetCommand.CanExecute(Row(1, 1)));
        Assert.False(_vm.CanEdit);
        _vm.Stop();
        _provider.Hold.SetResult();
        await check;

        Assert.Same(before, _vm.Rows);
        Assert.Null(_vm.Status);
        Assert.False(_vm.IsBusy);
        Assert.Equal([1], _provider.SeasonCalls);
    }

    [AvaloniaFact]
    public async Task TheSettingsPage_OpensTheList_InAScrollerOfItsOwn_WithALongShowNameTrimmed()
    {
        var longName = string.Join(' ', Enumerable.Repeat("The Extraordinarily Long Running Show", 6));
        _provider.Name = longName;
        await StoreShow();
        for (var episode = 1; episode <= 12; episode++) _edits.Set(Show, Imdb(1, episode), 7.0);
        var settings = new SettingsViewModel(
            _stack.Settings, new ReelCabin.Core.Players.PlayerDetector(_ => false, () => [], _hub),
            _hub, () => Task.FromResult<string?>(null), _ => { }, editedRatings: _vm);
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Width = 520, Height = 600, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var heading = view.FindControl<Button>("EditedRatingsHeading")!;
            var scroller = view.FindControl<ScrollViewer>("EditedRatingsScroller")!;
            Assert.True(heading.IsEffectivelyVisible);
            Assert.False(scroller.IsEffectivelyVisible);

            heading.Command!.Execute(null);
            await Ui.WaitUntil(() => _vm.Rows.Count == 12 && !_vm.IsBusy);
            window.UpdateLayout();
            var list = view.GetVisualDescendants().OfType<EditedRatingsView>().Single();

            Assert.True(list.IsEffectivelyVisible);
            Assert.True(view.FindControl<ToggleSwitch>("ContinueWatchingRatingsSwitch")!.IsEffectivelyVisible, "The settings stay on the page.");
            Assert.True(scroller.Bounds.Height <= 360.5, "The list grows the page instead of scrolling.");
            Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "Twelve rows fit without scrolling.");
            var rows = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("listRow")).ToList();
            Assert.NotEmpty(rows);
            Assert.Single(rows.Select(r => Math.Round(r.Bounds.Height)).Distinct()); // one height, whatever the text
            Assert.All(rows, row =>
            {
                Assert.InRange(row.Bounds.Width, 300, list.Bounds.Width);
                var box = row.GetVisualDescendants().OfType<TextBox>().Single();
                Assert.True(box.IsEffectivelyEnabled, "The rating can't be typed in.");
                var button = row.GetVisualDescendants().OfType<Button>().Single();
                Assert.True(button.Bounds.Right <= row.Bounds.Width + 0.5, "The button is pushed off the row.");
            });

            heading.Command!.Execute(null);
            Ui.Flush();
            Assert.False(list.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Provider : IMetadataProvider, IRatingLookup
    {
        private static readonly string[] Names = ["Winter Is Coming", "The Kingsroad", "Lord Snow"];

        public string Name { get; set; } = "Game of Thrones";

        /// <summary>IMDb's score by (season, episode). An episode not listed has none.</summary>
        public Dictionary<(int Season, int Episode), double> Imdb { get; } = [];

        public List<int> SeasonCalls { get; } = [];

        /// <summary>The seasons IMDb's scores were asked for.</summary>
        public List<int> ImdbSeasonCalls { get; } = [];

        public bool FailImdb { get; set; }

        public int? FailSeason { get; set; }

        /// <summary>While set, a season is answered only once this completes.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
            Task.FromResult(new TitleDetails(tmdbId, kind, Name, 2011, 2019, null, 8.4, null, 60, [1, 2], Ongoing: false, ImdbId: ImdbId));

        public async Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct)
        {
            SeasonCalls.Add(season);
            if (Hold is { } hold) await hold.Task.WaitAsync(ct);
            if (season == FailSeason) throw new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB answered 500.");

            return season == 1
                ? new SeasonDetails(1, Enumerable.Range(1, 12).Select(n =>
                    new EpisodeDetails(1, n, n <= Names.Length ? Names[n - 1] : $"Episode {n}", 55, null, Rating: 7.0, VoteCount: 10)).ToList())
                : new SeasonDetails(2, [new EpisodeDetails(2, 1, "The North Remembers", 55, null, Rating: 7.0, VoteCount: 10)]);
        }

        Task<ImdbRating?> IRatingLookup.GetTitleAsync(string imdbId, CancellationToken ct) => Task.FromResult<ImdbRating?>(new ImdbRating(9.2, 1000));

        Task<IReadOnlyDictionary<int, ImdbRating>> IRatingLookup.GetSeasonAsync(string showImdbId, int season, CancellationToken ct)
        {
            ImdbSeasonCalls.Add(season);
            if (FailImdb) throw new MetadataUnavailableException(UnavailableReason.ServerError, "OMDb answered 500.");

            return Task.FromResult<IReadOnlyDictionary<int, ImdbRating>>(
                Imdb.Where(p => p.Key.Season == season).ToDictionary(p => p.Key.Episode, p => new ImdbRating(p.Value, 100)));
        }

        public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) => throw new NotSupportedException();

        public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) => throw new NotSupportedException();
    }
}
