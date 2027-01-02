using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Party;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class TitleViewModelTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public TitleViewModelTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub);
    }

    private async Task<TitleViewModel> Loaded(int titleId)
    {
        var page = _t.Page(titleId);
        await page.RefreshAsync();
        return page;
    }

    // Season 1 of show 2: E04 half-way (file 24), E05 not started (file 25), E06 watched (file 26).
    private void AddShow()
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark",
            FakeLibrary.Season(2, 1,
                FakeLibrary.Episode(204, 1, 4, "Alone", 24, position: 1390),
                FakeLibrary.Episode(205, 1, 5, "Dark Matter", 25),
                FakeLibrary.Episode(206, 1, 6, "Choices", 26, watched: true),
                FakeLibrary.Episode(207, 1, 7, "Nobody has this", null)));
    }

    // ---- Refresh, the updated time and the checks made on opening ----

    private static readonly DateTimeOffset FetchedAt = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private void AddMovie(int id = 1, DateTimeOffset? updated = null)
    {
        _library.Details[id] = FakeLibrary.Movie(id, "Klaus") with { UpdatedAt = updated };
        _library.Next[id] = id * 10;
    }

    [AvaloniaFact]
    public async Task ThePosterMenu_ChangesThePoster_AndAnOnlineTitleOnlyShowsAndSavesIt()
    {
        AddMovie();
        _library.Posters[1] = new PosterState(1, TitleKind.Movie, 949, "/chosen.jpg", "/default.jpg");
        _t.Dialogs = CardDialogs.None with { ChoosePoster = picker => picker.ResetCommand.ExecuteAsync(null) };
        var page = await Loaded(1);

        var entries = page.PosterMenu();
        Assert.Equal(["View full size", "Save poster", "Change poster"], entries.Select(e => e.Header));
        await entries.Choose("Change poster");
        Assert.Contains("poster:1:", _library.Edits);

        _t.Search.Details = new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, "x", 7.9, "/h.jpg", 170, []);
        var online = _t.OnlinePage(949, TitleKind.Movie);
        await online.RefreshAsync();
        Assert.Equal(["View full size", "Save poster"], online.PosterMenu().Select(e => e.Header));
    }

    [AvaloniaFact]
    public async Task SavePoster_CopiesTheOriginal_UnderTheTitlesNameAndYear()
    {
        var dir = Directory.CreateTempSubdirectory("reelcabin-poster-").FullName;
        try
        {
            var (original, small, target) = (Path.Combine(dir, "original.jpg"), Path.Combine(dir, "small.jpg"), Path.Combine(dir, "saved.jpg"));
            await File.WriteAllTextAsync(original, "original", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(small, "small", TestContext.Current.CancellationToken);
            _library.Details[1] = FakeLibrary.Movie(1, "Who: Me?");
            _library.Next[1] = 10;
            var suggested = new List<string>();
            var here = true;
            _t.Posters = new PosterLoader((_, width, _) => Task.FromResult(width != ImageCache.OriginalWidth ? small : here ? original : null));
            _t.Dialogs = CardDialogs.None with
            {
                PickSavePicture = name =>
                {
                    suggested.Add(name);
                    return Task.FromResult<string?>(target);
                },
            };
            var page = await Loaded(1);

            await page.PosterMenu().Choose("Save poster");
            Assert.Equal(["Who Me (1999).jpg"], suggested);
            Assert.Equal("original", await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken));

            here = false; // offline: the one on this PC
            await page.PosterMenu().Choose("Save poster");
            Assert.Equal("small", await File.ReadAllTextAsync(target, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ThePosterViewer_ShowsThePagesPoster_ThenTheLargeOne_AndSaysWhySavingFailed()
    {
        var dir = Directory.CreateTempSubdirectory("reelcabin-viewer-").FullName;
        try
        {
            string Picture(string name, int width, int height)
            {
                using var bitmap = new SkiaSharp.SKBitmap(width, height);
                bitmap.Erase(SkiaSharp.SKColors.Teal);
                using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
                var path = Path.Combine(dir, name);
                File.WriteAllBytes(path, data.ToArray());
                return path;
            }

            var large = new TaskCompletionSource<string?>();
            var dialog = new PosterViewerDialog(
                new PosterPicture(Picture("small.png", 200, 300), _ => large.Task, () => Task.FromResult<string?>("Couldn't save the poster: full")),
                new Size(1280, 720));
            dialog.Show();
            var picture = dialog.FindControl<Image>("Picture")!;
            await Ui.WaitUntil(() => picture.Source is not null);
            var before = picture.Source;

            large.SetResult(Picture("large.png", 1000, 1000)); // not every poster is two by three
            await Ui.WaitUntil(() => !ReferenceEquals(picture.Source, before));
            Ui.Flush();
            dialog.UpdateLayout();
            var frame = dialog.FindControl<Border>("Frame")!;
            Assert.Equal(frame.Height, frame.Width, 1.0);
            Assert.True(dialog.Bounds.Height <= 720);

            dialog.FindControl<Button>("SaveButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Ui.WaitUntil(() => dialog.FindControl<TextBlock>("Problem")!.Text == "Couldn't save the poster: full");
            dialog.Close();
            Assert.Null(picture.Source);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task RightClickingThePoster_OpensItsMenu()
    {
        AddMovie();
        var page = await Loaded(1);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 920, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();

        var poster = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Poster");
        var at = poster.TranslatePoint(new Point(poster.Bounds.Width / 2, poster.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        Ui.Flush();

        Assert.True(poster.ContextMenu!.IsOpen);
        Assert.Equal(["View full size", "Save poster", "Change poster"], poster.ContextMenu.Items.OfType<MenuItem>().Select(i => i.Header as string));
        window.Close();
    }

    [AvaloniaFact]
    public async Task UpdatedText_SaysHowLongAgo_OrThatNothingWasFetched()
    {
        AddMovie(1, FetchedAt);
        AddMovie(2);
        var now = _t.Clock.GetUtcNow();

        var known = await Loaded(1);
        var unknown = await Loaded(2);

        Assert.Equal("Updated " + RelativeTime.Format(FetchedAt, now), known.UpdatedText);
        Assert.Equal("Not updated yet", unknown.UpdatedText);
        Assert.False(string.IsNullOrEmpty(known.UpdatedTooltip));
        Assert.True(known.ShowUpdated);
    }

    [AvaloniaFact]
    public async Task UpdatedText_CountsUp_WhileThePageIsOpen()
    {
        AddMovie(1, _t.Clock.GetUtcNow());
        var page = await Loaded(1);
        page.Opened();
        Assert.Equal("Updated just now", page.UpdatedText);
        var seen = new List<string?>();
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TitleViewModel.UpdatedText)) seen.Add(page.UpdatedText);
        };

        _t.Clock.Advance(TimeSpan.FromMinutes(5));
        Ui.Flush();

        Assert.Equal("Updated 5 min ago", page.UpdatedText);
        Assert.NotEmpty(seen);
        page.Closed();
    }

    [AvaloniaFact]
    public async Task UpdatedText_KeepsCountingUp_WhenThePageIsOpenedAgainAfterBeingLeft()
    {
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue); // the opening check must not reload the page
        AddMovie(1, _t.Clock.GetUtcNow());
        var page = await Loaded(1);
        page.Closed(); // the viewer went to another page
        _t.Clock.Advance(TimeSpan.FromMinutes(5));
        Ui.Flush();

        page.Opened(); // and came back
        var raised = 0;
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TitleViewModel.UpdatedText)) raised++;
        };
        _t.Clock.Advance(TimeSpan.FromMinutes(2));
        Ui.Flush();

        Assert.True(raised > 0, "the text was not told to update");
        Assert.Equal("Updated 7 min ago", page.UpdatedText);
        page.Closed();
    }

    [AvaloniaFact]
    public async Task RefreshButton_IsHidden_ForAViewer()
    {
        AddMovie(1, FetchedAt);
        _t.Search.CanRefresh = false;

        var page = await Loaded(1);

        Assert.False(page.CanRefresh);
        Assert.Equal("Updated " + RelativeTime.Format(FetchedAt, _t.Clock.GetUtcNow()), page.UpdatedText); // the time still shows
    }

    [AvaloniaFact]
    public async Task Refresh_RefetchesTheTitle_AndReloadsThePage()
    {
        AddMovie(1, FetchedAt);
        var page = await Loaded(1);
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with { UpdatedAt = _t.Clock.GetUtcNow() };

        await page.RefreshNowCommand.ExecuteAsync(null);

        Assert.Contains("refresh:101", _t.Search.RefreshCalls);
        Assert.Equal("Updated just now", page.UpdatedText);
        Assert.Null(page.RefreshNote);
        Assert.Equal("Refresh", page.RefreshText);
    }

    [AvaloniaTheory]
    [InlineData(RefreshState.Cooldown, "Try again in 40 s")]
    [InlineData(RefreshState.Offline, "Offline")]
    [InlineData(RefreshState.Limited, "OMDb request limit reached. Try again later.")]
    [InlineData(RefreshState.NoKey, "Add an OMDb key in Settings")]
    [InlineData(RefreshState.KeyRejected, "OMDb rejected the key. Check it in Settings.")]
    [InlineData(RefreshState.Failed, "OMDb isn't answering. Try again later.")]
    public async Task Refresh_ThatDidNotUpdate_ShowsAShortReason_AndKeepsTheOldTime(RefreshState state, string note)
    {
        AddMovie(1, FetchedAt);
        var page = await Loaded(1);
        var retry = state == RefreshState.Cooldown ? _t.Clock.GetUtcNow().AddSeconds(40) : (DateTimeOffset?)null;
        // The service that could not answer comes with the outcome, as the refresher sends it.
        MetadataProblem? problem = state switch
        {
            RefreshState.Limited => new(UnavailableReason.RateLimited, ApiService.Omdb),
            RefreshState.NoKey => new(UnavailableReason.NoKey, ApiService.Omdb),
            RefreshState.KeyRejected => new(UnavailableReason.KeyRejected, ApiService.Omdb),
            RefreshState.Failed => new(UnavailableReason.ServerError, ApiService.Omdb),
            _ => null,
        };
        _t.Search.Outcome = new RefreshOutcome(state, retry, Problem: problem);
        var before = page.UpdatedText;

        await page.RefreshNowCommand.ExecuteAsync(null);

        Assert.Equal(note, page.RefreshNote);
        Assert.Equal(before, page.UpdatedText);
    }

    [AvaloniaFact]
    public async Task Refresh_OverTheLimit_SaysWhenItFrees_WhenItIsKnown()
    {
        AddMovie(1, FetchedAt);
        var page = await Loaded(1);
        var frees = _t.Clock.GetUtcNow().AddMinutes(20);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.Limited, frees);

        await page.RefreshNowCommand.ExecuteAsync(null);

        Assert.Equal($"Request limit reached. Try again at {ProblemText.Clock(frees, _t.Clock)}.", page.RefreshNote);
    }

    [AvaloniaFact]
    public async Task OpeningALibraryTitle_RunsTheDailyCheckOnce()
    {
        AddMovie(1, FetchedAt);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue);
        var page = _t.Page(1);

        await page.RefreshAsync();
        await page.RefreshAsync();
        await Ui.WaitUntil(() => _t.Search.RefreshCalls.Count > 0);

        Assert.Equal(["due:101"], _t.Search.RefreshCalls);
    }

    [AvaloniaFact]
    public async Task TheDailyCheck_StartsOnceThePageShowsWhatItLoaded()
    {
        AddMovie(1, FetchedAt);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue);
        var page = _t.Page(1);
        var name = _library.Details[1]!.Name;
        (string Name, int Rows, bool CanPlay)? shown = null;
        _t.Search.OnRefresh = _ => shown ??= (page.Header.Name, page.Rows.Count, page.CanPlay);

        await page.RefreshAsync();

        Assert.Equal((name, page.Rows.Count, page.CanPlay), shown);
    }

    [AvaloniaFact]
    public async Task ADailyCheckThatUpdated_ReloadsThePage()
    {
        AddMovie(1, FetchedAt);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.Updated);
        _t.Search.OnRefresh = _ => _library.Details[1] = FakeLibrary.Movie(1, "Klaus renamed") with { UpdatedAt = _t.Clock.GetUtcNow() };
        var page = _t.Page(1);

        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Header.Name == "Klaus renamed");

        Assert.Equal("Updated just now", page.UpdatedText);
    }

    [AvaloniaFact]
    public async Task OpeningALibraryShow_StoresItsMissingSeasons_AndShowsThem()
    {
        AddShow();
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue);
        _t.OnFillSeasons = id =>
        {
            _library.Details[id] = FakeLibrary.Show(id, "Dark",
                FakeLibrary.Season(id, 1, FakeLibrary.Episode(205, 1, 5, "Dark Matter", 25)),
                FakeLibrary.Season(id, 2, FakeLibrary.Episode(301, 2, 1, "Beginnings and Endings", null)));
            return true;
        };
        var page = _t.Page(2);

        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Seasons.Count == 2);

        Assert.Equal([(2, 102)], _t.SeasonFills);
    }

    [AvaloniaFact]
    public async Task OpeningAMovie_AsksForNoSeasons()
    {
        AddMovie(1, FetchedAt);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue);
        var page = _t.Page(1);

        await page.RefreshAsync();
        await Ui.WaitUntil(() => _t.Search.RefreshCalls.Count > 0);
        Ui.Flush();

        Assert.Empty(_t.SeasonFills);
    }

    [AvaloniaFact]
    public async Task APageOpenedFromSearch_ConfirmsInsteadOfRunningTheDailyCheck()
    {
        AddMovie(1, FetchedAt);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue);
        var page = _t.Page(1, confirmOnOpen: true);

        await page.RefreshAsync();
        await Ui.WaitUntil(() => _t.Search.RefreshCalls.Count > 0);

        Assert.Equal(["confirm:101"], _t.Search.RefreshCalls);
    }

    [AvaloniaFact]
    public async Task AConfirmThatWasSkipped_ShowsNoNote()
    {
        AddMovie(1, FetchedAt);
        _t.Search.Outcome = new RefreshOutcome(RefreshState.Cooldown, _t.Clock.GetUtcNow().AddSeconds(30));
        var page = _t.Page(1, confirmOnOpen: true);

        await page.RefreshAsync();
        await Ui.WaitUntil(() => _t.Search.RefreshCalls.Count > 0);
        Ui.Flush();

        Assert.Null(page.RefreshNote);
    }

    [AvaloniaFact]
    public async Task AViewersPage_RunsNoChecks()
    {
        AddMovie(1, FetchedAt);
        AddShow();
        _t.Search.CanRefresh = false;
        var movie = _t.Page(1, confirmOnOpen: true);
        var show = _t.Page(2);

        await movie.RefreshAsync();
        await show.RefreshAsync();
        Ui.Flush();

        Assert.Empty(_t.Search.RefreshCalls);
        Assert.Empty(_t.SeasonFills);
    }

    [AvaloniaFact]
    public async Task APageForATitleWithoutATmdbId_OffersNoRefresh()
    {
        _library.Details[3] = FakeLibrary.Movie(3, "Some File") with { TmdbId = null, Offline = true };

        var page = await Loaded(3);

        Assert.False(page.CanRefresh);
        Assert.False(page.ShowUpdated);
        Assert.Empty(_t.Search.RefreshCalls);
    }

    [AvaloniaFact]
    public async Task AnOnlinePage_ShowsTheFetchTime_AndRefreshes()
    {
        _t.Search.Details = new TitleDetails(603, TitleKind.Movie, "The Matrix", 1999, null, "A hacker.", 8.2, null, 136, [],
            FetchedAt: FetchedAt);
        var page = _t.OnlinePage(603, TitleKind.Movie);
        await page.RefreshAsync();
        Ui.Flush();
        Assert.Equal("Updated " + RelativeTime.Format(FetchedAt, _t.Clock.GetUtcNow()), page.UpdatedText);
        Assert.True(page.CanRefresh);

        await page.RefreshNowCommand.ExecuteAsync(null);

        Assert.Contains("refresh:603", _t.Search.RefreshCalls);
    }

    [AvaloniaFact]
    public async Task PlayButton_Text()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        Assert.Equal("Play", (await Loaded(1)).PlayText);

        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", position: 3730);
        var resumed = await Loaded(1);
        Assert.Equal("Resume from 01:02:10", resumed.PlayText);
        Assert.Equal(3730 / 6000.0, resumed.PlayProgress, 3);

        AddShow();
        _library.Next[2] = 24;
        var show = await Loaded(2);
        Assert.Equal("Resume S01E04 from 00:23:10", show.PlayText);
        Assert.Equal("Resume S01E04", show.PlayLabel);

        _library.Next[2] = 25;
        var next = await Loaded(2);
        Assert.Equal("Play S01E05", next.PlayText);
        Assert.False(next.HasPlayProgress);

    }

    [AvaloniaFact]
    public async Task Length_ShowsUnderTheYear_ForAMovieOnly()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with { RuntimeMin = 95 };
        Assert.Equal("1 h 35 min", (await Loaded(1)).LengthText);

        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with { RuntimeMin = 120 };
        Assert.Equal("2 h", (await Loaded(1)).LengthText);

        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with { RuntimeMin = 42 };
        Assert.Equal("42 min", (await Loaded(1)).LengthText);

        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        Assert.False((await Loaded(1)).HasLengthText);

        AddShow();
        _library.Details[2] = _library.Details[2] with { RuntimeMin = 45 };
        Assert.Null((await Loaded(2)).LengthText);
    }

    [AvaloniaFact]
    public async Task PlayButton_WithoutAPlayer_OpensSettings()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        _t.Player = null;
        var page = await Loaded(1);

        Assert.Equal("Choose a player", page.PlayText);
        Assert.True(page.PlayCommand.CanExecute(null));
        await page.PlayCommand.ExecuteAsync(null);

        Assert.Equal(1, _t.SettingsOpened);
        Assert.Empty(_t.Playback.Played);
    }

    [AvaloniaFact]
    public async Task PlayButton_StartsTheFile_OffTheUiThread_AndIgnoresASecondClickWhileStarting()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        var page = await Loaded(1);
        var gate = new TaskCompletionSource();
        _t.Playback.PlayGate = gate.Task;
        var uiThread = Environment.CurrentManagedThreadId;

        var first = page.PlayCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => _t.Playback.Played.Count == 1);
        page.PlayCommand.Execute(null); // the player is still starting
        gate.SetResult();
        await first;

        var played = Assert.Single(_t.Playback.Played);
        Assert.Equal((10, false), (played.FileId, played.FromStart));
        Assert.NotEqual(uiThread, played.ThreadId);
    }

    [AvaloniaFact]
    public async Task Launcher_IgnoresAStartWhileAnotherIsStarting()
    {
        var gate = new TaskCompletionSource();
        _t.Playback.PlayGate = gate.Task;

        var first = _t.Launcher.PlayAsync(10);
        await Ui.WaitUntil(() => _t.Playback.Played.Count == 1);
        await _t.Launcher.PlayAsync(11); // returns at once
        gate.SetResult();
        await first;
        await _t.Launcher.PlayAsync(12); // the guard is open again

        Assert.Equal([10, 12], _t.Playback.Played.Select(p => p.FileId));
    }

    [AvaloniaFact]
    public async Task PlayButton_StaysOff_UntilThePlayerIsOpen()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        var page = await Loaded(1);
        var open = new TaskCompletionSource();
        _t.Playback.OpenGate = open.Task;

        var play = page.PlayCommand.ExecuteAsync(null); // the process is there at once, its window is not
        await Ui.WaitUntil(() => _t.Playback.Waits == 1);
        Ui.Flush();
        Assert.False(page.PlayCommand.CanExecute(null));

        open.SetResult();
        await play;
        Assert.True(page.PlayCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Launcher_IgnoresTheSameStart_UntilThePlayerIsOpen_ButNotAnother()
    {
        var open = new TaskCompletionSource();
        _t.Playback.OpenGate = open.Task;

        var first = _t.Launcher.PlayAsync(10);
        await Ui.WaitUntil(() => _t.Playback.Waits == 1);
        await _t.Launcher.PlayAsync(10); // returns at once
        var inVlc = _t.Launcher.PlayAsync(10, "vlc"); // another player after all
        await Ui.WaitUntil(() => _t.Playback.Waits == 2);
        var other = _t.Launcher.PlayAsync(11); // the wrong film was picked
        await Ui.WaitUntil(() => _t.Playback.Waits == 3);
        await _t.Launcher.PlayAsync(11);

        open.SetResult();
        await Task.WhenAll(first, inVlc, other);
        await _t.Launcher.PlayAsync(11); // open, so it can start over

        Assert.Equal([10, 10, 11, 11], _t.Playback.Played.Select(p => p.FileId));
        Assert.Equal([null, "vlc", null, null], _t.Playback.Players);
    }

    [AvaloniaFact]
    public async Task Launcher_LogsAFailedStart_InsteadOfThrowing()
    {
        _t.Playback.PlayGate = Task.FromException(new IOException("disk gone"));

        await _t.Launcher.PlayAsync(10);

        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Error && e.Message == "Couldn't start playback: disk gone");
    }

    // ---- Watch together ----

    private PartyWorld WithParty()
    {
        var world = new PartyWorld(_hub, _t.Playback);
        _t.Party = world.Bar;
        world.Parties.Room = PartyWorld.Room();
        return world;
    }

    [AvaloniaFact]
    public async Task WatchTogether_StartsASessionOnThePlayFile()
    {
        AddShow();
        _library.Next[2] = 25;
        var world = WithParty();
        var page = await Loaded(2);
        Assert.True(page.CanWatchTogether);

        await page.WatchTogetherCommand.ExecuteAsync(null);

        Assert.Contains("create 25", world.Parties.Calls);
        await Ui.WaitUntil(() => world.Bar.IsVisible);
        Assert.Empty(_t.Playback.Played); // the room's player, not a solo one
    }

    [AvaloniaFact]
    public async Task WatchTogether_Refused_LogsTheReason()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        var world = WithParty();
        world.Parties.Available = false;
        var page = await Loaded(1);

        await page.WatchTogetherCommand.ExecuteAsync(null);

        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Warning && e.Message == PartySession.TurnSharingOnReason);
        Assert.DoesNotContain(world.Parties.Calls, c => c.StartsWith("create", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task WatchTogether_ShowsOnlyWithAFileToStart_AndARunThatHasRooms()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        Assert.False((await Loaded(1)).CanWatchTogether); // no watch together in this run

        WithParty();
        Assert.True((await Loaded(1)).CanWatchTogether);

        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", missing: true);
        var missing = await Loaded(1);
        Assert.False(missing.CanWatchTogether);
        Assert.False(missing.WatchTogetherCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task EpisodeMenu_WatchTogether_StartsThatEpisode()
    {
        AddShow();
        _library.Next[2] = 25;
        var world = WithParty();
        var page = await Loaded(2);

        var menu = page.Seasons[0].Episodes[0].PlaybackMenu(); // E04, file 24
        var entry = Assert.Single(menu, e => e.Header == "Watch together");
        Assert.Equal("Resume", menu[0].Header);
        await entry.Run!();

        Assert.Contains("create 24", world.Parties.Calls);
        Assert.DoesNotContain(page.Seasons[0].Episodes[3].PlaybackMenu(), e => e.Header == "Watch together"); // no file
    }

    [AvaloniaFact]
    public async Task EpisodeMenu_HasNoWatchTogether_InARunWithoutRooms()
    {
        AddShow();
        var page = await Loaded(2);

        Assert.DoesNotContain(page.Seasons[0].Episodes[0].PlaybackMenu(), e => e.Header == "Watch together");
    }

    [AvaloniaFact]
    public async Task Page_ShowsPosterDescriptionRatingAndYear()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _t.Posters = Posters.Local([]);
        var page = await Loaded(1);
        await Ui.WaitUntil(() => page.PosterLocalPath is not null);

        Assert.Equal("Klaus", page.Header.Name);
        Assert.Equal("About Klaus", page.Overview);
        Assert.Equal("1999", page.YearText);
        Assert.Equal("\u2605 7.4", page.RatingText);
        Assert.Null(page.Tag);
    }

    [AvaloniaFact]
    public async Task Page_OfShowsRunningYears_ShowsTheRange_AndTagsAnUnidentifiedTitle()
    {
        AddShow();
        _library.Details[3] = FakeLibrary.Movie(3, "x") with { Offline = true };

        Assert.Equal("2015\u20132022", (await Loaded(2)).YearText);
        Assert.Equal("Not identified", (await Loaded(3)).Tag); // a run is going, or about to
    }

    [AvaloniaTheory]
    [InlineData(UnavailableReason.RateLimited, "Not identified (request limit)")]
    [InlineData(UnavailableReason.NoKey, "Not identified (no key)")]
    [InlineData(UnavailableReason.KeyRejected, "Not identified (key rejected)")]
    [InlineData(UnavailableReason.ServerError, "Not identified (no answer)")]
    [InlineData(UnavailableReason.Refused, "Not identified (request refused)")]
    [InlineData(UnavailableReason.Offline, "Not identified (offline)")]
    public async Task AnUnidentifiedTitle_IsTaggedWithWhatIdentificationWaitsFor(UnavailableReason reason, string tag)
    {
        _library.Details[3] = FakeLibrary.Movie(3, "x") with { Offline = true };
        _hub.SetIdentificationPause(new MetadataProblem(reason, ApiService.Tmdb));

        Assert.Equal(tag, (await Loaded(3)).Tag);
    }

    [AvaloniaFact]
    public async Task Seasons_ShowWatchedState()
    {
        AddShow();
        var page = await Loaded(2);

        var season = Assert.Single(page.Seasons);
        Assert.Equal("Season 1", season.Name);
        var episodes = season.Episodes;
        Assert.Equal(["E04", "E05", "E06", "E07"], episodes.Select(e => e.Label));
        Assert.Equal([false, false, true, false], episodes.Select(e => e.IsWatched));
        Assert.Equal("23:10", episodes[0].StatusText); // half-way
        Assert.True(episodes[0].Progress is > 0 and < 1);
        Assert.Equal("", episodes[1].StatusText);
        Assert.Equal("Watched", episodes[2].StatusText);
        Assert.Equal("No file", episodes[3].StatusText);
        Assert.False(episodes[3].CanPlay);
        Assert.Equal("Mark unwatched", episodes[2].WatchedText);
    }

    [AvaloniaFact]
    public async Task Rename_Inline_UpdatesDisplay()
    {
        AddShow();
        var page = await Loaded(2);

        page.Header.BeginRenameCommand.Execute(null);
        Assert.True(page.Header.IsEditing);
        Assert.Equal("Dark", page.Header.EditText);
        page.Header.EditText = "Dunkel";
        await page.Header.CommitRenameCommand.ExecuteAsync(null);

        Assert.Contains("rename:Title:2:Dunkel", _library.Edits);
        Assert.Equal("Dunkel", page.Header.Name);
        Assert.False(page.Header.IsEditing);

        var season = page.Seasons[0];
        season.BeginRenameCommand.Execute(null);
        season.EditText = "Part one";
        await season.CommitRenameCommand.ExecuteAsync(null);
        Assert.Contains($"rename:Season:{LibraryIds.Season(2, 1)}:Part one", _library.Edits);
        Assert.Equal("Part one", page.Seasons[0].Name);

        var episode = page.Seasons[0].Episodes[1];
        episode.BeginRenameCommand.Execute(null);
        episode.EditText = "Matter";
        await episode.CommitRenameCommand.ExecuteAsync(null);
        Assert.Contains("rename:Episode:205:Matter", _library.Edits);
        Assert.Equal("Matter", page.Seasons[0].Episodes[1].Name);
    }

    [AvaloniaFact]
    public async Task Rename_Empty_ClearsTheOverride_AndCancelChangesNothing()
    {
        AddShow();
        var page = await Loaded(2);

        page.Header.BeginRenameCommand.Execute(null);
        page.Header.EditText = "  ";
        await page.Header.CommitRenameCommand.ExecuteAsync(null);
        Assert.Contains("rename:Title:2:", _library.Edits); // null name: the override goes

        var episode = page.Seasons[0].Episodes[0];
        episode.BeginRenameCommand.Execute(null);
        episode.EditText = "Typed and dropped";
        episode.CancelRenameCommand.Execute(null);
        Assert.False(episode.IsEditing);
        Assert.DoesNotContain(_library.Edits, e => e.Contains("Typed and dropped"));
    }

    [AvaloniaFact]
    public async Task Rename_UnchangedName_DoesNotWrite()
    {
        AddShow();
        var page = await Loaded(2);

        page.Header.BeginRenameCommand.Execute(null);
        await page.Header.CommitRenameCommand.ExecuteAsync(null);

        Assert.Empty(_library.Edits);
    }

    [AvaloniaFact]
    public async Task Hide_RemovesFromGrids()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Klaus"));
        _library.TitleCards.Add(FakeLibrary.Card(5, "Coco"));
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        var grid = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(), new PageActions(_ => { }, _ => { }, _ => { }));
        await grid.RefreshAsync();
        Assert.Equal(2, grid.Items.Count);
        var page = await Loaded(1);
        Assert.Equal("Hide", page.HideText);

        await page.ToggleHiddenCommand.ExecuteAsync(null);
        await grid.RefreshAsync();

        Assert.Contains("hidden:Title:1:True", _library.Edits);
        Assert.Equal(["Coco"], grid.Items.Select(c => c.Name));
        Assert.True(page.Header.IsHidden);
        Assert.Equal("Show", page.HideText);

        await page.ToggleHiddenCommand.ExecuteAsync(null);
        Assert.Contains("hidden:Title:1:False", _library.Edits);
    }

    [AvaloniaFact]
    public async Task Hide_Season_AndEpisode()
    {
        AddShow();
        var page = await Loaded(2);

        await page.Seasons[0].ToggleHiddenCommand.ExecuteAsync(null);
        await page.Seasons[0].Episodes[1].ToggleHiddenCommand.ExecuteAsync(null);

        Assert.Contains($"hidden:Season:{LibraryIds.Season(2, 1)}:True", _library.Edits);
        Assert.Contains("hidden:Episode:205:True", _library.Edits);
        Assert.True(page.Seasons[0].IsHidden);
        Assert.Equal("Show", page.Seasons[0].Episodes[1].HideText);
    }

    [AvaloniaFact]
    public async Task FixMatch_AsksForTheTitle_AndMovesItsFile()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", fileId: 10);
        _library.FilePathsById[10] = @"D:\Films\Klaus.2019.mkv";
        _t.MatchAnswer = new MatchAnswer(new SearchCandidate(12, TitleKind.Show, "Klaus Show", null, 2001, 5, 6.0, null, null));
        var page = await Loaded(1);

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Equal([new MatchQuestion("Klaus", TitleKind.Movie, "Klaus.2019.mkv")], _t.MatchesAsked);
        Assert.Contains("fix:10:12:Show", _library.Edits);
        Assert.Equal(1, _t.Identified); // identification runs for the siblings the fix requeued
    }

    [AvaloniaFact]
    public async Task FixMatch_ToAFilm_AsksFirst_WhenTheFilesAreNamedLikeEpisodes()
    {
        AddShow();
        _library.FilePathsById[24] = @"D:\Shows\Show\Show.S01E01.mkv";
        _t.MatchAnswer = new MatchAnswer(new SearchCandidate(12, TitleKind.Movie, "Show: The Film", null, 2001, 5, 6.0, null, null));
        _t.ConfirmAnswer = false;
        var page = await Loaded(2);

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Equal("Match episodes to a film?", Assert.Single(_t.Confirmations).Question);
        Assert.Empty(_library.Edits);
    }

    private static EpisodeRepair Repair(int fileId, RepairKind kind) => new(
        fileId, $@"Dark\S01E0{fileId % 10}.mkv", kind == RepairKind.Correction ? "auto" : "user", "S01E05",
        [new EpisodeNumber(1, 4)], "S01E04 \u00b7 Alone", null, kind, "The season and episode numbers in the name")
    {
        Seen = new CurrentMatch(2, "auto", 1.0, "matched", [205], null),
    };

    [AvaloniaFact]
    public async Task CheckEpisodes_AppliesTheTickedCorrections_AndLeavesTheViewersOwnMatchesUnticked()
    {
        AddShow();
        _library.Repairs = id => new EpisodeRepairProposal(id, "Dark", [Repair(24, RepairKind.Correction), Repair(25, RepairKind.Override)], [], 3);
        ConfirmEpisodeRepairViewModel? shown = null;
        _t.RepairAnswer = model => shown = model;
        var page = await Loaded(2);

        Assert.True(page.CanCheckEpisodes);
        await page.CheckEpisodesCommand.ExecuteAsync(null);

        Assert.Equal([true, false], shown!.Changes.Select(r => r.Include));
        Assert.Equal("Fix 1 file", shown.ApplyText);
        Assert.Contains("applyrepair:2:24", _library.Edits);
        Assert.Empty(_t.Confirmations);
        Assert.Null(page.Notice);
    }

    [AvaloniaFact]
    public async Task CheckEpisodes_AsksBeforeChangingAMatchTheViewerMade()
    {
        AddShow();
        _library.Repairs = id => new EpisodeRepairProposal(id, "Dark", [Repair(25, RepairKind.Override)], [], 0);
        _t.RepairAnswer = model =>
        {
            model.Changes[0].Include = true;
            return model;
        };
        _t.ConfirmAnswer = false;
        var page = await Loaded(2);

        await page.CheckEpisodesCommand.ExecuteAsync(null);

        Assert.Equal("Change 1 match you made?", Assert.Single(_t.Confirmations).Question);
        Assert.DoesNotContain(_library.Edits, e => e.StartsWith("applyrepair", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task CheckEpisodes_WithNothingToChange_SaysSo_AndCancelChangesNothing()
    {
        AddShow();
        var messages = new List<string>();
        _t.Dialogs = CardDialogs.None with { Message = m => { messages.Add(m); return Task.CompletedTask; } };
        var page = await Loaded(2);

        await page.CheckEpisodesCommand.ExecuteAsync(null);
        Assert.Equal(["Every file is on the right episode."], messages);

        _library.Repairs = id => new EpisodeRepairProposal(id, "Dark", [Repair(24, RepairKind.Correction)], [], 0);
        await page.CheckEpisodesCommand.ExecuteAsync(null);
        Assert.DoesNotContain(_library.Edits, e => e.StartsWith("applyrepair", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task FixMatch_ForSeveralFiles_NamesTheFirst_AndCancellingChangesNothing()
    {
        AddShow();
        _library.FilePathsById[24] = @"D:\Shows\Show\S01E01.mkv";
        _library.FilePathsById[25] = @"D:\Shows\Show\S01E02.mkv";
        _library.FilePathsById[26] = @"D:\Shows\Show\S01E03.mkv";
        var page = await Loaded(2);

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Equal("S01E01.mkv and 2 more files", Assert.Single(_t.MatchesAsked).File);
        Assert.Empty(_library.Edits);
    }

    [AvaloniaTheory]
    [InlineData(false, KeyState.Ok, "Connect to the internet to fix this match")]
    [InlineData(true, KeyState.Missing, "Add a TMDB or OMDb key in Settings")]
    [InlineData(true, KeyState.Rejected, "TMDB rejected the key. Check it in Settings.")]
    public async Task FixMatch_WithoutTmdb_SaysWhy_AndAsksNothing(bool online, KeyState key, string message)
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _hub.SetOnline(online);
        _hub.SetKeyState(key);
        var page = await Loaded(1);

        page.FixMatchCommand.Execute(null);

        Assert.Empty(_t.MatchesAsked);
        Assert.Equal(message, page.Notice);
    }

    [AvaloniaFact]
    public async Task FixMatch_WhenTmdbCannotAnswer_ShowsTheReason_AndKeepsTheOldMatch()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.OnFixMatch = _ => throw new MetadataUnavailableException(UnavailableReason.Offline);
        var page = await Loaded(1);

        await PickFirst(page, 11, TitleKind.Movie);

        Assert.Equal("Connect to the internet to fix this match", page.Notice);
        Assert.Equal(0, _t.Identified);
        Assert.Equal("Klaus", page.Header.Name);
    }

    private async Task PickFirst(TitleViewModel page, int tmdbId, TitleKind kind)
    {
        _t.MatchAnswer = new MatchAnswer(new SearchCandidate(tmdbId, kind, "Better match", null, 2019, 50, 8.1, null, null));
        await page.FixMatchCommand.ExecuteAsync(null);
    }

    [AvaloniaFact]
    public async Task FixMatch_MovesToTheNewTitle_WhenTheFileLeftThisOne()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        var page = await Loaded(1);

        await PickFirst(page, 111, TitleKind.Movie);

        Assert.Equal([FakeLibrary.MatchedTitleId(111)], _t.Replaced);
        Assert.Equal(0, _t.WentBack);
    }

    [AvaloniaFact]
    public async Task FixMatch_MovesEveryFileOfAShow()
    {
        AddShow(); // files 24, 25, 26
        var page = await Loaded(2);

        await PickFirst(page, 99, TitleKind.Show);

        Assert.Equal(["fix:24:99:Show", "fix:25:99:Show", "fix:26:99:Show"], _library.Edits);
        Assert.False(_library.Details.ContainsKey(2)); // nothing is left behind on the old title
        Assert.Equal(3, _library.Details[FakeLibrary.MatchedTitleId(99)].Files.Count);
        Assert.Equal([FakeLibrary.MatchedTitleId(99)], _t.Replaced);
        Assert.Equal(1, _t.Identified);
    }

    [AvaloniaFact]
    public async Task FixMatch_MovesEveryFileOfAFlatFolderTitle()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus") with
        {
            Files =
            [
                new FileView(10, "Klaus.mkv", "Klaus.mkv", false, false, 0, 0, false),
                new FileView(11, "Klaus (extended).mkv", "Klaus (extended).mkv", false, false, 0, 0, false),
            ],
        };
        var page = await Loaded(1);

        await PickFirst(page, 99, TitleKind.Movie);

        Assert.Equal(["fix:10:99:Movie", "fix:11:99:Movie"], _library.Edits);
        Assert.False(_library.Details.ContainsKey(1));
    }

    [AvaloniaFact]
    public async Task FixMatch_StopsAtTheFirstFailure_AndSaysHowManyMoved()
    {
        AddShow();
        _library.OnFixMatch = file =>
        {
            if (file == 25) throw new MetadataUnavailableException(UnavailableReason.Offline);
        };
        var page = await Loaded(2);

        await PickFirst(page, 99, TitleKind.Show);

        Assert.Equal(["fix:24:99:Show"], _library.Edits); // 25 failed before it moved, 26 was never tried
        Assert.Equal("Connect to the internet to fix this match. Moved 1 of 3 files.", page.Notice);
        Assert.Equal(1, _t.Identified); // what moved is identified
        Assert.True(_library.Details.ContainsKey(2)); // the title still has files, so the page stays
        Assert.Empty(_t.Replaced);
        Assert.Equal(0, _t.WentBack);
    }

    private async Task<TitleViewModel> PickedByHand()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Wrong", fileId: 10) with { PickedByHand = true };
        _t.MatchAnswer = MatchAnswer.Automatic;
        return await Loaded(1);
    }

    private void IdentifyMovesTheFile()
    {
        _library.Details.Remove(1);
        _library.Details[7] = FakeLibrary.Movie(7, "Right", fileId: 10);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_IsOffered_OnlyForAPickByHand()
    {
        var picked = await PickedByHand();
        _t.MatchAnswer = null;
        await picked.FixMatchCommand.ExecuteAsync(null);
        Assert.True(_t.MatchesAsked[^1].Automatic);

        _library.Details[2] = FakeLibrary.Movie(2, "Heat");
        await (await Loaded(2)).FixMatchCommand.ExecuteAsync(null);
        Assert.False(_t.MatchesAsked[^1].Automatic);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_SaysItIsSearching_ThenFollowsTheFile()
    {
        var search = new TaskCompletionSource();
        _t.OnIdentify = () => search.Task;
        var page = await PickedByHand();

        var running = page.FixMatchCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => _t.Identified == 1);

        Assert.Equal(["forget:1"], _library.Edits);
        Assert.Equal("Searching again\u2026", page.Notice);

        IdentifyMovesTheFile();
        search.SetResult();
        await running;

        Assert.Equal([7], _t.Replaced);
        Assert.Equal(0, _t.WentBack);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_WhileIdentificationWaitsForTheRequestLimit_KeepsThePick_AndSaysUntilWhen()
    {
        var free = _t.Clock.GetUtcNow().AddMinutes(30);
        var page = await PickedByHand();
        _hub.SetIdentificationPause(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, free));

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Empty(_library.Edits); // the pick is not taken back for files that would only wait
        Assert.Equal(0, _t.Identified);
        Assert.Equal($"TMDB request limit reached. Try again at {ProblemText.Clock(free)}.", page.Notice);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_WhenTheLimitRunsOutMidSearch_SaysSo()
    {
        var page = await PickedByHand();
        _t.OnIdentify = () =>
        {
            _hub.SetIdentificationPause(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb));
            return Task.CompletedTask;
        };

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Equal("OMDb request limit reached. Try again later.", page.Notice);
    }

    [AvaloniaFact]
    public async Task FixMatch_StaysOpenToThePersonsOwnRequests_WhileIdentificationWaitsForTheLimit()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _hub.SetIdentificationPause(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb));
        var page = await Loaded(1);

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Single(_t.MatchesAsked); // background work is paused at its share. A search by hand still has requests
        Assert.Null(page.Notice);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_StaysWhenTheSameTitleIsFound()
    {
        var page = await PickedByHand();

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Empty(_t.Replaced);
        Assert.Equal(0, _t.WentBack);
        Assert.Null(page.Notice);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_DoesNotMoveAPageThatWasLeft()
    {
        var search = new TaskCompletionSource();
        _t.OnIdentify = () => search.Task;
        var page = await PickedByHand();
        var running = page.FixMatchCommand.ExecuteAsync(null);
        await Ui.WaitUntil(() => _t.Identified == 1);

        page.Closed();
        IdentifyMovesTheFile();
        search.SetResult();
        await running;

        Assert.Empty(_t.Replaced);
        Assert.Equal(0, _t.WentBack);
    }

    [AvaloniaFact]
    public async Task MatchAutomatically_Offline_SaysWhy_AndChangesNothing()
    {
        var page = await PickedByHand();
        _hub.SetOnline(false);

        await page.FixMatchCommand.ExecuteAsync(null);

        Assert.Empty(_library.Edits);
        Assert.Equal(0, _t.Identified);
        Assert.Equal("Connect to the internet to fix this match", page.Notice);
    }

    [AvaloniaFact]
    public async Task NotAMovieOrShow_MarksEveryFile_AfterConfirm_AndGoesBack()
    {
        AddShow();
        var page = await Loaded(2);

        _t.AsideAnswer = _ => null;
        await page.NotMediaCommand.ExecuteAsync(null);
        Assert.Empty(_library.Edits);
        Assert.Equal(0, _t.WentBack);

        _t.AsideAnswer = question => question.Answer();
        await page.NotMediaCommand.ExecuteAsync(null);

        Assert.Equal([("Dark", 3), ("Dark", 3)], _t.AsideAsked.Select(a => (a.Name, a.Chosen.Count)));
        Assert.Equal(["aside:24,25,26:ignored"], _library.Edits);
        Assert.Equal(1, _t.WentBack);
    }

    [AvaloniaFact]
    public async Task RenameBox_AfterARefresh_KeepsTheTextAndDoesNotSelectIt()
    {
        AddShow();
        var page = await Loaded(2);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 920, Content = view };
        window.Show();
        Ui.Flush();
        List<string?> Texts() => view.GetVisualDescendants().OfType<RenameBox>().Where(b => b.IsEffectivelyVisible).Select(b => b.Text).ToList();
        RenameBox Box() => view.GetVisualDescendants().OfType<RenameBox>().Single(b => b.IsEffectivelyVisible);

        page.Seasons[0].Episodes[1].BeginRenameCommand.Execute(null);
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
        Assert.Equal("Dark Matter", Box().SelectedText); // a fresh edit selects the whole name, to type over it

        Box().Text = "Dark Matter, extended";
        Box().CaretIndex = Box().Text!.Length;
        await page.RefreshAsync(); // a scan changed the library while the viewer was typing
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();

        Assert.Equal(["Dark Matter, extended"], Texts());
        Assert.Equal("", Box().SelectedText);
        Assert.Equal("Dark Matter, extended".Length, Box().CaretIndex);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MarkWatched_TogglesEpisode()
    {
        AddShow();
        var page = await Loaded(2);
        var episode = page.Seasons[0].Episodes[1];
        Assert.Equal("Mark watched", episode.WatchedText);

        await episode.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Contains("watched:25:True", _library.Edits);
        Assert.True(page.Seasons[0].Episodes[1].IsWatched);

        await page.Seasons[0].Episodes[1].ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Contains("watched:25:False", _library.Edits);
        Assert.False(page.Seasons[0].Episodes[1].IsWatched);
    }

    private static List<(int? FileId, bool Watched, double PositionS)> EpisodeStates(TitleViewModel page) =>
        page.Seasons.SelectMany(s => s.Episodes).Select(e => (e.FileId, e.IsWatched, e.PositionS)).ToList();

    [AvaloniaFact]
    public async Task MarkWatched_OnAShow_SetsTheShowsOwnMark_AndUnmarkingGivesEveryEpisodeBack()
    {
        AddShow();
        var page = await Loaded(2);
        var before = EpisodeStates(page);
        Assert.Equal("Mark watched", page.WatchedText);

        await page.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal(["showwatched:2:True"], _library.Edits);
        Assert.Equal("Mark unwatched", page.WatchedText);
        Assert.Equal(before, EpisodeStates(page)); // the page keeps showing what each episode is

        await page.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal(["showwatched:2:True", "showwatched:2:False"], _library.Edits);
        Assert.Equal("Mark watched", page.WatchedText);
        Assert.Equal(before, EpisodeStates(page));
        Assert.Empty(_t.Confirmations); // nothing is lost, so nothing is asked
    }

    [AvaloniaFact]
    public async Task MarkWatched_OnAMovie_UnmarkingKeepsAMidwayPlace()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", position: 1500, watched: true, fileId: 10);
        _library.Next[1] = 10;
        var page = await Loaded(1);
        Assert.Equal("Mark unwatched", page.WatchedText);

        await page.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal(["watched:10:False"], _library.Edits);
        var file = Assert.Single(_library.Details[1].Files);
        Assert.Equal((false, 1500.0), (file.Watched, file.PositionS));
        Assert.Equal("Resume from 00:25:00", page.PlayText);
    }

    [AvaloniaFact]
    public async Task AMovieWatchedOnARemovedCopy_OffersMarkUnwatched_WhichTakesItBackThroughTheCopyLeft()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", fileId: 10) with { Watched = true };
        _library.Next[1] = 10;
        var page = await Loaded(1);
        Assert.Equal("Mark unwatched", page.WatchedText);

        await page.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal(["watched:10:False"], _library.Edits);
        Assert.Equal("Mark watched", page.WatchedText);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarkEveryEpisode_AsksFirst_ThenReplacesWhatEveryEpisodeSays(bool watched)
    {
        AddShow();
        var page = await Loaded(2);

        await (watched ? page.MarkEpisodesWatchedCommand : page.MarkEpisodesUnwatchedCommand).ExecuteAsync(null);

        var asked = Assert.Single(_t.Confirmations);
        Assert.Equal(
            new ConfirmPrompt(
                watched ? "Mark every episode watched?" : "Mark every episode unwatched?",
                "This can't be undone.",
                watched ? "Mark watched" : "Mark unwatched"),
            asked);
        Assert.Equal([$"episodeswatched:2:{watched}"], _library.Edits);
        Assert.All(EpisodeStates(page).Where(e => e.FileId is not null), e => Assert.Equal(watched, e.Watched));
        Assert.Equal(1390, page.Seasons[0].Episodes[0].PositionS); // E04 keeps the place it was left at
        Assert.Equal("Mark watched", page.WatchedText); // the show's own mark is another thing, and stays as it was
        Assert.Equal((!watched, watched), (page.CanMarkEpisodesWatched, page.CanMarkEpisodesUnwatched));
    }

    [AvaloniaFact]
    public async Task ResetProgress_OfAShow_AsksFirst_ThenEveryEpisodeIsUnwatched()
    {
        AddShow();
        var page = await Loaded(2);
        Assert.True(page.CanResetProgress);

        await page.ResetTitleProgressCommand.ExecuteAsync(null);

        Assert.Equal("Every episode becomes unwatched. This can't be undone.", Assert.Single(_t.Confirmations).Detail);
        Assert.Equal(["resettitles:2"], _library.Edits);
        Assert.All(EpisodeStates(page), e => Assert.False(e.Watched));
        Assert.Equal(0, page.Seasons[0].Episodes[0].PositionS);
        Assert.False(page.CanResetProgress);
    }

    [AvaloniaFact]
    public async Task ResetProgress_OfAMovie_AsksNothing_AndIsOfferedOnlyWithProgress()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", fileId: 10) with { Watched = true };
        _library.Details[3] = FakeLibrary.Movie(3, "Coco", fileId: 30);
        var page = await Loaded(1);
        Assert.True(page.ShowMore);

        await page.ResetTitleProgressCommand.ExecuteAsync(null);

        Assert.Empty(_t.Confirmations);
        Assert.Equal(["resettitles:1"], _library.Edits);
        Assert.Equal("Mark watched", page.WatchedText);
        Assert.False((await Loaded(3)).CanResetProgress);
    }

    [AvaloniaFact]
    public async Task MarkEveryEpisode_Cancelled_ChangesNothing()
    {
        AddShow();
        var page = await Loaded(2);
        var before = EpisodeStates(page);
        _t.ConfirmAnswer = false;

        await page.MarkEpisodesWatchedCommand.ExecuteAsync(null);
        await page.MarkEpisodesUnwatchedCommand.ExecuteAsync(null);

        Assert.Equal(2, _t.Confirmations.Count);
        Assert.Empty(_library.Edits);
        Assert.Equal(before, EpisodeStates(page));
        Assert.Equal("Mark watched", page.WatchedText);
    }

    [AvaloniaFact]
    public async Task MarkEveryEpisode_IsForShows_AndOnlyWhereItWouldChangeSomething()
    {
        AddShow();
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", fileId: 10);
        _library.Details[3] = FakeLibrary.Show(3, "New", FakeLibrary.Season(3, 1, FakeLibrary.Episode(301, 1, 1, "Pilot", 31)));

        var started = await Loaded(2);
        var untouched = await Loaded(3);
        var movie = await Loaded(1);

        Assert.Equal((true, true), (started.CanMarkEpisodesWatched, started.CanMarkEpisodesUnwatched));
        Assert.Equal((true, false), (untouched.CanMarkEpisodesWatched, untouched.CanMarkEpisodesUnwatched));
        Assert.Equal((false, false), (movie.CanMarkEpisodesWatched, movie.CanMarkEpisodesUnwatched));
    }

    [AvaloniaFact]
    public async Task Episode_MarkedUnwatched_KeepsItsPlace_AndResetProgressForgetsIt()
    {
        AddShow();
        var page = await Loaded(2);
        var episode = page.Seasons[0].Episodes[0]; // E04, left at 23:10

        await episode.ToggleWatchedCommand.ExecuteAsync(null);
        await episode.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal((false, 1390.0), (episode.IsWatched, episode.PositionS));
        Assert.Equal(["Resume", "Play from start", "-", "Mark watched", "Reset progress"], episode.PlaybackMenu().Headers());
        Assert.Equal(["Media info", "Open in File Explorer"], episode.FileMenu().Headers());

        await episode.PlaybackMenu().Choose("Reset progress");

        Assert.Equal("reset:24", _library.Edits[^1]);
        Assert.Equal((false, 0.0), (episode.IsWatched, episode.PositionS));
        Assert.Equal(["Play", "-", "Mark watched"], episode.PlaybackMenu().Headers());
    }

    [AvaloniaFact]
    public async Task Episode_PlayIn_StartsItsFileInThePlayerPicked()
    {
        AddShow();
        _t.Players.AddRange([new("mpc-hc", "MPC-HC", true), new("vlc", "VLC", false)]);
        var page = await Loaded(2);
        var episode = page.Seasons[0].Episodes[1]; // E05, file 25

        Assert.Equal("Play", episode.PlayText);
        Assert.Equal(["Play", "Set audio & subtitles", "-", "Mark watched"], episode.PlaybackMenu().Headers());
        var split = Assert.IsType<MenuEntry>(episode.PlaybackMenu().Entry("Play").Split);
        Assert.Equal("Play in", split.Header);
        var players = split.Submenu!();
        Assert.Equal(["VLC"], players.Headers());

        await players.Choose("VLC");
        await episode.PlaybackMenu().Choose("Play");

        Assert.Equal([25, 25], _t.Playback.Played.Select(p => p.FileId));
        Assert.Equal(["vlc", null], _t.Playback.Players);
    }

    [AvaloniaFact]
    public async Task Episode_ResetProgress_UnwatchesAWatchedEpisode()
    {
        AddShow();
        var page = await Loaded(2);
        var episode = page.Seasons[0].Episodes[2]; // E06, watched
        Assert.Equal(["Play", "-", "Reset progress"], episode.PlaybackMenu().Headers());

        await episode.PlaybackMenu().Choose("Reset progress");

        Assert.Equal(["reset:26"], _library.Edits);
        Assert.False(episode.IsWatched);
    }

    [AvaloniaFact]
    public async Task MarkWatched_Movie_UsesItsFile()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", fileId: 10);
        var page = await Loaded(1);

        await page.ToggleWatchedCommand.ExecuteAsync(null);

        Assert.Equal(["watched:10:True"], _library.Edits);
    }

    private static DeletePreview PreviewOf(params DeleteFile[] files) => new(1, "Klaus", files);

    [AvaloniaFact]
    public async Task Delete_ShowsFiles_RequiresConfirm()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Preview = PreviewOf(new DeleteFile(10, @"D:\Movies\Klaus.mkv", 4_000_000_000), new DeleteFile(11, @"D:\Movies\Klaus (2).mkv", 1_000));
        DeletePreview? shown = null;
        var answer = false;
        _t.ConfirmDelete = preview => { shown = preview; return Task.FromResult(answer); };
        var page = await Loaded(1);

        await page.DeleteCommand.ExecuteAsync(null);

        Assert.Same(_library.Preview, shown);
        Assert.DoesNotContain("delete", _library.Edits); // declined: nothing was sent to the Recycle Bin

        answer = true;
        await page.DeleteCommand.ExecuteAsync(null);
        Assert.Contains("delete", _library.Edits);
    }

    [AvaloniaFact]
    public void ConfirmDeleteDialog_ListsEveryPath()
    {
        var preview = PreviewOf(new DeleteFile(10, @"D:\Movies\Klaus.mkv", 4_000_000_000), new DeleteFile(11, @"D:\Movies\Klaus (2).mkv", 1_000));
        var dialog = new ConfirmDeleteDialog(preview);
        dialog.Show();

        var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        var buttons = dialog.GetVisualDescendants().OfType<Button>().Select(b => b.Content).ToList();

        Assert.Contains(@"D:\Movies\Klaus.mkv", texts);
        Assert.Contains(@"D:\Movies\Klaus (2).mkv", texts);
        Assert.Contains("Moves files to the Recycle Bin when Windows allows it.", texts);
        Assert.Contains("Delete 2 files of Klaus?", texts);
        Assert.DoesNotContain("May be deleted permanently", texts);
        Assert.Contains("Delete", buttons);
        Assert.Contains("Cancel", buttons);
        dialog.Close();
    }

    [AvaloniaFact]
    public void ConfirmDeleteDialog_NotesAFileThatMayBeDeletedPermanently()
    {
        var preview = PreviewOf(new DeleteFile(10, @"\\nas\movies\Klaus.mkv", 1, MayDeletePermanently: true));
        var dialog = new ConfirmDeleteDialog(preview);
        dialog.Show();

        var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

        Assert.Contains("Delete 1 file of Klaus?", texts);
        Assert.Contains("May be deleted permanently", texts);
        dialog.Close();
    }

    [AvaloniaTheory]
    [InlineData("Delete", true)]
    [InlineData("Cancel", false)]
    public async Task ConfirmDeleteDialog_ReturnsTheButtonPressed(string button, bool expected)
    {
        var owner = new Window();
        owner.Show();
        var answer = new Dialogs { Owner = owner }.ConfirmDeleteAsync(PreviewOf(new DeleteFile(10, @"D:\Klaus.mkv", 1)));
        Ui.Flush();

        var dialog = Assert.Single(owner.OwnedWindows);
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == button)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(expected, await answer);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task Delete_ShowsTheResult_IncludingFilesThatStayed()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Preview = PreviewOf(new DeleteFile(10, @"D:\Movies\Klaus.mkv", 1), new DeleteFile(11, @"E:\Klaus 2.mkv", 1, true));
        _library.DeleteResult = new DeleteResult([@"D:\Movies\Klaus.mkv"], [new DeleteFailure(@"E:\Klaus 2.mkv", "Windows asked to delete it for good and you said no.", Declined: true)]);
        var page = await Loaded(1);

        await page.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(["Deleted 1 file.", "Kept Klaus 2.mkv: Windows asked to delete it for good and you said no."], page.DeleteSummary);
        Assert.Equal(0, _t.WentBack); // a file is still in the library
        page.DismissSummaryCommand.Execute(null);
        Assert.Empty(page.DeleteSummary);
    }

    [AvaloniaFact]
    public async Task Delete_GoesBack_WhenNoFileIsLeft()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Preview = PreviewOf(new DeleteFile(10, @"D:\Movies\Klaus.mkv", 1));
        _library.DeleteResult = new DeleteResult([@"D:\Movies\Klaus.mkv"], []);
        var page = await Loaded(1);
        var deleting = page.DeleteCommand.ExecuteAsync(null);
        _library.Details.Remove(1); // the rows went with the files
        await deleting;

        Assert.Equal(1, _t.WentBack);
        Assert.Contains(_hub.Recent, e => e.Message == "Deleted 1 file of Klaus.");
    }

    [AvaloniaFact]
    public async Task Delete_WithNothingOnDisk_SaysSo()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", missing: true);
        var page = await Loaded(1);

        await page.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(["No files on disk to delete."], page.DeleteSummary);
        Assert.DoesNotContain("delete", _library.Edits);
    }

    [AvaloniaFact]
    public async Task Missing_ShowsFileMissing_PlayDisabledWithReason()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", missing: true); // Next[1] stays null: nothing can be played
        var page = await Loaded(1);

        Assert.Equal("Play", page.PlayText);
        Assert.False(page.CanPlay);
        Assert.False(page.PlayCommand.CanExecute(null));
        Assert.Equal("File missing", page.PlayReason);
        Assert.True(page.HasPlayReason);

        AddShow();
        _library.Details[2] = FakeLibrary.Show(2, "Dark",
            FakeLibrary.Season(2, 1, FakeLibrary.Episode(204, 1, 4, "Alone", 24, missing: true), FakeLibrary.Episode(205, 1, 5, "Matter", 25)));
        _library.Next[2] = 25;
        var show = await Loaded(2);
        var gone = show.Seasons[0].Episodes[0];
        Assert.Equal("File missing", gone.StatusText);
        Assert.False(gone.CanPlay);
        Assert.True(show.Seasons[0].Episodes[1].CanPlay);
        Assert.True(show.CanPlay); // another episode can play
    }

    [AvaloniaFact]
    public async Task NothingPlayable_ButNotMissing_SaysNothingToPlay()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        var page = await Loaded(1);

        Assert.False(page.CanPlay);
        Assert.Equal("Nothing to play", page.PlayReason);
    }

    [AvaloniaFact]
    public async Task LaunchOnlyPlayer_AsksFinished()
    {
        var asked = new List<string>();
        _t.AskFinished = title => { asked.Add(title); return Task.FromResult<bool?>(true); };
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        var page = await Loaded(1);
        await page.PlayCommand.ExecuteAsync(null);

        await Task.Run(() => _t.Playback.RaiseAskFinished(10, "Klaus")); // the player closed: a background thread says so
        await Ui.WaitUntil(() => _t.Playback.Answers.Count == 1);

        Assert.Equal(["Klaus"], asked);
        Assert.Equal((10, true), _t.Playback.Answers[0]);
    }

    [AvaloniaFact]
    public async Task LaunchOnlyPlayer_AnswerNo_IsRecorded_AndDismissingRecordsNothing()
    {
        var answers = new Queue<bool?>([false, null]);
        _t.AskFinished = _ => Task.FromResult(answers.Dequeue());
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        var page = await Loaded(1);
        await page.PlayCommand.ExecuteAsync(null);

        await Task.Run(() => _t.Playback.RaiseAskFinished(10, "Klaus"));
        await Ui.WaitUntil(() => _t.Playback.Answers.Count == 1);
        await Task.Run(() => _t.Playback.RaiseAskFinished(10, "Klaus"));
        await Ui.WaitUntil(() => answers.Count == 0);
        Ui.Flush();

        Assert.Equal([(10, false)], _t.Playback.Answers);
    }

    [AvaloniaFact]
    public async Task LaunchOnlyPlayer_AnswerGoesToTheFileTheServiceNamed_NotTheLastOneClicked()
    {
        _t.AskFinished = _ => Task.FromResult<bool?>(true);

        // File 12 never started (missing, or no player). File 10's player closes meanwhile.
        await _t.Launcher.PlayAsync(10);
        await _t.Launcher.PlayAsync(12);
        await Task.Run(() => _t.Playback.RaiseAskFinished(10, "Klaus"));
        await Ui.WaitUntil(() => _t.Playback.Answers.Count == 1);

        Assert.Equal([(10, true)], _t.Playback.Answers);
    }

    [AvaloniaFact]
    public void FinishedPromptDialog_EnterAnswersNo()
    {
        var dialog = new FinishedPromptDialog("Klaus");
        dialog.Show();

        var byDefault = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault);

        Assert.Equal("No", byDefault.Content);
        dialog.Close();
    }

    [AvaloniaTheory]
    [InlineData("Yes", true)]
    [InlineData("No", false)]
    public async Task FinishedPrompt_ReturnsTheAnswer_AndNullWhenClosed(string button, bool expected)
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs { Owner = owner };

        var answer = dialogs.AskFinishedAsync("Klaus");
        Ui.Flush();
        Assert.Single(owner.OwnedWindows).GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == button)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(expected, await answer);

        var dismissed = dialogs.AskFinishedAsync("Klaus");
        Ui.Flush();
        Assert.Single(owner.OwnedWindows).Close();
        Assert.Null(await dismissed);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task FinishedPrompt_WithoutAWindow_RecordsNothing()
    {
        Assert.Null(await new Dialogs().AskFinishedAsync("Klaus"));
        Assert.False(await new Dialogs().ConfirmDeleteAsync(PreviewOf()));
    }

    [AvaloniaFact]
    public async Task ALibraryPage_ShowsItsGenres_ThenAsksForTheWholeCastOnce()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Heat") with
        {
            TmdbId = 949,
            Facts = new TitleFacts(["Crime"], [new PersonRef(1158, "Al Pacino")], []),
        };
        _t.Search.WithCast[(949, TitleKind.Movie)] = Online with
        {
            TmdbId = 949, Cast = [new CastMember(1158, "Al Pacino", "Vincent Hanna"), new CastMember(380, "Robert De Niro", "Neil McCauley")],
        };
        _t.Search.Outcome = new RefreshOutcome(RefreshState.NotDue); // an updated title is read again

        var page = await Loaded(1);
        await Ui.WaitUntil(() => page.Facts.Cast.Count == 2);
        await page.RefreshAsync();

        Assert.Equal(["Crime"], page.Facts.Genres.Select(g => g.Name));
        Assert.Equal(["Vincent Hanna", "Neil McCauley"], page.Facts.Cast.Select(c => c.Role));
        Assert.Equal([(949, TitleKind.Movie)], _t.Search.CastRequests);
    }

    [AvaloniaFact]
    public async Task AnActorsName_ShowsTheirPhotoOnHover_AndRightClickOffersChangePicture()
    {
        var people = Path.Combine(Path.GetTempPath(), "reelcabin-people-" + Guid.NewGuid().ToString("N"));
        _t.People = new PersonPhotos(new PosterLoader((path, _, _) => Task.FromResult<string?>("cache" + path)),
            new PersonPictures(people), () => Task.FromResult<byte[]?>(null), _ => Task.CompletedTask, _hub);
        _t.Search.Details = Online with
        {
            Cast = [new CastMember(1158, "Al Pacino", "Vincent Hanna", null, "/al.jpg"), new CastMember(5, "Nobody", "Extra")],
        };
        var page = _t.OnlinePage(603, TitleKind.Movie);
        await page.RefreshAsync();
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 920, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        Button NameOf(string name) =>
            view.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is FactLink l && l.Name == name);

        var al = NameOf("Al Pacino");
        var at = al.TranslatePoint(new Point(4, al.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        await Ui.WaitUntil(() => ((FactLink)al.DataContext!).Photo!.LocalPath is not null);
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        Ui.Flush();

        Assert.Equal("cache/al.jpg", Assert.IsType<PersonPhoto>(ToolTip.GetTip(al)).LocalPath);
        Assert.Null(ToolTip.GetTip(NameOf("Nobody"))); // no photo: no empty card
        Assert.True(al.ContextMenu!.IsOpen);
        Assert.Equal([PersonPhoto.ChangeEntry], al.ContextMenu.Items.OfType<MenuItem>().Select(i => i.Header as string));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AnOnlineShow_ListsTheCastItCameWith_AndFoldsALongOne()
    {
        _t.Search.Details = Online with
        {
            TmdbId = 1398,
            Kind = TitleKind.Show,
            Facts = new TitleFacts(["Drama"], [], []) { Producers = [] },
            Cast = Enumerable.Range(1, 12).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}")).ToList(),
            SeasonNames = new Dictionary<int, string>(),
            Extras = new TitleExtras(),
        };
        _t.Posters = Posters.Local([]);
        var page = _t.OnlinePage(1398, TitleKind.Show);
        await page.RefreshAsync();

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();

        Assert.Contains("Drama", texts);
        Assert.Contains("Actor 8", texts);
        Assert.Contains("Role 8", texts);
        Assert.DoesNotContain("Actor 9", texts);
        Assert.Contains("Show all 12", texts);
        Assert.Empty(_t.Search.CastRequests);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AnOnlineMovie_AlwaysShowsFullScrollableCast_WithNoToggle()
    {
        _t.Search.Details = Online with
        {
            Facts = new TitleFacts(["Action", "Science Fiction"], [], []),
            Cast = Enumerable.Range(1, 12).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}")).ToList(),
        };
        _t.Posters = Posters.Local([]);
        var page = _t.OnlinePage(603, TitleKind.Movie);
        await page.RefreshAsync();

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        var toggle = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CastToggle");
        var box = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CastBox");
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();

        Assert.False(toggle.IsEffectivelyVisible);
        Assert.True(box.IsEffectivelyVisible);
        Assert.Equal(12, page.Facts.FullCast.Count);
        Assert.Contains("Science Fiction", texts);
        Assert.Contains("Actor 9", texts);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AHugeCast_ScrollsInABoxOfItsOwn_AndFindsAnActorOrARole()
    {
        _t.Search.Details = Online with
        {
            Kind = TitleKind.Show,
            Cast = Enumerable.Range(1, 807).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}", 808 - i)).ToList(),
        };
        _t.Posters = Posters.Local([]);
        var page = _t.OnlinePage(1398, TitleKind.Show);
        page.Facts.ShowEpisodes = true;
        await page.RefreshAsync();
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 920, Content = view };
        window.Show();
        page.Facts.ToggleCommand.Execute(null);
        Ui.Flush();
        window.UpdateLayout();
        var box = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Content is ItemsControl { ItemsSource: var items } && ReferenceEquals(items, page.Facts.FullCast));
        var rows = box.GetVisualDescendants().OfType<Button>().Count(b => b.DataContext is FactLink);
        Shot(window, "REELCABIN_SHOT");

        Assert.True(box.Bounds.Height <= 280, $"box is {box.Bounds.Height} high");
        Assert.InRange(rows, 8, 40); // virtualized: only the rows in view exist
        Assert.Equal("807 episodes", page.Facts.FullCast[0].EpisodesText);
        // The box takes the place of the inline names: the lead shows once, in the box.
        Assert.Single(view.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.DataContext is FactLink { Name: "Actor 1" });

        view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "CastFilterBox").Text = "role 80";
        Ui.Flush();
        Shot(window, "REELCABIN_SHOT2");

        Assert.Equal(["Actor 80", "Actor 800", "Actor 801", "Actor 802", "Actor 803", "Actor 804", "Actor 805", "Actor 806", "Actor 807"],
            page.Facts.FullCast.Select(c => c.Name).Order(StringComparer.Ordinal));
        window.Close();

        static void Shot(Window window, string variable)
        {
            if (Environment.GetEnvironmentVariable(variable) is not { } path) return;

            using var frame = Assert.IsAssignableFrom<Avalonia.Media.Imaging.Bitmap>(window.CaptureRenderedFrame());
            frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    private static readonly TitleDetails Online = new(603, TitleKind.Movie, "The Matrix", 1999, null, "A hacker learns.", 8.2, "/m.jpg", 136, []);

    [AvaloniaFact]
    public async Task OnlineTitle_ShowsNotInLibraryTag_NoPlayButton()
    {
        _t.Search.Details = Online;
        _t.Posters = Posters.Local([]);
        var page = _t.OnlinePage(603, TitleKind.Movie);
        await page.RefreshAsync();

        Assert.True(page.IsOnline);
        Assert.Equal("Not in library", page.Tag);
        Assert.Equal("The Matrix", page.Header.Name);
        Assert.Equal("1999", page.YearText);
        Assert.Equal("\u2605 8.2", page.RatingText);
        Assert.Equal("A hacker learns.", page.Overview);
        Assert.False(page.ShowActions); // no Play, no edits, no delete
        Assert.Null(page.OfflineMessage);
        await Ui.WaitUntil(() => page.PosterLocalPath is not null);

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string).ToList();

        Assert.Contains("Not in library", texts);
        Assert.Contains("The Matrix", texts);
        Assert.DoesNotContain(buttons, b => b is not null && (b.StartsWith("Play") || b.StartsWith("Resume")));
        Assert.DoesNotContain("Delete from disk", buttons);
        Assert.DoesNotContain("Fix match", buttons);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(UnavailableReason.Offline, null, "Offline", "Connect to the internet to load details.")]
    [InlineData(UnavailableReason.NoKey, null, "No TMDB or OMDb key", "Add one in Settings.")]
    [InlineData(UnavailableReason.NoKey, ApiService.Tmdb, "No TMDB key", "Add one in Settings.")]
    [InlineData(UnavailableReason.KeyRejected, ApiService.Omdb, "OMDb rejected the key", "Check it in Settings.")]
    [InlineData(UnavailableReason.ServerError, ApiService.Tmdb, "TMDB isn't answering", "Try again later.")]
    [InlineData(UnavailableReason.RateLimited, ApiService.Omdb, "OMDb request limit reached", "Try again later.")]
    [InlineData(UnavailableReason.Refused, ApiService.Tmdb, "TMDB refused the request", null)]
    public async Task OnlineTitle_WhenTheSourceCannotAnswer_SaysWhichStateItIs(
        UnavailableReason reason, ApiService? service, string message, string? advice)
    {
        _t.Search.Details = null;
        _t.Search.Problem = new MetadataProblem(reason, service);
        var page = _t.OnlinePage(603, TitleKind.Movie);

        await page.RefreshAsync();

        Assert.Equal((message, advice), (page.OfflineMessage, page.OfflineAdvice));
        Assert.False(page.ShowActions);
        Assert.False(page.ShowDetails);
        Assert.Equal("Not in library", page.Tag);
    }

    [AvaloniaFact]
    public async Task OnlineTitle_OverTheLimit_SaysWhenItEnds_AndRetryLoadsThePage()
    {
        var free = _t.Clock.GetUtcNow().AddMinutes(20);
        _t.Search.Details = null;
        _t.Search.Problem = new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, free);
        var page = _t.OnlinePage(603, TitleKind.Movie);
        await page.RefreshAsync();
        Assert.Equal("TMDB request limit reached", page.OfflineMessage);
        Assert.Equal($"Try again at {ProblemText.Clock(free, _t.Clock)}.", page.OfflineAdvice);

        _t.Search.Details = Online;
        await page.RetryOnlineCommand.ExecuteAsync(null);

        Assert.Null(page.OfflineMessage);
        Assert.Null(page.OfflineAdvice);
        Assert.True(page.ShowDetails);
        Assert.Equal(Online.Name, page.Header.Name);
    }

    [AvaloniaFact]
    public async Task OnlineTitle_IsNotFetchedAgain_WhenTheLibraryChanges()
    {
        _t.Search.Details = Online;
        var page = _t.OnlinePage(603, TitleKind.Movie);
        await page.RefreshAsync();
        _t.Search.Details = Online with { Name = "Changed" };

        await page.RefreshAsync();

        Assert.Equal("The Matrix", page.Header.Name);
    }

    [AvaloniaFact]
    public async Task TitleGone_SaysSo()
    {
        var page = await Loaded(99);

        Assert.True(page.NotFound);
        Assert.Equal("This title isn't in the library anymore.", page.NotFoundText);
        Assert.False(page.ShowActions);
    }

    [AvaloniaFact]
    public async Task EditingText_SurvivesARefresh()
    {
        AddShow();
        var page = await Loaded(2);
        var episode = page.Seasons[0].Episodes[1];
        episode.BeginRenameCommand.Execute(null);
        episode.EditText = "Half typed";

        await page.RefreshAsync();

        var again = page.Seasons[0].Episodes[1];
        Assert.True(again.IsEditing);
        Assert.Equal("Half typed", again.EditText);
    }

    [AvaloniaFact]
    public async Task TitleView_ShowsPlayButton_Seasons_AndActions()
    {
        AddShow();
        _library.Next[2] = 24;
        var page = await Loaded(2);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 920, Content = view };
        window.Show();
        Ui.Flush();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        var play = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PlayButton");
        var watched = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "WatchedButton");

        Assert.Contains("Dark", texts);
        Assert.Contains("About Dark", texts);
        Assert.Contains("Season 1", texts);
        Assert.Contains("Dark Matter", texts);
        Assert.Contains("Watched", texts);
        Assert.True(play.IsEffectivelyVisible);
        Assert.Equal("Resume S01E04 from 00:23:10", ToolTip.GetTip(play));
        Assert.True(watched.IsEffectivelyVisible);
        Assert.Equal("Mark watched", ToolTip.GetTip(watched));
        Assert.DoesNotContain("Not in library", texts);
        var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MoreButton");
        Assert.Equal(
            ["Mark every episode watched", "Mark every episode unwatched", "Reset progress", "-", "Rename", "Fix match", "Check episodes",
                "Not a movie or show", "-", "Media info", "Open in File Explorer", "-", "Hide", "Move to Archive", "Delete from disk"],
            MoreMenu.Lines(more));
        window.Close();
    }

    [AvaloniaFact]
    public async Task TitleView_ControlsStayUnderPoster_WhenCastExpands_AndGenresSitAboveOverview()
    {
        var cast = Enumerable.Range(1, 14).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}")).ToList();
        var facts = new TitleFacts(["Action", "Comedy", "Thriller"], [], cast.Take(8).Select(c => new PersonRef(c.Id, c.Name)).ToList());
        _library.Details[1] = FakeLibrary.Movie(1, "Bullet Train", fileId: 10, position: 5988) with
        {
            TmdbId = 1,
            Overview = "Unlucky assassin Ladybug.",
            Facts = facts,
        };
        _library.Next[1] = 10;
        var page = await Loaded(1);
        page.Facts.ShowCast(1, TitleKind.Movie, cast);

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1100, Height = 900, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();

        var poster = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Poster");
        var play = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PlayButton");
        var watched = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "WatchedButton");
        var more = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MoreButton");
        var genre = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Action");
        var overview = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Unlucky assassin Ladybug.");

        var posterPos = poster.TranslatePoint(default, view)!.Value;
        var playBefore = play.TranslatePoint(default, view)!.Value;
        var genrePos = genre.TranslatePoint(default, view)!.Value;
        var overviewPos = overview.TranslatePoint(default, view)!.Value;

        Assert.Equal(posterPos.X, playBefore.X, precision: 1);
        Assert.True(playBefore.Y >= posterPos.Y + poster.Bounds.Height);
        Assert.True(genrePos.Y < overviewPos.Y);
        Assert.Equal("Resume from 01:39:48", ToolTip.GetTip(play));
        Assert.Equal("Mark watched", ToolTip.GetTip(watched));
        Assert.Equal("More actions", ToolTip.GetTip(more));

        page.Facts.ToggleCommand.Execute(null);
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();

        var playAfter = play.TranslatePoint(default, view)!.Value;
        Assert.Equal(playBefore.Y, playAfter.Y, precision: 1);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CastToggle_StaysUnderThePointer_WhenClickedBothWays()
    {
        var cast = Enumerable.Range(1, 120).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}")).ToList();
        var facts = new TitleFacts([], [], cast.Take(8).Select(c => new PersonRef(c.Id, c.Name)).ToList());
        _library.Details[1] = FakeLibrary.Show(1, "Brassic") with
        {
            TmdbId = 1,
            Overview = "Unlucky crew.",
            Facts = facts,
        };
        var page = await Loaded(1);
        page.Facts.ShowCast(1, TitleKind.Show, cast);

        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1100, Height = 900, Content = view };
        window.Show();
        Settle(window);

        var toggle = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CastToggle");
        Rect Where() => new(toggle.TranslatePoint(default, view)!.Value, toggle.Bounds.Size);

        var collapsed = Where();
        page.Facts.ToggleCommand.Execute(null);
        Settle(window);
        var expanded = Where();
        page.Facts.ToggleCommand.Execute(null);
        Settle(window);
        var collapsedAgain = Where();

        Assert.True(page.Facts.Expanded is false);
        Assert.Equal(collapsed, expanded);
        Assert.Equal(collapsed, collapsedAgain);
        window.Close();

        static void Settle(Window w)
        {
            Ui.Flush();
            w.UpdateLayout();
            Ui.Flush();
        }
    }

    // ---- Every file of the title, and files that are gone ----

    [AvaloniaFact]
    public async Task FixMatch_MovesTheVersionsAndMissingFilesThePageDoesNotList()
    {
        AddShow(); // lists files 24, 25, 26
        _library.UnlistedFiles[2] = [30, 31];
        var page = await Loaded(2);

        await PickFirst(page, 99, TitleKind.Show);

        Assert.Equal(["fix:24:99:Show", "fix:25:99:Show", "fix:26:99:Show", "fix:30:99:Show", "fix:31:99:Show"], _library.Edits);
    }

    [AvaloniaFact]
    public async Task NotAMovieOrShow_MarksTheFilesThePageDoesNotList_Too()
    {
        AddShow();
        _library.UnlistedFiles[2] = [30];
        var page = await Loaded(2);

        await page.NotMediaCommand.ExecuteAsync(null);

        Assert.Equal(["aside:24,25,26,30:ignored"], _library.Edits);
    }

    [AvaloniaFact]
    public async Task RemoveFromLibrary_ShowsForATitleWhoseFilesAreGone_AsksFirst_AndGoesBack()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", missing: true) with { CanRemoveMissing = true };
        var page = await Loaded(1);
        Assert.True(page.ShowRemoveMissing);

        _t.ConfirmAnswer = false;
        await page.RemoveMissingCommand.ExecuteAsync(null);
        Assert.Empty(_library.Edits);

        _t.ConfirmAnswer = true;
        await page.RemoveMissingCommand.ExecuteAsync(null);

        Assert.Equal(["removemissing:Title:1"], _library.Edits);
        Assert.Equal("Remove \"Klaus\" from the library?", _t.Confirmations[^1].Question);
        Assert.Equal(1, _t.WentBack);
    }

    [AvaloniaFact]
    public async Task RemoveFromLibrary_IsNotShown_WhileTheFolderIsUnavailable()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus", missing: true); // missing, and the library can't say it is gone
        var page = await Loaded(1);

        Assert.False(page.ShowRemoveMissing);
        Assert.Empty(page.Files[0].RowMenu());
    }

    [AvaloniaFact]
    public async Task AMissingEpisodesRow_OffersRemoveFromLibrary_AndThePageStays()
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark",
            FakeLibrary.Season(2, 1,
                FakeLibrary.Episode(204, 1, 4, "Alone", 24, missing: true) with { CanRemove = true },
                FakeLibrary.Episode(205, 1, 5, "Dark Matter", 25)));
        var page = await Loaded(2);
        var gone = page.ListedSeason!.Episodes[0];
        Assert.Empty(page.ListedSeason.Episodes[1].RowMenu());
        _library.RemoveMissingResult = 0;

        await gone.RowMenu().Choose("Remove from library");

        Assert.Equal(["removemissing:Episode:204"], _library.Edits);
        Assert.Equal("Remove \"Alone\" from the library?", _t.Confirmations[^1].Question);
        Assert.Equal(0, _t.WentBack);
        Assert.Equal("Nothing was removed. The files are back on disk, or their folder can't be read right now.", page.Notice);
    }

    // ---- the facts and which of them the page shows ----------------------------------------------

    private static readonly TitleDetails Heat = new(949, TitleKind.Movie, "Heat", 1995, null, "A crew of thieves.", 7.9, null, 170, [],
        ImdbId: "tt0113277", Facts: new TitleFacts(["Crime"], [], [new PersonRef(638, "Michael Mann")], "en", 170) { AgeRating = "R" },
        From: TitleSource.Tmdb) { Extras = new TitleExtras { RottenTomatoes = 84 } };

    private static IEnumerable<string> Labels(TitleViewModel page) => page.Facts.Rows.Select(r => r.Label);

    [AvaloniaFact]
    public async Task TheFactsRows_ComeWithTheTitle_AndFillInWhenItsDetailsArrive()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Heat") with { TmdbId = 949, Facts = Heat.Facts, RuntimeMin = 170, Overview = "A crew of thieves." };
        _t.PageFields = _ => TitleFields.AgeRating | TitleFields.CriticScores;
        _t.Search.WithCast[(949, TitleKind.Movie)] = Heat;

        var page = _t.Page(1);
        await page.OpenAsync();

        Assert.Equal(["Age rating", "Rotten Tomatoes"], Labels(page));
        Assert.Null(page.Overview);
        Assert.Null(page.LengthText);
        Assert.False(page.Facts.HasGenres);
    }

    // Settings is another page: coming back shows the title by the new choice, and asks once for what it lacks.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FieldsSwitchedOnMeanwhile_ShowOnTheNextRefresh(bool online)
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Heat") with { TmdbId = 949, Facts = Heat.Facts, RuntimeMin = 170 };
        _t.Search.Details = Heat;
        _t.Search.WithCast[(949, TitleKind.Movie)] = Heat;
        _t.PageFields = _ => TitleFields.Runtime;
        var page = online ? _t.OnlinePage(949, TitleKind.Movie) : _t.Page(1);
        await page.OpenAsync();
        Assert.Empty(Labels(page));
        Assert.Equal("2 h 50 min", page.LengthText);
        var asked = _t.Search.CastRequests.Count;

        _t.PageFields = _ => TitleFields.CriticScores | TitleFields.Director;
        await page.OpenAsync();
        await page.OpenAsync();

        Assert.Equal(["Director", "Rotten Tomatoes"], Labels(page));
        Assert.Null(page.LengthText);
        Assert.Equal(asked + 1, _t.Search.CastRequests.Count);
    }

    [AvaloniaFact]
    public async Task AShow_SaysHowLongItsEpisodesAre()
    {
        AddShow();
        _library.Details[2] = _library.Details[2] with { Facts = new TitleFacts([], [], [], RuntimeMin: 55) };

        Assert.Equal("55 min an episode", (await Loaded(2)).LengthText);
    }
}
