using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using ReelCabin.Tests;

namespace ReelCabin.Desktop.Tests;

/// <summary>Home's row of the episodes that come out in the next two weeks.</summary>
public sealed class UpcomingRowTests : IDisposable
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly SteppedClock _clock = new();
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"reelcabin-upcoming-{Guid.NewGuid():N}.json");
    private readonly List<int> _opened = [];

    public UpcomingRowTests() => _library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Shows"));

    public void Dispose() => File.Delete(_settingsPath);

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    private void Airs(int id, string name, int inDays, string episode = "S02E05") =>
        _library.Coming.Add(FakeLibrary.Airs(id, name, Today.AddDays(inDays), episode));

    private async Task<HomeViewModel> Home(RatingSwitches? ratings = null)
    {
        var home = new HomeViewModel(_library, _hub, Posters.None(), new PageActions(_opened.Add, _ => { }, _ => { }), () => { }, () => { },
            ratings: ratings, time: _clock);
        await home.RefreshAsync();
        return home;
    }

    private static string[] Cards(HomeViewModel home) => [.. home.Upcoming.Select(c => $"{c.Name} {c.EpisodeBadge} {c.TileSubtitle}")];

    [AvaloniaFact]
    public async Task ACard_HasTheEpisodeOnItsPoster_TheDayUnderIt_AndOpensTheShow()
    {
        Airs(1, "Severance", inDays: 1);
        Airs(2, "The Bear", inDays: 0, episode: "S04E01-E10");

        var home = await Home();

        Assert.Equal(["The Bear S04E01-E10 Today", "Severance S02E05 Tomorrow"], Cards(home));
        Assert.Equal("Severance, S02E05, Tomorrow", home.Upcoming[1].SpokenName);
        Assert.False(home.Upcoming[1].CanPlay);
        home.Upcoming[1].OpenCommand.Execute(null);
        home.Upcoming[1].OpenTitleCommand.Execute(null);
        Assert.Equal([1, 1], _opened);
    }

    // The same show can be in Recently added, where its poster plays.
    [AvaloniaFact]
    public async Task AShowInTwoRows_HasACardInEach()
    {
        _library.Recent.Add(FakeLibrary.Card(1, "Severance", Core.Metadata.TitleKind.Show));
        Airs(1, "Severance", inDays: 1);
        var home = await Home();
        var (recent, coming) = (home.RecentlyAdded[0], home.Upcoming[0]);

        await home.RefreshAsync();

        Assert.Same(recent, home.RecentlyAdded[0]);
        Assert.Same(coming, home.Upcoming[0]);
    }

    // A timer stands still while the PC sleeps, so the window asks too when it is used again.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheDayChanges_TheRowFollows(bool asleep)
    {
        Airs(1, "Over", inDays: 0);
        Airs(2, "Next", inDays: 1);
        Airs(3, "New in sight", inDays: 15);
        var home = await Home();
        Assert.Equal(["Over S02E05 Today", "Next S02E05 Tomorrow"], Cards(home));

        if (asleep)
        {
            _clock.SetWallClock(_clock.GetUtcNow().AddDays(1));
            await home.CheckDayAsync();
        }
        else
        {
            _clock.Advance(Assert.Single(_clock.Armed));
        }

        await Ui.WaitUntil(() => home.Upcoming[0].Name == "Next");
        Assert.Equal(["Next S02E05 Today", $"New in sight S02E05 {AirDay.Text(Today.AddDays(14), Today)}"], Cards(home));
        var next = TimeZoneInfo.ConvertTime(_clock.GetUtcNow() + Assert.Single(_clock.Armed), _clock.LocalTimeZone);
        Assert.Equal(Today.AddDays(1).ToDateTime(TimeOnly.MinValue), next.DateTime);
    }

    [AvaloniaFact]
    public async Task WhileTheDayIsTheSame_ComingBackToTheWindowReadsNothing()
    {
        Airs(1, "Next", inDays: 1);
        var home = await Home();
        var reads = 0;
        _library.OnQuery = _ => Interlocked.Increment(ref reads);

        Assert.True(home.CheckDayAsync().IsCompleted);

        Assert.Equal(0, reads);
    }

    [AvaloniaFact]
    public async Task Ratings_FollowTheSwitchesForCards_AndNoPlaceOfAnotherRow()
    {
        _library.Coming.Add(new UpcomingEpisode(
            FakeLibrary.Card(1, "Severance", Core.Metadata.TitleKind.Show) with { Rating = 8.4 }, "S02E05", Today));
        var store = new SettingsStore(_settingsPath);
        // A source can be switched off only while there are two.
        store.Update(s => s with
        {
            TmdbKey = "tmdb", OmdbKey = "omdb", Ratings = s.Ratings with { ContinueWatching = false, RecentlyAdded = false, Shows = false },
        });

        Assert.Single((await Home(new RatingSwitches(store))).Upcoming[0].Ratings);

        store.Update(s => s with { Ratings = s.Ratings with { CardTmdb = false, CardImdb = false } });
        Assert.Empty((await Home(new RatingSwitches(store))).Upcoming[0].Ratings);
    }

    private static ScrollViewer Scroller(Visual view, string name) => view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == name);

    [AvaloniaFact]
    public async Task TheRow_IsAbsentWithNothingComing_AndNothingAboveItMoves()
    {
        for (var i = 1; i <= 3; i++) _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
        var home = await Home();
        var view = new HomeView { DataContext = home };
        var window = new Window { Width = 900, Height = 1400, Content = view };
        window.Show();
        Ui.Flush();
        try
        {
            var shelf = view.FindControl<StackPanel>("UpcomingShelf")!;
            var recent = Scroller(view, "RecentRow");
            var before = recent.TranslatePoint(default, view);
            Assert.False(shelf.IsVisible);
            Assert.False(view.PageRow(Key.C));

            Airs(9, "Severance", inDays: 3);
            await home.RefreshAsync();
            Ui.Flush();

            Assert.True(shelf.IsVisible);
            Assert.Equal(before, recent.TranslatePoint(default, view));
            var card = Assert.Single(Scroller(view, "UpcomingRow").GetVisualDescendants().OfType<PosterCard>());
            Assert.Equal($"Severance, S02E05, {Today.AddDays(3).DayOfWeek}",
                AutomationProperties.GetName(card.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("card"))));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ZAndC_PageTheRow_AndNoOther()
    {
        for (var i = 1; i <= 14; i++)
        {
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
            Airs(100 + i, $"Show {i}", inDays: i - 1);
        }

        var shell = Shell();
        var window = new MainWindow { DataContext = shell, Width = 900, Height = 700 };
        window.Resources["SmoothScrolling"] = false;
        window.Show();
        _library.RaiseChanged();
        await Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
        Ui.Flush();
        try
        {
            var (recent, upcoming) = (Scroller(window, "RecentRow"), Scroller(window, "UpcomingRow"));
            window.FindControl<Button>("StatusStrip")!.Focus();

            window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
            Assert.True(upcoming.Offset.X > 0);
            Assert.Equal(0, recent.Offset.X);
            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.None);
            Assert.Equal(0, upcoming.Offset.X);
        }
        finally
        {
            window.Close();
        }
    }

    // The window opens sized for the two rows above. The bar that comes with a third one must not take a title's width.
    [AvaloniaFact]
    public async Task AtTheSizeTheWindowOpensWith_FiveTitlesShowWholeInEachRow()
    {
        for (var i = 1; i <= 8; i++)
        {
            _library.Continue.Add(FakeLibrary.Resume(i, $"Film {i}"));
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
            Airs(100 + i, $"Show {i}", inDays: i);
        }

        var size = WindowSize.Fit(new AppSettings(), Size.Infinity);
        var shell = Shell();
        var window = new MainWindow { DataContext = shell, Width = size.Width, Height = size.Height };
        UiSizes.For(new AppSettings(), size.Width).Apply(window.Resources, 1);
        window.Show();
        _library.RaiseChanged();
        await Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
        Ui.Flush();
        try
        {
            foreach (var name in new[] { "ContinueRow", "RecentRow", "UpcomingRow" })
            {
                var row = Scroller(window, name);
                var fifth = row.GetVisualDescendants().OfType<PosterCard>().ElementAt(4);
                var right = fifth.TranslatePoint(new Point(fifth.Bounds.Width, 0), row)!.Value.X;
                Assert.InRange(row.Bounds.Width - right, 0, 4);
            }
        }
        finally
        {
            window.Close();
        }
    }

    // Back from a title, or the first time: all three rows at once, the last one where it was left.
    [AvaloniaFact]
    public async Task TheFirstFrame_HasTheRow_WhereItWasLeft()
    {
        for (var i = 1; i <= 14; i++) Airs(i, $"Show {i}", inDays: 1);
        var home = await Home();
        var window = new Window { Width = 900, Height = 500 };
        window.Show();
        var first = new HomeView { DataContext = home };
        window.Content = first;
        Ui.Flush();
        Scroller(first, "UpcomingRow").Offset = new Vector(500, 0);
        Ui.Flush();
        window.Content = new Border();
        Ui.Flush();

        var back = new HomeView { DataContext = home };
        window.Content = back;
        Ui.FirstFrame(window);

        Assert.True(back.FindControl<StackPanel>("UpcomingShelf")!.IsVisible);
        Assert.Equal(500, Scroller(back, "UpcomingRow").Offset.X);
        window.Close();
    }

    private MainWindowViewModel Shell() => new(
        _library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub,
        new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
        new SettingsViewModel(
            new SettingsStore(_settingsPath), new PlayerDetector(_ => false, () => [], _hub), _hub, () => Task.FromResult<string?>(null), _ => { }),
        Posters.None(), new Titles(_library, _hub).Services(), timeProvider: _clock);
}
