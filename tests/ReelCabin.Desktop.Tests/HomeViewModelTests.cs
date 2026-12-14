using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public class HomeViewModelTests : IDisposable
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly FakePlayback _playback = new();
    private readonly List<string> _asked = [];
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"reelcabin-home-{Guid.NewGuid():N}.json");

    public HomeViewModelTests() => _library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Movies"));

    public void Dispose() => File.Delete(_settingsPath);

    private PartyWorld? _party;

    private MainWindowViewModel Create() =>
        new(_library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub,
            new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
            new SettingsViewModel(
                new SettingsStore(_settingsPath),
                new PlayerDetector(_ => false, () => [], _hub),
                _hub, () => Task.FromResult<string?>(null), _ => { }),
            Posters.Local(_asked), new Titles(_library, _hub, _playback) { Posters = Posters.Local(_asked), Party = _party?.Bar }.Services());

    private PartyWorld WithParties(params PartySummary[] rooms)
    {
        _party = new PartyWorld(_hub, _playback);
        _party.Parties.Rooms.AddRange(rooms);
        return _party;
    }

    private static PartySummary Summary(string id, string host, string title, int people = 2) => new(id, 10, 1, title, host, people);

    [AvaloniaFact]
    public async Task Parties_ListWhatTheServiceReturns()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune", people: 1), Summary("r2", "Sam", "Arcane", people: 2));

        var (shell, _) = await LoadedHome();

        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 2);
        Assert.Equal(["Anna is watching Dune", "Sam is watching Arcane"], world.Bar.Rooms.Select(p => p.Text));
        Assert.True(world.Bar.HasRooms);
        Assert.True(world.Bar.ShowWatchingTag);
        Assert.Equal(3, world.Bar.WatchingCount);
        Assert.Equal("3 watching", world.Bar.WatchingLabel);
        Assert.False(world.Bar.Rooms[0].ShowPeopleText);
        Assert.True(world.Bar.Rooms[1].ShowPeopleText);
        Assert.Equal("2 in room", world.Bar.Rooms[1].PeopleText);
        Assert.Same(world.Bar, shell.Party);
    }

    [AvaloniaFact]
    public async Task Join_JoinsThatSession()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune", people: 1), Summary("r2", "Sam", "Arcane", people: 2));
        world.Parties.Room = PartyWorld.Room(host: false) with { Id = "r2" };
        await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 2);

        await world.Bar.Rooms[1].JoinCommand.ExecuteAsync(null);

        Assert.Contains("join r2", world.Parties.Calls);
        await Ui.WaitUntil(() => world.Bar.IsVisible);

        // The room this device is in has no row of its own.
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 1);
        Assert.Equal("Anna is watching Dune", world.Bar.Rooms[0].Text);
        Assert.Equal(1, world.Bar.WatchingCount);
        Assert.Equal("1 watching", world.Bar.WatchingLabel);
    }

    [AvaloniaFact]
    public async Task Parties_ReloadOnChanged()
    {
        var world = WithParties();
        await LoadedHome();
        await Ui.WaitUntil(() => world.Parties.Calls.Contains("list"));
        Assert.Empty(world.Bar.Rooms);
        Assert.False(world.Bar.HasRooms);
        Assert.False(world.Bar.ShowWatchingTag);

        lock (world.Parties.Rooms) world.Parties.Rooms.Add(Summary("r1", "Anna", "Dune", people: 1));
        await world.Parties.RaiseChangedAsync();

        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 1);
        Assert.True(world.Bar.HasRooms);
        Assert.True(world.Bar.ShowWatchingTag);

        lock (world.Parties.Rooms) world.Parties.Rooms.Clear();
        await world.Parties.RaiseChangedAsync();

        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 0);
        Assert.False(world.Bar.HasRooms);
        Assert.False(world.Bar.ShowWatchingTag);
    }

    [AvaloniaFact]
    public async Task Parties_ThatCantRefresh_KeepTheRowsUntilRetrySucceeds()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune"));
        await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 1);

        world.Parties.ListFailure = new ServerUnreachableException();
        await world.Parties.RaiseChangedAsync();

        await Ui.WaitUntil(() => world.Bar.RoomsFailed);
        Assert.Single(world.Bar.Rooms);
        world.Parties.ListFailure = null;
        world.Parties.Rooms.Clear();
        world.Bar.RetryRoomsCommand.Execute(null);
        await Ui.WaitUntil(() => !world.Bar.RoomsFailed);
        Assert.Empty(world.Bar.Rooms);
    }

    [AvaloniaFact]
    public async Task RetryRooms_AlignsWithTheMessageAndReturnsFocusToJoin()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune"));
        var (shell, _) = await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.HasRooms);
        var window = new MainWindow { DataContext = shell, Width = 920, Height = 650 };
        window.Show();
        Ui.Flush();
        var tag = window.FindControl<Button>("WatchingRoomsButton")!;
        var flyout = Assert.IsType<Flyout>(tag.Flyout);
        flyout.ShowAt(tag);
        Ui.Flush();

        world.Parties.ListFailure = new ServerUnreachableException();
        await world.Parties.RaiseChangedAsync();
        await Ui.WaitUntil(() => world.Bar.RoomsFailed);
        Ui.Flush();
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var retry = content.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RetryRooms");
        var message = ((StackPanel)retry.Parent!).Children.OfType<TextBlock>().Single();
        var flyoutTop = TopLevel.GetTopLevel(content)!;
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 1.75 })
        {
            window.SetRenderScaling(scale);
            flyoutTop.UpdateLayout();
            Ui.Flush();
            var label = retry.GetVisualDescendants().OfType<TextBlock>().First();
            double Middle(TextBlock text) => text.TranslatePoint(new Point(0, text.Bounds.Height / 2), flyoutTop)!.Value.Y;
            Assert.InRange(Math.Abs(Middle(label) - Middle(message)) * scale, 0, 1.01);
        }

        world.Parties.ListFailure = null;
        Assert.True(retry.Focus(NavigationMethod.Tab));
        retry.Command!.Execute(null);
        await Ui.WaitUntil(() => !world.Bar.RoomsFailed);
        Ui.Flush();
        Assert.Same(world.Bar.Rooms[0], Assert.IsType<Button>(flyoutTop.FocusManager!.GetFocusedElement()).DataContext);
        flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public async Task RoomUpdates_KeepFocusAndBuildOnlyTheVisibleRows()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune"));
        var (shell, _) = await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.HasRooms);
        var window = new MainWindow { DataContext = shell, Width = 920, Height = 650 };
        window.Show();
        Ui.Flush();
        var tag = window.FindControl<Button>("WatchingRoomsButton")!;
        var flyout = Assert.IsType<Flyout>(tag.Flyout);
        flyout.ShowAt(tag);
        Ui.Flush();
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var flyoutTop = TopLevel.GetTopLevel(content)!;
        Button[] Buttons() => content.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Content, "Join")).ToArray();
        var first = Assert.Single(Buttons());
        Assert.True(first.Focus(NavigationMethod.Tab));
        foreach (var count in new[] { 2, 100, 10000 })
        {
            lock (world.Parties.Rooms)
                while (world.Parties.Rooms.Count < count)
                    world.Parties.Rooms.Add(Summary($"room{world.Parties.Rooms.Count}", "Sam", new string('A', 120)));
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            await world.Parties.RaiseChangedAsync();
            await Ui.WaitUntil(() => world.Bar.Rooms.Count == count);
            Ui.Flush();
            flyoutTop.UpdateLayout();
            var buttons = Buttons();
            TestContext.Current.TestOutputHelper?.WriteLine($"{count} rooms: {buttons.Length} buttons in {elapsed.ElapsedMilliseconds} ms");
            Assert.InRange(buttons.Length, 1, 30);
            Assert.Same(world.Bar.Rooms[0], Assert.IsType<Button>(flyoutTop.FocusManager!.GetFocusedElement()).DataContext);
        }

        lock (world.Parties.Rooms) world.Parties.Rooms.RemoveAt(0);
        await world.Parties.RaiseChangedAsync();
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 9999);
        Ui.Flush();
        Assert.Same(world.Bar.Rooms[0], Assert.IsType<Button>(flyoutTop.FocusManager!.GetFocusedElement()).DataContext);
        flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Parties_WhileSharingIsOff_AreNotAskedFor()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune"));
        world.Parties.Available = false;

        await LoadedHome();
        await world.Parties.RaiseChangedAsync();
        await Task.Delay(50);
        Ui.Flush();

        Assert.Empty(world.Bar.Rooms);
        Assert.False(world.Bar.ShowWatchingTag);
        Assert.DoesNotContain("list", world.Parties.Calls);
    }

    [AvaloniaFact]
    public async Task WatchingTag_ShowsAcrossPages_AndOpensFlyoutWithRooms()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune", people: 1));
        var (shell, _) = await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 1);

        var window = new MainWindow { DataContext = shell, Width = 1000, Height = 700 };
        window.Show();
        Ui.Flush();

        var tag = window.FindControl<Button>("WatchingRoomsButton")!;
        Assert.True(tag.IsEffectivelyVisible);
        Assert.Contains(tag.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "1 watching");

        // Stays visible when switching away from Home to other pages.
        shell.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(shell);
        Ui.Flush();
        Assert.True(tag.IsEffectivelyVisible);
        shell.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(shell);
        Ui.Flush();
        Assert.True(tag.IsEffectivelyVisible);

        var flyout = Assert.IsType<Flyout>(tag.Flyout);
        flyout.ShowAt(tag);
        Ui.Flush();
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var text = content.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Anna is watching Dune");
        var join = content.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Join"));
        Assert.True(text.IsEffectivelyVisible);
        Assert.True(join.IsEffectivelyVisible);

        flyout.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public async Task WatchingTag_JoinClick_JoinsTheRoom()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune", people: 1));
        world.Parties.Room = PartyWorld.Room(host: false);
        var (shell, _) = await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 1);
        var window = new MainWindow { DataContext = shell, Width = 1000, Height = 700 };
        window.Show();
        Ui.Flush();
        var tag = window.FindControl<Button>("WatchingRoomsButton")!;
        var flyout = Assert.IsType<Flyout>(tag.Flyout);
        flyout.ShowAt(tag);
        Ui.Flush();
        var content = Assert.IsAssignableFrom<Control>(flyout.Content);
        var join = content.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Join"));

        // Through the button's own click, as a mouse press does: Click and then the command.
        new Avalonia.Automation.Peers.ButtonAutomationPeer(join).Invoke();
        Ui.Flush();

        await Ui.WaitUntil(() => world.Parties.Calls.Contains("join r1"));
        Ui.Flush();
        Assert.False(flyout.IsOpen);
        window.Close();
    }

    [AvaloniaFact]
    public async Task WatchingTag_None_IsHiddenInTopBar()
    {
        var world = WithParties();
        var (shell, _) = await LoadedHome();
        await Ui.WaitUntil(() => world.Parties.Calls.Contains("list"));

        var window = new MainWindow { DataContext = shell, Width = 1000, Height = 700 };
        window.Show();
        Ui.Flush();

        var tag = window.FindControl<Button>("WatchingRoomsButton")!;
        Assert.False(tag.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task WatchingTag_FitsBetweenSearchAndCaptionButtons_EvenAtMinWidth()
    {
        var world = WithParties(Summary("r1", "Anna", "Dune", people: 2), Summary("r2", "Sam", "Arcane", people: 1));
        var (shell, _) = await LoadedHome();
        await Ui.WaitUntil(() => world.Bar.Rooms.Count == 2);

        foreach (var width in new[] { 720.0, 1200.0 })
        {
            var window = new MainWindow { DataContext = shell, Width = width, Height = 650 };
            window.Show();
            Ui.Flush();

            var search = window.FindControl<Button>("SearchButton")!;
            var tag = window.FindControl<Button>("WatchingRoomsButton")!;
            var caption = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("caption"));
            Assert.True(tag.IsEffectivelyVisible);
            var searchRight = search.TranslatePoint(new Point(search.Bounds.Width, 0), window)!.Value.X;
            var tagLeft = tag.TranslatePoint(default, window)!.Value.X;
            var tagRight = tag.TranslatePoint(new Point(tag.Bounds.Width, 0), window)!.Value.X;
            var captionLeft = caption.TranslatePoint(default, window)!.Value.X;
            Assert.True(searchRight < tagLeft, $"Search overlaps watching tag at width {width}");
            Assert.True(tagRight < captionLeft, $"Watching tag overlaps caption buttons at width {width}");
            Assert.Equal(search.Bounds.Height, tag.Bounds.Height, 1);
            window.Close();
        }
    }

    private async Task<(MainWindowViewModel Shell, HomeViewModel Home)> LoadedHome()
    {
        var shell = Create();
        var home = Assert.IsType<HomeViewModel>(shell.CurrentPage);
        _library.RaiseChanged();
        Ui.Flush();
        await Ui.WaitUntil(() => home.IsLoaded);
        return (shell, home);
    }

    [AvaloniaFact]
    public async Task Home_ReloadsWhenOpened()
    {
        var (shell, home) = await LoadedHome();
        Assert.Empty(home.ContinueWatching);
        shell.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(shell);
        _library.Continue.Add(FakeLibrary.Resume(1, "Klaus")); // progress saved while Home was away, without a library change

        shell.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(shell);

        await Ui.WaitUntil(() => home.ContinueWatching.Count == 1);
        Assert.Equal("Klaus", home.ContinueWatching[0].Name);
    }

    [AvaloniaFact]
    public async Task AnUnidentifiedCard_SaysWhatIdentificationWaitsFor()
    {
        _library.Recent.Add(FakeLibrary.Card(5, "Up", offline: true));
        _hub.SetIdentificationPause(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb));

        var (_, home) = await LoadedHome();

        Assert.Equal("Not identified (request limit)", home.RecentlyAdded[0].Subtitle);
    }

    [AvaloniaFact]
    public async Task Home_TwoRows_ContinueAndRecent()
    {
        _library.Continue.Add(FakeLibrary.Resume(1, "Klaus", poster: "/k.jpg"));
        _library.Continue.Add(FakeLibrary.Resume(2, "Arcane", episode: "S01E04"));
        _library.Recent.Add(FakeLibrary.Card(3, "Coco", poster: "/c.jpg"));
        _library.Recent.Add(FakeLibrary.Card(4, "Heat"));
        _library.Recent.Add(FakeLibrary.Card(5, "Up", offline: true));

        var (_, home) = await LoadedHome();

        // Most recently played first, newest first.
        Assert.Equal(["Arcane", "Klaus"], home.ContinueWatching.Select(c => c.Name));
        Assert.Equal(["Up", "Heat", "Coco"], home.RecentlyAdded.Select(c => c.Name));
        Assert.Equal("S01E04", home.ContinueWatching[0].Subtitle);
        Assert.Equal("Not identified", home.RecentlyAdded[0].Subtitle);
        Assert.Equal(HomeViewModel.RowLimit, _library.Limits.First(l => l.Query == "ContinueWatching").Limit);
        Assert.False(home.NothingInProgress);
    }

    [AvaloniaFact]
    public async Task Home_ContinueRatings_LineUpAndShowEpisodeSitsOnPoster()
    {
        _library.Continue.Add(FakeLibrary.Resume(1, "Heat") with { ImdbRating = 8.3 });
        _library.Continue.Add(FakeLibrary.Resume(2, "Arcane", episode: "S01E04", position: 600, duration: 2400) with
        {
            Kind = TitleKind.Show,
            ImdbRating = 9.0,
        });

        var (_, home) = await LoadedHome();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();
        try
        {
            var scores = view.GetVisualDescendants().OfType<RatingLabel>().Where(r => r.IsEffectivelyVisible).ToArray();
            Assert.Equal(2, scores.Length);
            var movieY = scores.Single(r => r.Value == 8.3).TranslatePoint(default, window)!.Value.Y;
            var showY = scores.Single(r => r.Value == 9.0).TranslatePoint(default, window)!.Value.Y;
            var showCard = view.GetVisualDescendants().OfType<PosterCard>().Single(c => c.DataContext is PosterCardViewModel { Name: "Arcane" });
            var episode = showCard.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == "S01E04");
            var poster = showCard.GetVisualDescendants().OfType<PosterImage>().Single();
            var bar = showCard.GetVisualDescendants().OfType<ProgressBar>().Single();
            var episodeBottom = episode.TranslatePoint(new Point(0, episode.Bounds.Height), window)!.Value.Y;
            var posterTop = poster.TranslatePoint(default, window)!.Value.Y;
            var barTop = bar.TranslatePoint(default, window)!.Value.Y;

            Assert.Equal(movieY, showY, precision: 1);
            Assert.True(episode.TranslatePoint(default, window)!.Value.Y >= posterTop);
            Assert.True(episodeBottom < barTop);
            Assert.True(episodeBottom < showY);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Home_Cards_ShowContinueEpisodeOnPoster_AndOptionalSeriesCountsOnRecent()
    {
        _library.Continue.Add(FakeLibrary.Resume(1, "Heat"));
        _library.Continue.Add(FakeLibrary.Resume(2, "Arcane", episode: "S01E04") with
        {
            Kind = TitleKind.Show, EpisodeName = "Happy Progress Day!", EpisodeCount = 18,
        });
        _library.Recent.Add(FakeLibrary.Card(3, "Bluey", TitleKind.Show) with
        {
            Facts = new TitleFacts([], [], [], EpisodeCount: 154),
        });

        var (_, home) = await LoadedHome();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 1000, Height = 850, Content = view };
        window.Show();
        Ui.Flush();

        try
        {
            string?[] Labels() => [.. view.GetVisualDescendants().OfType<PosterCard>()
                .SelectMany(card => card.GetVisualDescendants().OfType<TextBlock>())
                .Where(text => text.IsEffectivelyVisible).Select(text => text.Text)];

            Assert.Contains("S01E04", Labels());
            Assert.DoesNotContain(Labels(), label => label?.Contains("Happy Progress Day!", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(Labels(), label => label?.Contains("episodes", StringComparison.Ordinal) == true);
            window.Resources["ShowSeriesEpisodeCounts"] = true;
            Ui.Flush();
            Assert.Contains("S01E04", Labels());
            Assert.DoesNotContain(Labels(), label => label?.Contains("18 episodes", StringComparison.Ordinal) == true);
            Assert.Contains("2000 · 154 episodes", Labels());
            window.Resources["ShowSeriesEpisodeCounts"] = false;
            Ui.Flush();
            Assert.Contains("S01E04", Labels());
            Assert.DoesNotContain(Labels(), label => label?.Contains("episodes", StringComparison.Ordinal) == true);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Home_ShelfFilters_ActIndependentlyAndFindTitlesBeyondTheMixedRowLimit()
    {
        _library.Continue.Add(FakeLibrary.Resume(1, "Arcane", episode: "S01E04") with { Kind = TitleKind.Show });
        _library.Recent.Add(FakeLibrary.Card(1, "Arcane", TitleKind.Show));
        for (var id = 2; id <= HomeViewModel.RowLimit + 2; id++)
        {
            _library.Continue.Add(FakeLibrary.Resume(id, $"Film {id}"));
            _library.Recent.Add(FakeLibrary.Card(id, $"Film {id}"));
        }

        var (_, home) = await LoadedHome();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 1000, Height = 850, Content = view };
        window.Show();
        try
        {
            Assert.All(home.ContinueWatching, card => Assert.Equal(TitleKind.Movie, card.Kind));
            var continueFilter = view.FindControl<ListBox>("ContinueTypes")!;
            var recentFilter = view.FindControl<ListBox>("RecentTypes")!;
            continueFilter.SetCurrentValue(ListBox.SelectedItemProperty, HomeViewModel.ShelfTypes[2]);
            await Ui.WaitUntil(() => home.ContinueWatching.Count == 1 && home.ContinueWatching[0].Name == "Arcane");
            Assert.Equal(HomeViewModel.RowLimit, home.RecentlyAdded.Count);

            recentFilter.SetCurrentValue(ListBox.SelectedItemProperty, HomeViewModel.ShelfTypes[2]);
            await Ui.WaitUntil(() => home.RecentlyAdded.Count == 1 && home.RecentlyAdded[0].Name == "Arcane");
            continueFilter.SetCurrentValue(ListBox.SelectedItemProperty, HomeViewModel.ShelfTypes[0]);
            await Ui.WaitUntil(() => home.ContinueWatching.Count == HomeViewModel.RowLimit);
            Assert.Equal("Arcane", Assert.Single(home.RecentlyAdded).Name);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Home_SectionHeadings_MatchListHeadingSizeAndThemeColor()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Coco"));
        var (shell, home) = await LoadedHome();
        var window = new MainWindow { DataContext = shell, Width = 1000, Height = 700 };
        window.Show();
        Ui.Flush();

        var homeHeading = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Continue watching");
        var homeFontSize = homeHeading.FontSize;
        var homeForeground = homeHeading.Foreground;

        home.OpenContinueAllCommand.Execute(null);
        Ui.Arrive(shell);
        var listHeading = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "Heading");
        Assert.Equal(homeFontSize, listHeading.FontSize);
        Assert.Same(listHeading.Foreground, homeForeground);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ShelfTypeFilters_UseIconsOnly_AlignWithHeading_AndKeepRecentShelfSteady()
    {
        _library.Continue.Add(FakeLibrary.Resume(1, "Coco"));
        _library.Recent.Add(FakeLibrary.Card(1, "Coco"));
        var (shell, home) = await LoadedHome();
        var window = new MainWindow { DataContext = shell, Width = 1000, Height = 700 };
        window.Show();
        Ui.Flush();
        try
        {
            var heading = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Recently added");
            var continueFilter = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ContinueTypes");
            var recentFilter = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "RecentTypes");
            var items = recentFilter.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.Equal(3, items.Count);
            Assert.All(items, item =>
            {
                Assert.Empty(item.GetVisualDescendants().OfType<TextBlock>());
                Assert.Single(item.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
            });
            Assert.Equal(["All", "Movies", "Shows"], items.Select(ToolTip.GetTip).ToArray());

            var selected = items[0];
            var unselected = items[1];
            Assert.True(selected.IsSelected);
            Assert.True(window.TryFindResource("SelectedNavBrush", window.ActualThemeVariant, out var navBrush));
            var selectedPresenter = selected.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single();
            Assert.Same(navBrush, selectedPresenter.Background);

            var headingCenterY = heading.TranslatePoint(new Point(0, heading.Bounds.Height / 2), window)!.Value.Y;
            var iconCenterY = selected.TranslatePoint(new Point(0, selected.Bounds.Height / 2), window)!.Value.Y;
            Assert.InRange(Math.Abs(iconCenterY - headingCenterY), 0, 2);

            // Switching Continue watching to Series (0 matching items) must not jump Recently added vertically.
            var recentYBefore = heading.TranslatePoint(default, window)!.Value.Y;
            continueFilter.SetCurrentValue(ListBox.SelectedItemProperty, HomeViewModel.ShelfTypes[2]);
            await Ui.WaitUntil(() => home.ContinueWatching.Count == 0);
            Ui.Flush();
            window.UpdateLayout();
            var recentYAfter = heading.TranslatePoint(default, window)!.Value.Y;
            Assert.Equal(recentYBefore, recentYAfter, 0.5);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RecentCard_Remove_DropsItFromTheRowOnly()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Klaus"));
        _library.Recent.Add(FakeLibrary.Card(2, "Arcane"));
        _library.Continue.Add(FakeLibrary.Resume(3, "Coco"));
        var (_, home) = await LoadedHome();
        Assert.All(home.RecentlyAdded, c => Assert.True(c.CanRemove));
        Assert.False(home.ContinueWatching[0].CanRemove);

        home.RecentlyAdded.Single(c => c.Name == "Klaus").RemoveCommand.Execute(null);

        await Ui.WaitUntil(() => home.RecentlyAdded.Count == 1);
        Assert.Equal("Arcane", home.RecentlyAdded[0].Name);
        Assert.Contains("dismiss:1", _library.Edits);
        Assert.Single(home.ContinueWatching);
    }

    [AvaloniaFact]
    public async Task RecentCard_Remove_Failure_IsLogged()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Klaus"));
        _library.DismissFailure = new InvalidOperationException("The server can't be reached.");
        var (_, home) = await LoadedHome();

        home.RecentlyAdded.Single().RemoveCommand.Execute(null);

        await Ui.WaitUntil(() => _hub.Recent.Any(e => e.Level == ActivityLevel.Error && e.Message.Contains("The server can't be reached.", StringComparison.Ordinal)));
        Assert.Single(home.RecentlyAdded);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void PosterCard_RightClick_OpensTheMenuOnlyOnARemovableCard(bool removable)
    {
        var card = removable
            ? PosterCardViewModel.For(FakeLibrary.Card(1, "Klaus"), Posters.None(), _ => { }, remove: _ => { })
            : PosterCardViewModel.For(FakeLibrary.Card(1, "Klaus"), Posters.None(), _ => { });
        var view = new PosterCard { DataContext = card };
        var window = new Window { Content = view };
        window.Show();
        var buttons = view.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(2, buttons.Count); // the poster and the text

        foreach (var button in buttons)
        {
            button.RaiseEvent(new ContextRequestedEventArgs());

            Assert.Equal(removable, view.ContextMenu!.IsOpen);
            if (removable) Assert.Equal(["Remove from Recently added"], view.ContextMenu.Items.OfType<MenuItem>().Select(i => i.Header));
            view.ContextMenu.Close();
        }
    }

    [AvaloniaFact]
    public async Task Row_OpenAll_NavigatesToFullList()
    {
        for (var i = 1; i <= 30; i++)
        {
            _library.Continue.Add(FakeLibrary.Resume(i, $"Film {i}"));
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
        }

        var (shell, home) = await LoadedHome();
        Assert.Equal(HomeViewModel.RowLimit, home.ContinueWatching.Count); // the row is short

        home.OpenContinueAllCommand.Execute(null);
        var continueList = Assert.IsType<ListViewModel>(shell.CurrentPage);
        await Ui.WaitUntil(() => continueList.IsLoaded);
        Assert.Equal("Continue watching", continueList.Title);
        Assert.Equal(30, continueList.Items.Count); // all in-progress items
        Assert.Contains(("ContinueWatching", int.MaxValue), _library.Limits);

        shell.NavigateCommand.Execute(MainWindowViewModel.HomePage);
        Ui.Arrive(shell);
        home.OpenRecentAllCommand.Execute(null);
        var recentList = Assert.IsType<ListViewModel>(shell.CurrentPage);
        await Ui.WaitUntil(() => recentList.IsLoaded);
        Assert.Equal("Recently added", recentList.Title);
        Assert.Equal(30, recentList.Items.Count); // the whole library
        Assert.Equal("Film 30", recentList.Items[0].Name); // newest first
        Assert.Contains(("RecentlyAdded", int.MaxValue), _library.Limits);
    }

    [AvaloniaFact]
    public async Task Home_Empty_ExplainsWhy()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Coco"));
        var (_, home) = await LoadedHome();

        Assert.True(home.NothingInProgress);

        var view = new HomeView { DataContext = home };
        new Window { Width = 1000, Height = 700, Content = view }.Show();
        var text = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Nothing in progress");
        Assert.True(text.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData("Continue watching")]
    [InlineData("Recently added")]
    public async Task Home_SectionHeading_IsOneButtonWithTheChevronCentredOnTheText(string heading)
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Coco"));
        var (_, home) = await LoadedHome();

        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Ui.Flush();

        var title = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == heading);
        var button = Assert.IsType<Button>(title.GetVisualAncestors().OfType<Button>().First());
        Assert.NotNull(button.Command);

        var chevron = button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
        var titleBox = title.TranslatePoint(new Point(0, title.Bounds.Height / 2), window)!.Value;
        var chevronBox = chevron.TranslatePoint(new Point(0, chevron.Bounds.Height / 2), window)!.Value;
        // Segoe UI's lowercase x-height center sits 0.164 * FontSize below the line-box center.
        var expectedOffset = title.FontSize * 0.164;
        Assert.InRange(chevronBox.Y - titleBox.Y, expectedOffset - 1, expectedOffset + 1);
    }

    [AvaloniaFact]
    public async Task Home_NothingAdded_WhileAScanRuns_SaysScanning()
    {
        var (_, home) = await LoadedHome();
        Assert.True(home.ShowNothingAdded);
        Assert.False(home.ShowBusy);

        _hub.BeginScan(1, "Torrent Downloads");
        Ui.Flush();

        Assert.False(home.ShowNothingAdded);
        Assert.True(home.ShowBusy);
        Assert.Equal("Scanning folders…", home.BusyTitle);
        var view = new HomeView { DataContext = home };
        new Window { Width = 1000, Height = 700, Content = view }.Show();
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("Scanning folders…", texts);
        Assert.Contains("Titles appear as they're found.", texts);
        Assert.DoesNotContain("Nothing added yet", texts);

        _hub.EndScan(1);
        _hub.SetPendingIdentification(2);
        Ui.Flush();
        Assert.Equal("Identifying 2 files…", home.BusyTitle);

        _hub.SetPendingIdentification(0);
        Ui.Flush();
        Assert.True(home.ShowNothingAdded);
        Assert.False(home.ShowBusy);

        // Once there are titles, a scan has nothing to say on the empty row.
        _library.Recent.Add(FakeLibrary.Card(1, "Coco"));
        await home.RefreshAsync();
        _hub.BeginScan(1, "Torrent Downloads");
        Ui.Flush();
        Assert.False(home.ShowBusy);
        Assert.False(home.ShowNothingAdded);
    }

    // Cards 100 wide with a gap of 20: card n runs from 120n to 120n + 100.
    private static readonly (double, double)[] Cards = Enumerable.Range(0, 10).Select(n => (120.0 * n, 120.0 * n + 100)).ToArray();

    [Theory]
    [InlineData(0, 300, 1100, 240)]    // cards 0 and 1 whole, card 2 cut off: the next page starts at card 2
    [InlineData(0, 360, 1100, 360)]    // card 2 ends at 340, inside the room: the next page starts at card 3
    [InlineData(1000, 300, 1100, 1100)] // near the end: no further than the row goes
    [InlineData(0, 60, 1100, 60)]      // a card wider than the room: on by the room
    public void NextPage_StartsAtTheFirstCardNotShownWhole(double offset, double viewport, double max, double expected) =>
        Assert.Equal(expected, RowPager.NextPage(Cards, offset, viewport, max));

    [Theory]
    [InlineData(240, 300, 1100, 0)]    // back from card 2: cards 0 and 1 fill the room
    [InlineData(600, 300, 1100, 280)]  // card 4 (480 to 580) is the last cut off: the page ends with it
    [InlineData(250, 300, 1100, 40)]   // card 2 (240 to 340) cut off on the left: the page ends with it
    [InlineData(0, 300, 1100, 0)]      // at the start: stays
    public void PreviousPage_EndsAtTheLastCardNotShownWhole(double offset, double viewport, double max, double expected) =>
        Assert.Equal(expected, RowPager.PreviousPage(Cards, offset, viewport, max));

    [AvaloniaFact]
    public async Task Rows_PageWithTheKeyboard_FromAnywhereButATextBox()
    {
        for (var i = 1; i <= 14; i++)
        {
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
            _library.Continue.Add(FakeLibrary.Resume(i, $"Show {i}"));
        }
        var (shell, _) = await LoadedHome();
        var window = new MainWindow { DataContext = shell, Width = 900, Height = 700 };
        window.Show();
        window.Resources["SmoothScrolling"] = false;
        Ui.Flush();
        try
        {
            var continueRow = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "ContinueRow");
            var recentRow = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "RecentRow");
            window.FindControl<Button>("StatusStrip")!.Focus();
            Ui.Flush();

            window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
            Assert.True(continueRow.Offset.X > 0);
            Assert.Equal(0, recentRow.Offset.X);
            window.KeyPressQwerty(PhysicalKey.Q, RawInputModifiers.None);
            Assert.Equal(0, continueRow.Offset.X);

            window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.None);
            Assert.True(recentRow.Offset.X > 0);
            Assert.Equal(0, continueRow.Offset.X);
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            Assert.Equal(0, recentRow.Offset.X);

            // Typing a search moves nothing.
            shell.OpenSearchCommand.Execute(null);
            Ui.Flush();
            window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.None);
            Assert.Equal(0, continueRow.Offset.X);
            Assert.Equal(0, recentRow.Offset.X);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Rows_PageWithTheArrows_AndLeaveTheWheelToThePage()
    {
        for (var i = 1; i <= 14; i++)
        {
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
            _library.Continue.Add(FakeLibrary.Resume(i, $"Show {i}"));
        }
        var (_, home) = await LoadedHome();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 700, Height = 420, Content = view };
        window.Show();
        Ui.Flush();

        var page = view.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Page");
        var row = view.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "RecentRow");
        var items = view.GetVisualDescendants().OfType<ItemsControl>().First(s => s.Name == "RecentItems");
        var previous = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "RecentPrevious");
        var next = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "RecentNext");
        Assert.True(row.Extent.Width > row.Viewport.Width, "the row must overflow for this test");
        Assert.Equal(ScrollBarVisibility.Hidden, row.HorizontalScrollBarVisibility);

        // The wheel over a row scrolls the page, never the row, even at the bottom of the page.
        page.ScrollToEnd();
        Ui.Flush();
        var bottom = page.Offset.Y;
        var at = row.TranslatePoint(new Point(40, 40), window) ?? default;
        window.MouseWheel(at, new Vector(0, -1));
        window.MouseWheel(at, new Vector(0, 1));
        var pageStep = SmoothScrollPresenter.WheelStepFor(page.Viewport.Height);
        var rowStep = SmoothScrollPresenter.WheelStepFor(row.Viewport.Width);
        await Ui.WaitForFramesUntil(() => page.Offset.Y == bottom - pageStep);
        Assert.Equal(0, row.Offset.X);

        window.UpdateLayout();
        var overRow = row.TranslatePoint(new Point(40, 40), window) ?? default;
        window.MouseWheel(overRow, new Vector(-1, 0));
        await Ui.WaitForFramesUntil(() => row.Offset.X == rowStep);
        Assert.Equal(bottom - pageStep, page.Offset.Y);
        row.Offset = default;
        Ui.Flush();

        Assert.True(next.IsVisible && next.IsEnabled);
        Assert.False(previous.IsEnabled);

        // Next starts the row at the first card the room cut off.
        var cut = Enumerable.Range(0, items.ItemCount).Select(items.ContainerFromIndex)
            .First(c => c!.Bounds.Right > row.Viewport.Width)!;
        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, row.Offset.X);
        await Ui.WaitForFramesUntil(() => row.Offset.X == cut.Bounds.Left);
        await Ui.WaitUntil(() => previous.IsEnabled);

        previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Ui.WaitForFramesUntil(() => row.Offset.X == 0 && !previous.IsEnabled);

        // Paging on to the end turns Next off.
        for (var i = 0; i < 20 && next.IsEnabled; i++)
        {
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.Flush();
        }
        Assert.False(next.IsEnabled);
        await Ui.WaitForFramesUntil(() => row.Extent.Width - row.Viewport.Width == row.Offset.X);

        // Arrows over the row's ends: shown only with the pointer near an end the row can move towards.
        for (var i = 0; i < 20 && previous.IsEnabled; i++)
        {
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.Flush();
        }
        await Ui.WaitForFramesUntil(() => row.Offset.X == 0);
        var edges = view.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "RecentEdges");
        var edgePrevious = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "RecentEdgePrevious");
        var edgeNext = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "RecentEdgeNext");
        Point Over(double x) => edges.TranslatePoint(new Point(x, 100), window) ?? default;
        Assert.DoesNotContain("shown", edgeNext.Classes);
        window.MouseMove(Over(edges.Bounds.Width / 2));
        Ui.Flush();
        Assert.DoesNotContain("shown", edgeNext.Classes);
        window.MouseMove(Over(edges.Bounds.Width - 20));
        Ui.Flush();
        Assert.Contains("shown", edgeNext.Classes);
        window.MouseMove(Over(20));
        Ui.Flush();
        Assert.DoesNotContain("shown", edgeNext.Classes);
        Assert.DoesNotContain("shown", edgePrevious.Classes); // at the start, nothing to go back to

        window.Resources["SmoothScrolling"] = false;
        Ui.Flush();
        edgeNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(cut.Bounds.Left, row.Offset.X);
        window.MouseMove(Over(21));
        Ui.Flush();
        Assert.Contains("shown", edgePrevious.Classes);
        edgePrevious.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, row.Offset.X);
        Assert.Contains("shown", edgePrevious.Classes);
        Assert.Contains("atEnd", edgePrevious.Classes);
        window.MouseMove(Over(edges.Bounds.Width / 2));
        Ui.Flush();
        Assert.DoesNotContain("shown", edgePrevious.Classes);

        // A wide window fits the row: no arrows.
        window.Width = 4000;
        Ui.Flush();
        Assert.False(next.IsVisible);
        Assert.False(previous.IsVisible);
    }

    [AvaloniaFact]
    public async Task RowEdgeArrows_StayAtTheEndUntilPointerLeaves_SoFastClicksDoNotStartPlayback()
    {
        for (var i = 1; i <= 10; i++)
            _library.Continue.Add(FakeLibrary.Resume(i, $"Show {i}"));
        var (_, home) = await LoadedHome();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 700, Height = 520, Content = view };
        window.Show();
        window.Resources["SmoothScrolling"] = false;
        Ui.Flush();
        try
        {
            var row = view.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "ContinueRow");
            var edges = view.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "ContinueEdges");
            var edgePrevious = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ContinueEdgePrevious");
            var edgeNext = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ContinueEdgeNext");
            var headerPrevious = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ContinuePrevious");
            Point At(double x, double y = 100) => edges.TranslatePoint(new Point(x, y), window) ?? default;
            void Click(Point point)
            {
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Ui.Flush();
            }

            // At the start, hovering the left edge does not bring up the arrow or get in the way.
            var leftEdge = At(20);
            window.MouseMove(leftEdge);
            Ui.Flush();
            Assert.DoesNotContain("shown", edgePrevious.Classes);

            // Spam-click the right edge past the end: the button stays muted in place and absorbs extra clicks.
            var rightEdge = At(edges.Bounds.Width - 20);
            window.MouseMove(rightEdge);
            Ui.Flush();
            Assert.Contains("shown", edgeNext.Classes);
            Assert.DoesNotContain("atEnd", edgeNext.Classes);

            for (var i = 0; i < 12; i++) Click(rightEdge);
            Assert.Equal(row.Extent.Width - row.Viewport.Width, row.Offset.X, precision: 1);
            Assert.Contains("shown", edgeNext.Classes);
            Assert.Contains("atEnd", edgeNext.Classes);
            Assert.True(edgeNext.IsHitTestVisible);
            Assert.Empty(_playback.Played);

            // A small shift inside the 56 px strip keeps it held; paging back clears atEnd.
            window.MouseMove(At(edges.Bounds.Width - 30));
            Ui.Flush();
            Assert.Contains("shown", edgeNext.Classes);
            Assert.Contains("atEnd", edgeNext.Classes);
            headerPrevious.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.Flush();
            Assert.Contains("shown", edgeNext.Classes);
            Assert.DoesNotContain("atEnd", edgeNext.Classes);

            // Click back to the end, then move off the 56 px strip onto the last poster: the arrow hides.
            Click(rightEdge);
            Click(rightEdge);
            Assert.Contains("shown", edgeNext.Classes);
            Assert.Contains("atEnd", edgeNext.Classes);
            Assert.Empty(_playback.Played);

            window.MouseMove(At(edges.Bounds.Width - 70));
            Ui.Flush();
            Assert.DoesNotContain("shown", edgeNext.Classes);
            Assert.False(edgeNext.IsHitTestVisible);

            // Returning to the right edge while already at the end does not show the arrow; clicking plays the card.
            window.MouseMove(rightEdge);
            Ui.Flush();
            Assert.DoesNotContain("shown", edgeNext.Classes);
            Click(rightEdge);
            await Ui.WaitUntil(() => _playback.Played.Count == 1);

            // Spam-click the left edge back to the start: stays held at the start and absorbs extra clicks.
            window.MouseMove(leftEdge);
            Ui.Flush();
            Assert.Contains("shown", edgePrevious.Classes);
            Assert.DoesNotContain("atEnd", edgePrevious.Classes);
            for (var i = 0; i < 12; i++) Click(leftEdge);
            Assert.Equal(0, row.Offset.X);
            Assert.Contains("shown", edgePrevious.Classes);
            Assert.Contains("atEnd", edgePrevious.Classes);
            Assert.Single(_playback.Played);

            // Moving straight down below the poster onto the title text releases the hold too.
            window.MouseMove(At(20, edgePrevious.Bounds.Height + 16));
            Ui.Flush();
            Assert.DoesNotContain("shown", edgePrevious.Classes);

            // Moving back up onto the left edge at the start keeps it out of the way.
            window.MouseMove(leftEdge);
            Ui.Flush();
            Assert.DoesNotContain("shown", edgePrevious.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RowEdgeArrows_SpamClickedDuringSmoothScroll_StayHeldUntilPointerLeaves()
    {
        for (var i = 1; i <= 10; i++)
            _library.Continue.Add(FakeLibrary.Resume(i, $"Show {i}"));
        var (_, home) = await LoadedHome();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 700, Height = 520, Content = view };
        window.Show();
        Ui.Flush();
        try
        {
            var row = view.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "ContinueRow");
            var edges = view.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "ContinueEdges");
            var edgeNext = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ContinueEdgeNext");
            var rightEdge = edges.TranslatePoint(new Point(edges.Bounds.Width - 20, 100), window) ?? default;
            var onCard = edges.TranslatePoint(new Point(edges.Bounds.Width - 70, 100), window) ?? default;

            window.MouseMove(rightEdge);
            Ui.Flush();
            Assert.Contains("shown", edgeNext.Classes);

            // Rapid clicks before the smooth-scroll animation catches up.
            for (var i = 0; i < 12; i++)
            {
                window.MouseDown(rightEdge, MouseButton.Left);
                window.MouseUp(rightEdge, MouseButton.Left);
                Ui.Flush();
            }

            Assert.Contains("shown", edgeNext.Classes);
            Assert.Contains("atEnd", edgeNext.Classes);
            await Ui.WaitForFramesUntil(() => Math.Abs(row.Extent.Width - row.Viewport.Width - row.Offset.X) <= 1);
            Assert.Contains("shown", edgeNext.Classes);
            Assert.Contains("atEnd", edgeNext.Classes);

            // One more click after the slide settles still hits the held button, not the poster.
            window.MouseDown(rightEdge, MouseButton.Left);
            window.MouseUp(rightEdge, MouseButton.Left);
            Ui.Flush();
            Assert.Empty(_playback.Played);

            window.MouseMove(onCard);
            Ui.Flush();
            Assert.DoesNotContain("shown", edgeNext.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TitlePage_BackReturnsToTheWholePageItCameFrom()
    {
        _library.Recent.Add(FakeLibrary.Card(7, "Coco"));
        _library.Details[7] = FakeLibrary.Movie(7, "Coco");
        var (shell, home) = await LoadedHome();
        home.RecentlyAdded[0].OpenTitleCommand.Execute(null);
        var page = Assert.IsType<TitleViewModel>(shell.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded);
        Assert.Equal("Coco", page.Header.Name);

        page.BackCommand.Execute(null);

        Assert.Same(home, shell.CurrentPage);
    }

    [AvaloniaFact]
    public async Task TitlePage_RefreshesWhenTheLibraryChanges()
    {
        _library.Recent.Add(FakeLibrary.Card(7, "Coco"));
        _library.Details[7] = FakeLibrary.Movie(7, "Coco");
        var (shell, home) = await LoadedHome();
        home.RecentlyAdded[0].OpenTitleCommand.Execute(null);
        var page = Assert.IsType<TitleViewModel>(shell.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded);

        _library.Details[7] = FakeLibrary.Movie(7, "Coco, renamed");
        await Task.Run(_library.RaiseChanged);
        Ui.Flush();

        await Ui.WaitUntil(() => page.Header.Name == "Coco, renamed");
    }

    [AvaloniaFact]
    public async Task Sidebar_DropsTheTitlePage_AndBackFromNothingGoesHome()
    {
        _library.Recent.Add(FakeLibrary.Card(7, "Coco"));
        var (shell, home) = await LoadedHome();
        home.RecentlyAdded[0].OpenTitleCommand.Execute(null);

        shell.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(shell);
        Assert.IsType<TitleGridViewModel>(shell.CurrentPage);

        shell.OpenOnlineTitle(1, ReelCabin.Core.Metadata.TitleKind.Show);
        Ui.Arrive(shell);
        Assert.IsType<TitleViewModel>(shell.CurrentPage);
        ((TitleViewModel)shell.CurrentPage).BackCommand.Execute(null);
        Assert.IsType<TitleGridViewModel>(shell.CurrentPage); // not the Home page opened before the sidebar click
    }

    [AvaloniaFact]
    public async Task ClickingAContinueCard_ResumesThePlayback_OffTheUiThread()
    {
        _library.Continue.Add(FakeLibrary.Resume(7, "Klaus"));
        var (_, home) = await LoadedHome();

        home.ContinueWatching[0].OpenCommand.Execute(null);
        await Ui.WaitUntil(() => _playback.Played.Count == 1);

        var (fileId, fromStart, threadId) = _playback.Played.Single();
        Assert.Equal(70, fileId);
        Assert.False(fromStart);
        Assert.NotEqual(Environment.CurrentManagedThreadId, threadId);
    }

    [AvaloniaFact]
    public async Task ContinueCard_Text_OpensTheTitlePage_WithoutPlaying()
    {
        _library.Continue.Add(FakeLibrary.Resume(7, "Klaus"));
        _library.Details[7] = FakeLibrary.Movie(7, "Klaus");
        var (shell, home) = await LoadedHome();

        home.ContinueWatching[0].OpenTitleCommand.Execute(null);

        var page = Assert.IsType<TitleViewModel>(shell.CurrentPage);
        await Ui.WaitUntil(() => page.IsLoaded);
        Assert.Equal("Klaus", page.Header.Name);
        Assert.Empty(_playback.Played);
    }

    [AvaloniaFact]
    public async Task RecentCard_Poster_PlaysTheTitle_AndTheTextOpensItsPage()
    {
        _library.Recent.Add(FakeLibrary.Card(7, "Coco"));
        _library.Details[7] = FakeLibrary.Movie(7, "Coco");
        _library.Next[7] = 70;
        var (shell, home) = await LoadedHome();
        var card = home.RecentlyAdded[0];
        Assert.True(card.CanPlay);

        card.OpenCommand.Execute(null);
        await Ui.WaitUntil(() => _playback.Played.Count == 1);
        Assert.Equal(70, _playback.Played.Single().FileId);
        Assert.Same(home, shell.CurrentPage);

        card.OpenTitleCommand.Execute(null);
        Assert.IsType<TitleViewModel>(shell.CurrentPage);
        Assert.Single(_playback.Played);
    }

    [AvaloniaFact]
    public async Task RecentCard_OfAMissingTitle_OpensItsPage()
    {
        _library.Recent.Add(FakeLibrary.Card(7, "Coco") with { Missing = true, State = new CardState(false, false, false, false, false, false) });
        _library.Details[7] = FakeLibrary.Movie(7, "Coco");
        var (shell, home) = await LoadedHome();
        Assert.False(home.RecentlyAdded[0].CanPlay);

        home.RecentlyAdded[0].OpenCommand.Execute(null);

        Assert.IsType<TitleViewModel>(shell.CurrentPage);
        Assert.Empty(_playback.Played);
    }

    [AvaloniaFact]
    public async Task Posters_ResolveOnlyForCardsThatAskForThem()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Coco", poster: "/c.jpg"));
        _library.Recent.Add(FakeLibrary.Card(2, "Heat", poster: "/h.jpg"));
        _library.Recent.Add(FakeLibrary.Card(3, "Up")); // TMDB has no poster for it
        var (_, home) = await LoadedHome();
        Assert.Empty(_asked); // nothing scrolled into view yet

        var heat = home.RecentlyAdded.Single(c => c.Name == "Heat");
        heat.RequestPoster();
        home.RecentlyAdded.Single(c => c.Name == "Up").RequestPoster();
        await Ui.WaitUntil(() => heat.PosterLocalPath is not null);

        Assert.Equal("local:/h.jpg", heat.PosterLocalPath);
        Assert.Equal(["/h.jpg"], _asked);
        Assert.Null(home.RecentlyAdded.Single(c => c.Name == "Coco").PosterLocalPath);
    }

    [AvaloniaFact]
    public async Task Posters_AreNotAskedForAgain_WhenAlreadyResolved()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Coco", poster: "/c.jpg"));
        var (_, home) = await LoadedHome();
        var coco = home.RecentlyAdded[0];
        coco.RequestPoster();
        await Ui.WaitUntil(() => coco.PosterLocalPath is not null);

        coco.RequestPoster();
        coco.RequestPoster();
        await Task.Delay(50);

        Assert.Single(_asked);
    }

    [AvaloniaFact]
    public async Task Refresh_KeepsTheCardsAndTheirPosters_WhenNothingChanged()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Coco", poster: "/c.jpg"));
        var (_, home) = await LoadedHome();
        var coco = home.RecentlyAdded[0];
        coco.RequestPoster();
        await Ui.WaitUntil(() => coco.PosterLocalPath is not null);

        await home.RefreshAsync();

        Assert.Same(coco, home.RecentlyAdded[0]); // same card, so no redraw and no flicker
        Assert.Equal("local:/c.jpg", home.RecentlyAdded[0].PosterLocalPath);
    }

    [AvaloniaFact]
    public async Task Refresh_ChangedProgress_KeepsTheResolvedPoster()
    {
        _library.Continue.Add(FakeLibrary.Resume(1, "Klaus", poster: "/k.jpg", position: 100));
        var (_, home) = await LoadedHome();
        var card = home.ContinueWatching[0];
        card.RequestPoster();
        await Ui.WaitUntil(() => card.PosterLocalPath is not null);

        _library.Continue[0] = FakeLibrary.Resume(1, "Klaus", poster: "/k.jpg", position: 3000);
        await home.RefreshAsync();

        Assert.NotSame(card, home.ContinueWatching[0]);
        Assert.Equal("local:/k.jpg", home.ContinueWatching[0].PosterLocalPath); // no placeholder frame
        Assert.Equal(0.5, home.ContinueWatching[0].Progress);
    }

    [Theory]
    [InlineData(1.5, 6000, 0.03)] // opened for a moment: still shows a sliver
    [InlineData(100, 0, 0.03)]    // length unknown: still shows a sliver
    [InlineData(3000, 6000, 0.5)] // far enough along: the real fraction
    public void ContinueCard_ShowsAtLeastTheMinimumBar(double position, double duration, double expected)
    {
        var card = PosterCardViewModel.For(
            FakeLibrary.Resume(1, "Klaus", position: position, duration: duration), new PosterLoader((_, _, _) => Task.FromResult<string?>(null)), _ => { });

        Assert.Equal(expected, card.Progress);
        Assert.True(card.HasProgress);
    }

    [AvaloniaFact]
    public void ContinueCard_ProgressBarStaysInsideThePoster()
    {
        var card = PosterCardViewModel.For(FakeLibrary.Resume(1, "Klaus", position: 60, duration: 6000), Posters.None(), _ => { });
        var view = new PosterCard { DataContext = card };
        var window = new Window { Content = view };
        window.Show();
        Ui.Flush();

        var bar = view.GetVisualDescendants().OfType<ProgressBar>().Single();

        // A bar wider than the poster is centred and spills over both edges, so a small fill lands outside it and is clipped.
        Assert.Equal(0, bar.Bounds.X);
        Assert.Equal(view.Width, bar.Bounds.Width);
    }

    [AvaloniaFact]
    public async Task LeavingThePage_CancelsPosterWork()
    {
        var gate = new TaskCompletionSource<string?>();
        var cancelled = false;
        var loader = new PosterLoader(async (_, _, ct) =>
        {
            ct.Register(() => cancelled = true);
            return await gate.Task;
        });
        var card = PosterCardViewModel.For(FakeLibrary.Card(1, "Coco", poster: "/c.jpg"), loader, _ => { });

        card.RequestPoster();
        await Task.Delay(50);
        card.CancelPoster();
        await Ui.WaitUntil(() => cancelled);
        gate.SetResult("late");
        await Task.Delay(50);
        Ui.Flush();

        Assert.Null(card.PosterLocalPath); // a late answer for a card nobody shows is dropped
    }

    [AvaloniaFact]
    public async Task LibraryChange_ReloadsTheGridOnlyWhileItIsOpen()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Coco"));
        var (shell, _) = await LoadedHome();
        // The first loads: Movies and Shows, and Collections, which reads both.
        await Ui.WaitUntil(() => _library.TitleQueries.Count == 4);

        _library.RaiseChanged();
        Ui.Flush();
        await Task.Delay(50); // for a reload that must not come
        Ui.Flush();
        Assert.Equal(4, _library.TitleQueries.Count); // Home is open: the big grids stay untouched

        shell.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(shell);
        var grid = Assert.IsType<TitleGridViewModel>(shell.CurrentPage);
        await Ui.WaitUntil(() => grid.IsLoaded);
        var queries = _library.TitleQueries.Count;

        _library.TitleCards.Add(FakeLibrary.Card(2, "Heat"));
        _library.RaiseChanged();
        Ui.Flush();
        await Ui.WaitUntil(() => grid.Items.Count == 2);

        Assert.True(_library.TitleQueries.Count > queries);
    }
}
