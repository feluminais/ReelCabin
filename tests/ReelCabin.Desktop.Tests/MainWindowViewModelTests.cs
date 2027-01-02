using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public partial class MainWindowViewModelTests : IDisposable
{
    // Queries run on the thread pool. Ui.WaitUntil pumps the UI thread until their results are applied.
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(10);

    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();

    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"reelcabin-shell-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        File.Delete(_settingsPath);
        File.Delete(_guidePath);
    }

    private MainWindowViewModel Create(Titles? titles = null, Func<Task>? rescan = null, TimeProvider? clock = null) =>
        new(_library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub,
            new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
            new SettingsViewModel(
                new ReelCabin.Core.Settings.SettingsStore(_settingsPath),
                new ReelCabin.Core.Players.PlayerDetector(_ => false, () => [], _hub),
                _hub, () => Task.FromResult<string?>(null), _ => { }),
            Posters.None(), (titles ?? new Titles(_library, _hub)).Services(), rescan, clock);

    private static void Flush() => Dispatcher.UIThread.RunJobs();

    [AvaloniaFact]
    public async Task Sidebar_ReviewCountUpdates_OnLibraryChanged()
    {
        var vm = Create();
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => vm.CurrentPage is HomeViewModel { IsLoaded: true }, Within);
        Assert.Equal(0, vm.ReviewCount);
        Assert.False(vm.HasReview);

        _library.Review.Add(FakeLibrary.ReviewFile(1, "a.mkv"));
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => vm.HasReview, Within);
        Assert.Equal("1 needs review", vm.ReviewItem.Label);

        _library.Review.Add(FakeLibrary.ReviewFile(2, "b.mkv"));
        await Task.Run(_library.RaiseChanged); // a scan or identification run raises it off the UI thread
        Flush();

        await Ui.WaitUntil(() => vm.ReviewCount == 2, Within);
        Assert.True(vm.HasReview);
        Assert.Equal("2 need review", vm.ReviewItem.Label);

        _library.Review.Clear();
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => !vm.HasReview, Within);
    }

    [AvaloniaFact]
    public void ReviewItem_IsSelected_WhileTheReviewPageIsOpen()
    {
        var vm = Create();

        vm.NavigateCommand.Execute(MainWindowViewModel.ReviewPage);
        Ui.Arrive(vm);

        Assert.IsType<ReviewViewModel>(vm.CurrentPage);
        Assert.True(vm.ReviewItem.IsSelected);
        Assert.DoesNotContain(vm.NavItems, i => i.IsSelected);

        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(vm);

        Assert.False(vm.ReviewItem.IsSelected);
    }

    [AvaloniaFact]
    public async Task ResolvingTheLastItem_HidesTheSidebarItem_AndStaysOnTheReviewPage()
    {
        _library.Review.Add(FakeLibrary.ReviewFile(1, "a.mkv"));
        var vm = Create();
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => vm.HasReview, Within);
        vm.NavigateCommand.Execute(MainWindowViewModel.ReviewPage);
        Ui.Arrive(vm);
        var page = Assert.IsType<ReviewViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded && page.Groups.Count > 0, Within);

        _library.SetAside([1], other: false);
        _library.RaiseChanged();
        Flush();

        await Ui.WaitUntil(() => !vm.HasReview && page.Groups.Count == 0, Within);
        Assert.Same(page, vm.CurrentPage);
        Assert.True(vm.ReviewItem.IsSelected);
        Assert.Equal("Nothing to review", page.EmptyText);
    }

    [AvaloniaFact]
    public async Task ReviewItem_RendersAtTheBottomOfTheSidebar_AndOpensTheReviewPageOnClick()
    {
        var vm = Create();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var button = () => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window)
            .OfType<Button>().Single(b => b.Name == "ReviewNavButton");
        Flush();
        Assert.False(button().IsVisible);

        _library.Review.Add(FakeLibrary.ReviewFile(1, "a.mkv"));
        _library.Review.Add(FakeLibrary.ReviewFile(2, "b.mkv"));
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => vm.HasReview, Within);
        Flush();
        Assert.True(button().IsVisible);
        Assert.Contains("2 need review", TextsOf(window));
        var sidebarBottom = Avalonia.VisualExtensions.TranslatePoint(button(), new Avalonia.Point(0, button().Bounds.Height), window)!.Value.Y;
        var statusTop = Avalonia.VisualExtensions.TranslatePoint(window.FindControl<Button>("StatusStrip")!, default, window)!.Value.Y;
        Assert.InRange(statusTop - sidebarBottom, 0, 24); // pinned to the bottom edge, above the status bar

        button().Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Flush();

        Assert.IsType<ReviewViewModel>(vm.CurrentPage);
        Assert.True(vm.ReviewItem.IsSelected);
        Assert.Contains("selected", button().Classes);
        window.Close();
    }

    [AvaloniaFact]
    public async Task RescanButton_SitsBeforeTheStatusStrip_AndRescansTheLibrary()
    {
        var rescans = 0;
        var vm = Create(rescan: () =>
        {
            Interlocked.Increment(ref rescans);
            return Task.CompletedTask;
        });
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Flush();
        var button = window.FindControl<Button>("RescanButton")!;
        var separator = window.FindControl<Border>("RescanSeparator")!;
        var strip = window.FindControl<Button>("StatusStrip")!;
        double LeftOf(Control control) => Avalonia.VisualExtensions.TranslatePoint(control, default, window)!.Value.X;

        Assert.True(button.IsEffectivelyVisible);
        Assert.True(separator.IsEffectivelyVisible);
        Assert.True(LeftOf(button) < LeftOf(separator));
        Assert.True(LeftOf(button) + button.Bounds.Width <= LeftOf(separator));
        Assert.True(LeftOf(separator) + separator.Bounds.Width <= LeftOf(strip));

        button.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");

        await Ui.WaitUntil(() => Volatile.Read(ref rescans) == 1, Within);
        Assert.False(vm.IsActivityOpen); // the button is not part of the strip that opens the panel
        window.Close();
    }

    [AvaloniaFact]
    public void RescanButton_IsHidden_WhereThereIsNothingToScan()
    {
        var window = new MainWindow { DataContext = Create() };

        window.Show();
        Flush();

        Assert.False(window.FindControl<Button>("RescanButton")!.IsVisible);
        Assert.False(window.FindControl<Border>("RescanSeparator")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OpeningNeedsReview_LoadsThePage_AndAChangeReloadsIt()
    {
        _library.Review.Add(FakeLibrary.ReviewFile(1, "a.mkv"));
        var vm = Create();

        vm.NavigateCommand.Execute(MainWindowViewModel.ReviewPage);
        Ui.Arrive(vm);
        var page = Assert.IsType<ReviewViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded, Within);
        Assert.Equal([1], page.Groups.SelectMany(g => g.Rows).Select(r => r.FileId));

        _library.Review.Add(FakeLibrary.ReviewFile(2, "b.mkv"));
        _library.RaiseChanged(); // a scan or identification run
        Flush();

        await Ui.WaitUntil(() => page.Groups.SelectMany(g => g.Rows).Count() == 2, Within);
    }

    [AvaloniaFact]
    public async Task LeavingNeedsReview_StopsItsTmdbLookups()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(ReelCabin.Core.Activity.KeyState.Ok);
        using var gate = new ManualResetEventSlim();
        var titles = new Titles(_library, _hub);
        titles.Search.OnDetails = (_, _) =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return null;
        };
        foreach (var id in new[] { 1, 2 })
            _library.Review.Add(new ReelCabin.Core.Library.ReviewItem(
                id, $"{id}.mkv", $"{id}.mkv", "T", null, ReelCabin.Core.Parsing.MediaKind.Movie, null, [], false,
                [new ReelCabin.Core.Library.ReviewCandidate(id, ReelCabin.Core.Metadata.TitleKind.Movie, "T", 2000)]));
        var vm = Create(titles);

        vm.NavigateCommand.Execute(MainWindowViewModel.ReviewPage);
        Ui.Arrive(vm);
        await Ui.WaitUntil(() => titles.Search.DetailRequests.Count == 1, Within); // the first lookup is in flight
        var review = (ReviewViewModel)vm.CurrentPage!;
        vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(vm);
        gate.Set();
        await Ui.WaitUntil(() => review.Enrichment.IsCompleted, Within); // no lookup can follow once the loop has ended
        Flush();

        Assert.Single(titles.Search.DetailRequests);
    }

    [AvaloniaFact]
    public async Task Refresh_ReturnsAtOnce_WhileAQueryBlocks()
    {
        using var gate = new ManualResetEventSlim();
        var uiThread = Environment.CurrentManagedThreadId;
        var queryThreads = new List<int>();
        _library.Review.Add(FakeLibrary.ReviewFile(1, "a.mkv"));
        _library.OnQuery = _ =>
        {
            lock (queryThreads) queryThreads.Add(Environment.CurrentManagedThreadId);
            gate.Wait(TimeSpan.FromSeconds(10));
        };
        var vm = Create();

        _library.RaiseChanged();
        Flush(); // runs the posted refresh. It must not wait for the blocked queries

        Assert.Equal(0, vm.ReviewCount);
        gate.Set();
        await Ui.WaitUntil(() => vm.ReviewCount == 1 && vm.CurrentPage is HomeViewModel { IsLoaded: true }, Within);
        lock (queryThreads) Assert.DoesNotContain(uiThread, queryThreads);
    }

    [AvaloniaFact]
    public async Task Refresh_DropsAStaleResult()
    {
        using var firstStarted = new ManualResetEventSlim();
        using var firstGate = new ManualResetEventSlim();
        using var firstDone = new ManualResetEventSlim();
        var calls = 0;
        _library.Review.Add(FakeLibrary.ReviewFile(1, "a.mkv"));
        _library.OnQuery = name =>
        {
            if (name != nameof(FakeLibrary.NeedsReviewCount) || Interlocked.Increment(ref calls) != 1) return;
            firstStarted.Set();
            firstGate.Wait(TimeSpan.FromSeconds(10));
            firstDone.Set();
        };
        var vm = Create();

        _library.RaiseChanged(); // first count reads 1 and blocks
        Flush();
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(10)));
        _library.Review.Add(FakeLibrary.ReviewFile(2, "b.mkv"));
        _library.RaiseChanged(); // second count reads 2 and returns at once
        Flush();
        await Ui.WaitUntil(() => vm.ReviewCount == 2, Within);

        firstGate.Set();
        Assert.True(firstDone.Wait(TimeSpan.FromSeconds(10)));
        // For the stale count to come back. Nothing outside the view model shows a result it dropped.
        await Task.Delay(50);
        Flush();

        Assert.Equal(2, vm.ReviewCount);
    }

    [AvaloniaFact]
    public async Task Refresh_LogsAFailedQuery_WithoutCrashing()
    {
        _library.OnQuery = _ => throw new InvalidOperationException("database is locked");
        var vm = Create();

        _library.RaiseChanged();
        Flush();
        // Eight queries read the library and fail: the review count, the collections, Home, Folders, and the first
        // loads of Movies, Shows, Collections and the Archive.
        await Ui.WaitUntil(() => _hub.Recent.Count(e => e.Level == ActivityLevel.Error) == 8, Within);

        var error = _hub.Recent.First(e => e.Level == ActivityLevel.Error);
        Assert.Contains("database is locked", error.Message);
        Assert.Equal(BackgroundQuery.FailureHint, error.Hint);
        Assert.Equal(0, vm.ReviewCount);

        // The same failure again is not logged twice.
        var logged = _hub.Recent.Count;
        _library.RaiseChanged();
        Flush();
        // For the queries to fail again. A failure that is not logged leaves nothing else to wait for.
        await Task.Delay(100);
        Flush();
        Assert.Equal(logged, _hub.Recent.Count);
    }

    [AvaloniaFact]
    public void LibraryError_ShowsOnHome_AndOpensActivity()
    {
        var vm = Create();

        _hub.SetLibraryError("Make sure no other program is using library.db.");
        Flush();

        var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
        Assert.True(home.ShowError);
        Assert.False(home.ShowNoFolders);
        Assert.Equal("Make sure no other program is using library.db.", home.LibraryError);
        Assert.True(vm.IsActivityOpen);
    }

    [AvaloniaFact]
    public void ActivityPanel_ShowsRecentWithHints()
    {
        _hub.Log(ActivityLevel.Info, "Scanned Movies");
        _hub.Log(ActivityLevel.Error, "TMDB rejected the API key.", "Check the key in Settings");
        var vm = new ActivityPanelViewModel(_hub);

        Assert.Equal(["Scanned Movies", "TMDB rejected the API key."], vm.Entries.Select(e => e.Message));
        Assert.Equal("Check the key in Settings", vm.Entries[1].Hint);
        Assert.True(vm.Entries[1].IsError);
        Assert.Null(vm.Entries[0].Hint);

        _hub.Log(ActivityLevel.Warning, "Folder unavailable: Shows", "Connect the drive");
        Flush();

        Assert.Equal("Folder unavailable: Shows", vm.Entries[^1].Message);
        Assert.Equal("Connect the drive", vm.Entries[^1].Hint);
    }

    [AvaloniaTheory]
    [InlineData(650, false)]
    [InlineData(230, true)]
    public void ActivityPanel_RatingLinksHaveNoTextUnderlineAndHaveRoom(int width, bool wraps)
    {
        var model = new ActivityPanelViewModel(_hub, _ => { });
        const string warning = "Better Call Saul is missing the IMDb rating of S02E06.";
        _hub.Log(ActivityLevel.Warning, warning, "The rating service sent no score.", "missing:60059",
        [
            new ActivityTarget.LibraryTitle(1).Link("Go to show"),
            new ActivityTarget.Web("https://www.imdb.com/title/tt3032476/episodes?season=2").Link("IMDb episode list"),
            new ActivityTarget.Guide(GuidePage.EpisodeRatings).Link("Manual fix"),
        ]);
        Flush();

        var panel = new ActivityPanel { DataContext = model };
        var window = new Window { Width = width, Height = 240, Content = panel };
        window.Show();
        Flush();
        try
        {
            var message = Assert.Single(panel.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == warning);
            Assert.True(message.IsEffectivelyVisible);
            var actions = panel.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("activityAction")).ToList();
            Assert.Equal(["Go to show", "IMDb episode list", "Manual fix"], actions.Select(b => ((TextBlock)b.Content!).Text));
            Assert.All(actions, b =>
            {
                Assert.True(b.IsEffectivelyVisible);
                Assert.NotNull(b.Command);
                var decorations = ((TextBlock)b.Content!).TextDecorations;
                Assert.True(decorations is null || decorations.Count == 0);
            });

            // Each link sits in its own item container, so they are compared where they stand in the panel.
            Rect InPanel(Button b) => new(b.TranslatePoint(default, panel)!.Value, b.Bounds.Size);
            Assert.Equal(wraps, InPanel(actions[2]).Y > InPanel(actions[0]).Y);
            for (var i = 1; i < actions.Count; i++)
            {
                var before = InPanel(actions[i - 1]);
                var after = InPanel(actions[i]);
                if (before.Y == after.Y) Assert.True(after.Left - before.Right >= 15);
                else Assert.True(after.Top - before.Bottom >= 5);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ActivityPanel_FollowsTheNewestEntry_UntilScrolledUp_AndTheButtonGoesBack()
    {
        for (var i = 1; i <= 40; i++) _hub.Log(ActivityLevel.Info, $"Entry {i}");
        var panel = new ActivityPanel { DataContext = new ActivityPanelViewModel(_hub) };
        var window = new Window { Width = 500, Height = 240, Content = panel };
        window.Show();
        var scroller = panel.GetVisualDescendants().OfType<ScrollViewer>().Single();
        var toLatest = panel.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) as string == "Latest");
        void Settle()
        {
            for (var i = 0; i < 4; i++)
            {
                Flush();
                window.UpdateLayout();
            }
        }

        bool AtEnd() => scroller.Offset.Y > 0 && scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 4;
        bool Shows(string message) => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Any(t => t.Text == message && t.TranslatePoint(default, scroller) is { Y: >= 0 } at && at.Y < scroller.Viewport.Height);

        try
        {
            Settle();
            Assert.True(AtEnd());
            Assert.True(Shows("Entry 40"));
            Assert.False(toLatest.IsVisible);

            _hub.Log(ActivityLevel.Info, "Entry 41");
            Settle();
            Assert.True(AtEnd());
            Assert.True(Shows("Entry 41"));

            scroller.Offset = default;
            Settle();
            Assert.False(panel.IsFollowing);
            Assert.True(toLatest.IsVisible);

            _hub.Log(ActivityLevel.Info, "Entry 42");
            Settle();
            Assert.Equal(0, scroller.Offset.Y);
            Assert.True(Shows("Entry 1"));

            toLatest.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.True(AtEnd());
            Assert.True(Shows("Entry 42"));
            Assert.True(panel.IsFollowing);
            Assert.False(toLatest.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ActivityPanel_AKeyedEntry_ChangesWhereItStands_AndLeavesWhenResolved()
    {
        _hub.Log(ActivityLevel.Warning, "60 ratings missing", key: "missing:1"); // listed from the start
        var vm = new ActivityPanelViewModel(_hub);
        _hub.Log(ActivityLevel.Info, "Scanned Movies");
        _hub.Log(ActivityLevel.Warning, "7 ratings missing", key: "missing:2");
        Flush();
        Assert.Equal(["60 ratings missing", "Scanned Movies", "7 ratings missing"], vm.Entries.Select(e => e.Message));

        _hub.Log(ActivityLevel.Warning, "59 ratings missing", key: "missing:1");
        _hub.Log(ActivityLevel.Warning, "58 ratings missing", key: "missing:1");
        _hub.Log(ActivityLevel.Warning, "7 ratings missing", key: "missing:2"); // said again
        Flush();
        Assert.Equal(["58 ratings missing", "Scanned Movies", "7 ratings missing"], vm.Entries.Select(e => e.Message));

        _hub.Resolve("missing:2");
        _hub.Log(ActivityLevel.Warning, "1 rating missing", key: "missing:2"); // back before the panel saw it leave
        _hub.Resolve("missing:1");
        Flush();
        Assert.Equal(["Scanned Movies", "1 rating missing"], vm.Entries.Select(e => e.Message));

        _hub.Resolve("missing:2");
        Flush();
        Assert.Equal(["Scanned Movies"], vm.Entries.Select(e => e.Message));
        Assert.False(vm.IsEmpty);
    }

    [AvaloniaFact]
    public void ActivityPanel_LeavesOutALinkItCannotOpen()
    {
        _hub.Log(ActivityLevel.Warning, "Problem", key: "k", links:
        [
            new ActivityLink("Nowhere", "ftp://example"),
            new ActivityLink("Web", "https://example.com/"),
            new ActivityTarget.Guide(GuidePage.Keys).Link("Guide"),
        ]);
        var opened = new List<ActivityTarget>();

        var withoutBrowser = new ActivityPanelViewModel(_hub);
        withoutBrowser.ConnectNavigation(opened.Add);
        var link = Assert.Single(withoutBrowser.Entries[0].Links);
        link.Command.Execute(null);

        Assert.Equal("Guide", link.Label);
        Assert.Equal([new ActivityTarget.Guide(GuidePage.Keys)], opened);
        Assert.Equal(["Web", "Guide"], new ActivityPanelViewModel(_hub, _ => { }).Entries[0].Links.Select(l => l.Label));
    }

    [AvaloniaFact]
    public void TheArchive_IsUnderCollections_AndAnActivityLineOpensIt()
    {
        var vm = Create();
        Assert.Equal(["Collections", "Archive"], vm.NavItems.Select(i => i.Label).SkipWhile(l => l != "Collections").Take(2));

        _hub.Log(ActivityLevel.Info, "5 titles moved to Archive.", links: [new ActivityTarget.Archive().Link("Open Archive")]);
        Flush();
        vm.Activity.Entries[0].Links[0].Command.Execute(null);
        Ui.Arrive(vm);

        Assert.IsType<ArchiveViewModel>(vm.CurrentPage);
        Assert.Equal(["Archive"], vm.NavItems.Where(i => i.IsSelected).Select(i => i.Label));
    }

    [Theory]
    [InlineData("title:12")]
    [InlineData("show:60059")]
    [InlineData("show:-3032476")]
    [InlineData("guide:EpisodeRatings")]
    [InlineData("archive")]
    [InlineData("https://www.imdb.com/title/tt3032476/episodes?season=2")]
    public void ActivityTarget_ReadsBackTheTextItWrites(string text) => Assert.Equal(text, ActivityTarget.Parse(text)!.Text);

    [Theory]
    [InlineData("")]
    [InlineData("title:")]
    [InlineData("title:x")]
    [InlineData("guide:NoSuchPage")]
    [InlineData("guide:99")]
    [InlineData("http://plain.example/")]
    [InlineData("file:///C:/Windows")]
    public void ActivityTarget_KnowsNoOtherPlace(string text) => Assert.Null(ActivityTarget.Parse(text));

    [AvaloniaFact]
    public async Task AnActivityLink_OpensTheShowsPage_OnceHoweverOftenItIsPressed()
    {
        _library.Details[5] = FakeLibrary.Show(5, "Dark", FakeLibrary.Season(5, 1, FakeLibrary.Episode(501, 1, 1, "Secrets", 51)));
        var vm = Create();
        _hub.Log(ActivityLevel.Warning, "Dark is missing 2 IMDb episode ratings.", key: "missing:5",
            links: [new ActivityTarget.LibraryTitle(5).Link("Go to show"), new ActivityTarget.OnlineShow(1399).Link("Online")]);
        Flush();
        var links = vm.Activity.Entries[0].Links;

        links[0].Command.Execute(null);
        var page = Assert.IsType<TitleViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded, Within);
        Assert.Equal("Dark", page.Header.Name);

        links[0].Command.Execute(null);
        Assert.Same(page, vm.CurrentPage);

        links[1].Command.Execute(null);
        var online = Assert.IsType<TitleViewModel>(vm.CurrentPage);
        Assert.True(online.IsOnline);
        links[1].Command.Execute(null);
        Assert.Same(online, vm.CurrentPage);
    }

    [AvaloniaFact]
    public void ActivityPanel_ClickingTheHeading_HidesThePanel()
    {
        var vm = Create();
        vm.ToggleActivityCommand.Execute(null);
        var panel = new ActivityPanel { DataContext = vm.Activity, HeaderCommand = vm.ToggleActivityCommand };
        var window = new Window { Width = 650, Height = 240, Content = panel };
        window.Show();
        Flush();
        try
        {
            var header = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), b => b.Name == "Header");
            Assert.Equal(panel.Bounds.Width, header.Bounds.Width); // the whole row is the target, not only the word

            var middle = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            window.MouseDown(middle, MouseButton.Left);
            window.MouseUp(middle, MouseButton.Left);

            Assert.False(vm.IsActivityOpen);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void OpeningTheActivityPanel_MarksProblemsSeen()
    {
        var vm = Create();
        _hub.Log(ActivityLevel.Warning, "Couldn't start MPC-HC");
        Flush();
        Assert.Equal("Couldn't start MPC-HC", vm.StatusBar.Problem);

        vm.ToggleActivityCommand.Execute(null);

        Assert.Null(vm.StatusBar.Problem);
    }

    [AvaloniaFact]
    public async Task FoldersPage_ShowsTheNewCounts_OnceTheScanIsRecorded()
    {
        _library.FolderRows.Add(FakeLibrary.Folder(1, @"G:\Torrent Downloads"));
        var vm = Create();
        vm.NavigateCommand.Execute(MainWindowViewModel.FoldersPage);
        Ui.Arrive(vm);
        var folders = Assert.IsType<FoldersViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => folders.Folders.Count == 1);
        _hub.BeginScan(1, "Torrent Downloads");
        _hub.ReportScan(1, 810, 810);
        Flush();
        _hub.EndScan(1);
        Flush();
        Assert.Equal("Scanning… 810 of 810 files", folders.Folders[0].Summary);

        // What AppHost does next: record the result, which tells the library it changed.
        _library.FolderRows[0] = _library.FolderRows[0] with { FileCount = 810 };
        _library.RaiseChanged();

        await Ui.WaitUntil(() => folders.Folders[0].Summary == "810 files");
    }

    // The hub outlives every page. A page made for one visit must not stay on its event.
    private int StatusSubscribers()
    {
        var field = typeof(ActivityHub).GetField(nameof(ActivityHub.StatusChanged),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (field.GetValue(_hub) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    [AvaloniaFact]
    public async Task RecentlyAddedList_LeavesTheHub_WhenItIsLeft()
    {
        var vm = Create();
        var before = StatusSubscribers();

        for (var visit = 0; visit < 3; visit++)
        {
            vm.NavigateCommand.Execute(MainWindowViewModel.HomePage);
            Ui.Arrive(vm);
            var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
            home.OpenRecentAllCommand.Execute(null);
            var list = Assert.IsType<ListViewModel>(vm.CurrentPage);
            await Ui.WaitUntil(() => list.IsLoaded);
            Assert.Equal(before + 1, StatusSubscribers()); // it follows the scans while open

            vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
            Ui.Arrive(vm); // the list is closed as it leaves the screen
            Assert.Equal(before, StatusSubscribers());
        }
    }

    [AvaloniaFact]
    public async Task RecentlyAddedList_FollowsTheHubAgain_WhenComingBackToIt()
    {
        var vm = Create();
        var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
        home.OpenRecentAllCommand.Execute(null);
        var list = Assert.IsType<ListViewModel>(vm.CurrentPage);
        await Ui.WaitUntil(() => list.IsLoaded);
        vm.OpenOnlineTitle(603, ReelCabin.Core.Metadata.TitleKind.Movie); // the list goes on the back stack
        Ui.Arrive(vm);
        Assert.IsType<TitleViewModel>(vm.CurrentPage).BackCommand.Execute(null);
        Assert.Same(list, vm.CurrentPage);

        _hub.BeginScan(1, "Torrent Downloads");
        Flush();

        Assert.Equal("Scanning folders…", list.EmptyText);
    }

    [AvaloniaFact]
    public async Task ALibraryTitleOpenedFromSearch_ConfirmsWithTheSource_AndOneOpenedAnyOtherWayDoesNot()
    {
        var titles = new Titles(_library, _hub);
        titles.Search.Outcome = new ReelCabin.Core.Metadata.RefreshOutcome(ReelCabin.Core.Metadata.RefreshState.NotDue);
        _library.Details[1] = FakeLibrary.Movie(1, "Klaus");
        _library.Next[1] = 10;
        _library.LocalSearch = _ => [FakeLibrary.Card(1, "Klaus")];
        var vm = Create(titles);

        vm.Search.Query = "klaus";
        await Ui.WaitUntil(() => vm.Search.Rows.Any(r => r.Text == "Klaus"), Within);
        vm.Search.Rows.Single(r => r.Text == "Klaus").OpenCommand.Execute(null);
        await Ui.WaitUntil(() => titles.Search.RefreshCalls.Count > 0, Within);

        Assert.Equal(["confirm:101"], titles.Search.RefreshCalls);

        titles.Search.RefreshCalls.Clear();
        vm.OpenTitle(1); // what a poster card does
        Ui.Arrive(vm);
        await Ui.WaitUntil(() => titles.Search.RefreshCalls.Count > 0, Within);

        Assert.Equal(["due:101"], titles.Search.RefreshCalls);
    }

    [AvaloniaFact]
    public void KeyMissingClick_OpensSettings()
    {
        var vm = Create();

        vm.StatusBar.OpenSettingsCommand.Execute(null);

        Assert.Equal("Settings", Assert.IsAssignableFrom<PageViewModel>(vm.CurrentPage).Title);
    }

    [AvaloniaFact]
    public void Navigate_ShowsPageAndMarksSidebar()
    {
        var vm = Create();
        Assert.IsType<HomeViewModel>(vm.CurrentPage);

        vm.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(vm);

        Assert.Equal("Movies", Assert.IsAssignableFrom<PageViewModel>(vm.CurrentPage).Title);
        Assert.Equal([MainWindowViewModel.MoviesPage], vm.NavItems.Where(i => i.IsSelected).Select(i => i.Key));
    }

    [AvaloniaTheory]
    [InlineData(false)] // no folders: the prompt
    [InlineData(true)] // a folder: the rows
    public async Task Home_ShowsRowsOrThePrompt_ByWhetherAFolderExists(bool hasFolder)
    {
        if (hasFolder) _library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Movies"));
        var vm = Create();
        var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
        Assert.False(home.ShowNoFolders); // nothing until the first load

        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => home.IsLoaded, Within);

        Assert.Equal(!hasFolder, home.ShowNoFolders);
        Assert.Equal(hasFolder, home.ShowRows);
    }

    [AvaloniaFact]
    public async Task FirstRun_Home_PromptsForFolderAndKey()
    {
        var vm = Create();
        var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => home.IsLoaded, Within);

        Assert.True(home.ShowNoFolders);
        Assert.True(home.ShowKeyPrompt); // no key yet

        home.AddKeyCommand.Execute(null);
        Assert.Equal("Settings", Assert.IsAssignableFrom<PageViewModel>(vm.CurrentPage).Title);
    }

    [AvaloniaFact]
    public async Task FirstRun_Home_HidesKeyPrompt_OnceThereIsAKey()
    {
        var vm = Create();
        var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
        _library.RaiseChanged();
        Flush();
        await Ui.WaitUntil(() => home.IsLoaded, Within);
        Assert.True(home.ShowKeyPrompt);

        _hub.SetKeyState(KeyState.Ok);
        await Ui.WaitUntil(() => !home.ShowKeyPrompt, Within);

        Assert.True(home.ShowNoFolders); // the folder prompt stays
    }

    [AvaloniaFact]
    public async Task Home_AddFolderPrompt_OpensTheFoldersPage_AndAsksForAFolder()
    {
        var asked = 0;
        var folders = new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => { asked++; return Task.FromResult<string?>(null); }, _ => Task.FromResult(true));
        var vm = new MainWindowViewModel(_library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub, folders,
            new SettingsViewModel(
                new ReelCabin.Core.Settings.SettingsStore(_settingsPath),
                new ReelCabin.Core.Players.PlayerDetector(_ => false, () => [], _hub),
                _hub, () => Task.FromResult<string?>(null), _ => { }),
            Posters.None(), new Titles(_library, _hub).Services());
        var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);

        home.AddFolderCommand.Execute(null);
        await Ui.WaitUntil(() => asked == 1, Within);

        Assert.Same(folders, vm.CurrentPage);
        Assert.Equal("Folders", Assert.IsAssignableFrom<PageViewModel>(vm.CurrentPage).Title);
    }

    [AvaloniaFact]
    public void MainWindow_OpensCenteredOnScreen()
    {
        var window = new MainWindow();

        Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
    }

    private static List<string?> TextsOf(Avalonia.Controls.Window window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window)
            .OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToList();
}
