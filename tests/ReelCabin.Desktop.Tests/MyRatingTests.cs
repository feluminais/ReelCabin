using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>Rating titles and episodes on this PC, with the test module keeping the ratings.</summary>
public sealed class MyRatingTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("reelcabin-my-ratings-").FullName;
    private readonly CardWorld _world = new();
    private readonly SettingsStore _store;
    private readonly AddonManager _addons;
    private readonly PersonalRatings _mine;
    private readonly List<MyRatingViewModel> _popups = [];

    public MyRatingTests()
    {
        _store = new SettingsStore(Path.Combine(_root, "settings.json"));
        _addons = new AddonManager(Path.Combine(_root, "addons"), _store, "1.0.0", _world.Hub);
        _mine = new PersonalRatings(_addons, _world.Hub, TimeProvider.System);
        _world.Titles.Ratings = new RatingSwitches(_store, _mine);
    }

    public async ValueTask DisposeAsync()
    {
        await _addons.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task AddModuleAsync()
    {
        await _addons.AddAsync(await _addons.ReadAsync(AddonPackages.Pack(_root, "ok"), Ct), Ct);
        await Ui.WaitUntil(() => _mine.IsOn, TimeSpan.FromSeconds(10));
    }

    private Task Rate(TitleKind kind, int tmdbId, string name, int value, int? season = null, int? episode = null, string? episodeName = null, int? year = null) =>
        _mine.SetAsync(new RatingTarget(RatingTarget.KeyOf(kind, tmdbId, season, episode), name, year, null, episodeName), value);

    private TitleServices Services() => _world.Services() with { Dialogs = _world.Dialogs with { Rate = _popups.Add } };

    private CardMenu Menu => field ??= new CardMenu(Services(), () => { });

    private TitleViewModel Page(int titleId) =>
        new(titleId, Services(), new TitleNavigation(() => { }, () => { }, _ => { }, OpenTitle: _world.Opened.Add, Cards: Menu));

    private TitleCard Film(int id, string name, int? tmdbId, TitleKind kind = TitleKind.Movie, bool hidden = false, int year = 2000)
    {
        var card = FakeLibrary.Card(id, name, kind, year, hidden: hidden) with { TmdbId = tmdbId };
        _world.Library.TitleCards.Add(card);
        return card;
    }

    private async Task<MyRatingsViewModel> MyRatings()
    {
        var page = new MyRatingsViewModel(Services(), Menu, _world.Opened.Add, (id, kind) => _world.OpenedOnline.Add((id, kind)));
        await page.RefreshAsync();
        return page;
    }

    private static string[] Names(CardPageViewModel page) => page.Items.OfType<PosterCardViewModel>().Select(c => c.Name).ToArray();

    private async Task<TitleGridViewModel> Grid()
    {
        var grid = new TitleGridViewModel(TitleKind.Movie, _world.Library, _world.Hub, Posters.None(), _world.Actions, _world.Capabilities, Menu,
            owner: _world.Library, ratings: _world.Titles.Ratings);
        await grid.RefreshAsync();
        return grid;
    }

    // ---- The title page ----

    [AvaloniaFact]
    public async Task TheTitlePage_RatesAndTakesItBackWithAnUndo()
    {
        await AddModuleAsync();
        _world.Library.Details[1] = FakeLibrary.Movie(1, "Heat");
        var page = Page(1);
        await page.OpenAsync();
        Assert.Null(page.MyRating!.Value);

        await page.MyRating.RateAsync(87);
        Assert.Equal(87, _mine.Of(RatingTarget.KeyOf(TitleKind.Movie, 101)));
        Assert.Equal(("Heat", 1999, "/p.jpg"), _mine.All.Select(r => (r.Name, r.Year, r.PosterPath)).Single());

        await page.MyRating.ClearCommand.ExecuteAsync(null);
        Assert.Empty(_mine.All);
    }

    [AvaloniaFact]
    public async Task TheTitlePage_HasNoRatingRow_WithoutTheModule()
    {
        _world.Library.Details[1] = FakeLibrary.Movie(1, "Heat");
        var page = Page(1);
        await page.OpenAsync();

        Assert.Null(page.MyRating);
    }

    [AvaloniaTheory]
    [InlineData("64", 64)]
    [InlineData(" 100 ", 100)]
    [InlineData("0", 87)]
    [InlineData("101", 87)]
    [InlineData("8.5", 87)]
    [InlineData("", null)]
    public async Task TheNumberField_TakesOneToAHundred(string typed, int? expected)
    {
        await AddModuleAsync();
        await Rate(TitleKind.Movie, 101, "Heat", 87);
        var rating = new MyRatingViewModel(_mine, new RatingTarget(RatingTarget.KeyOf(TitleKind.Movie, 101), "Heat", null, null), new UndoNoticeViewModel());

        rating.Text = typed;
        await Ui.WaitUntil(() => _mine.Of(rating.Target.Key) == expected, TimeSpan.FromSeconds(5));

        Assert.Equal(expected, rating.Value);
        Assert.Equal(expected?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", rating.Text);
    }

    [AvaloniaFact]
    public async Task EpisodeRows_HaveAStar_UnlessThatIsOff()
    {
        await AddModuleAsync();
        await Rate(TitleKind.Show, 101, "Arcane", 97, 1, 2);
        _world.Library.Details[1] = FakeLibrary.Show(1, "Arcane", FakeLibrary.Season(1, 1,
            FakeLibrary.Episode(11, 1, 1, "Welcome to the Playground", 21), FakeLibrary.Episode(12, 1, 2, "Some Mysteries Are Better Left Unsolved", 22)));
        var page = Page(1);
        await page.OpenAsync();

        var rows = page.Seasons[0].Episodes;
        Assert.Equal([null, 97], rows.Select(r => r.MyRating));
        rows[0].RateCommand.Execute(null);
        Assert.Equal("S01E01 · Welcome to the Playground", Assert.Single(_popups).Name);

        _store.Update(s => s with { RateEpisodes = false });
        await page.RefreshAsync();
        Assert.All(rows, r => Assert.False(r.CanRate));
        Assert.NotNull(page.MyRating); // the show itself still can be
    }

    // ---- Cards ----

    [AvaloniaFact]
    public async Task ACard_ShowsTheRating_AndItsMenuRates()
    {
        await AddModuleAsync();
        Film(1, "Heat", 949);
        Film(2, "Home video", null);
        await Rate(TitleKind.Movie, 949, "Heat", 87);

        var grid = await Grid();
        Assert.Equal("★ 87", grid.Card("Heat").MyRatingBadge);
        var entry = grid.Card("Heat").MenuEntries().Entry("Rate");
        Assert.Equal("★ 87", entry.Badge);
        await entry.Run!();
        Assert.Equal(87, Assert.Single(_popups).Value);
        Assert.DoesNotContain("Rate", grid.Card("Home video").MenuEntries().Headers());

        _store.Update(s => s with { Ratings = s.Ratings with { MyRating = false } });
        await grid.RefreshAsync();
        Assert.False(grid.Card("Heat").HasMyRatingBadge);
    }

    [AvaloniaFact]
    public async Task AGrid_SortsAndFiltersByIt_WhileTheModuleIsOn()
    {
        Film(1, "Alien", 1);
        Film(2, "Brazil", 2);
        Film(3, "Casino", 3);
        var before = await Grid();
        Assert.DoesNotContain(SortOption.MyRating, before.SortOptions);
        Assert.False(before.Filter!.ShowMyRating);

        await AddModuleAsync();
        await Rate(TitleKind.Movie, 2, "Brazil", 60);
        await Rate(TitleKind.Movie, 3, "Casino", 90);
        var grid = await Grid();
        grid.SelectedSort = grid.SortOptions.Single(o => o.Label == "My rating");
        await Ui.WaitUntil(() => grid.Names() is ["Casino", "Brazil", "Alien"], TimeSpan.FromSeconds(5));

        grid.Filter!.SelectedMyRating = grid.Filter.MyRatings.Single(c => c.Label == "★ 80+");
        await Ui.WaitUntil(() => grid.Names() is ["Casino"], TimeSpan.FromSeconds(5));
        grid.Filter.SelectedMyRating = grid.Filter.MyRatings.Single(c => c.Label == "Not rated");
        await Ui.WaitUntil(() => grid.Names() is ["Alien"], TimeSpan.FromSeconds(5));
    }

    // ---- The page ----

    [AvaloniaFact]
    public async Task ThePage_ListsWhatIsRated_InTheLibraryOrNot()
    {
        await AddModuleAsync();
        Film(1, "Heat", 949, year: 1995);
        Film(2, "Arcane", 94605, TitleKind.Show, year: 2021);
        Film(3, "Secret", 3, hidden: true);
        Film(4, "Never rated", 4);
        await Rate(TitleKind.Movie, 949, "Heat", 87);
        await Rate(TitleKind.Movie, 3, "Secret", 99);
        await Rate(TitleKind.Movie, 578, "Jaws", 91, year: 1975);
        await Rate(TitleKind.Show, 94605, "Arcane", 95, 1, 9, "The Monster You Created", 2021);

        var page = await MyRatings();

        Assert.Equal(["Arcane", "Jaws", "Heat"], Names(page));
        var cards = page.Items.OfType<PosterCardViewModel>().ToList();
        Assert.Equal(["★ 95", "★ 91", "★ 87"], cards.Select(c => c.MyRatingBadge));
        Assert.Equal(("S01E09", "The Monster You Created"), (cards[0].EpisodeBadge, cards[0].Subtitle));
        Assert.Contains(TitleViewModel.NotInLibraryTag, cards[1].Subtitle);

        foreach (var card in cards) card.OpenCommand.Execute(null);
        Assert.Equal([2, 1], _world.Opened);
        Assert.Equal([(578, TitleKind.Movie)], _world.OpenedOnline);
    }

    [AvaloniaFact]
    public async Task ThePage_SwitchesKindsAndSorts()
    {
        await AddModuleAsync();
        await Rate(TitleKind.Movie, 1, "Zodiac", 80, year: 2007);
        await Rate(TitleKind.Movie, 2, "Alien", 70, year: 1979);
        await Rate(TitleKind.Show, 3, "Lost", 60, year: 2004);
        await Rate(TitleKind.Show, 3, "Lost", 75, 1, 2, year: 2004);
        await Rate(TitleKind.Show, 3, "Lost", 75, 1, 1, year: 2004);
        var page = await MyRatings();
        Assert.Equal(["Zodiac", "Lost", "Lost", "Alien", "Lost"], Names(page));

        async Task Shows(int kind, params string[] names)
        {
            page.Kinds.PickCommand.Execute(page.Kinds.Options[kind]);
            await page.RefreshAsync();
            Assert.Equal(names, Names(page));
        }

        await Shows(1, "Zodiac", "Alien");
        await Shows(2, "Lost");
        await Shows(3, "Lost", "Lost");
        Assert.Equal(["S01E01", "S01E02"], page.Items.OfType<PosterCardViewModel>().Select(c => c.EpisodeBadge));
        await Shows(0, "Zodiac", "Lost", "Lost", "Alien", "Lost");

        page.SortIndex = 2;
        await page.RefreshAsync();
        Assert.Equal(["Alien", "Lost", "Lost", "Lost", "Zodiac"], Names(page));
        page.SortIndex = 3;
        await page.RefreshAsync();
        Assert.Equal("Zodiac", Names(page)[0]);
        page.SortIndex = 1;
        await page.RefreshAsync();
        Assert.Equal("S01E01", page.Items.OfType<PosterCardViewModel>().First().EpisodeBadge); // the one rated last
    }

    [AvaloniaFact]
    public async Task TheSidebar_ListsThePage_WhileTheModuleIsOn()
    {
        var shell = new MainWindowViewModel(
            _world.Library, new StatusBarViewModel(_world.Hub), new ActivityPanelViewModel(_world.Hub), _world.Hub,
            new FoldersViewModel(_world.Library, new IdleFolderActions(), _world.Hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
            new SettingsViewModel(_store, new PlayerDetector(_ => false, () => [], _world.Hub), _world.Hub, () => Task.FromResult<string?>(null), _ => { }),
            Posters.None(), Services());
        Assert.DoesNotContain(shell.NavItems, i => i.Key == MainWindowViewModel.MyRatingsPage);

        await AddModuleAsync();
        await Ui.WaitUntil(() => shell.NavItems.Any(i => i.Key == MainWindowViewModel.MyRatingsPage), TimeSpan.FromSeconds(10));
        shell.NavigateCommand.Execute(MainWindowViewModel.MyRatingsPage);
        Ui.Arrive(shell);
        Assert.IsType<MyRatingsViewModel>(shell.CurrentPage);

        await _addons.TurnOffAsync("test", Ct);
        await Ui.WaitUntil(() => shell.NavItems.All(i => i.Key != MainWindowViewModel.MyRatingsPage), TimeSpan.FromSeconds(10));
        Ui.Arrive(shell);
        Assert.IsType<HomeViewModel>(shell.CurrentPage);
    }

    // ---- Settings ----

    [AvaloniaFact]
    public async Task SettingsOffersTheSwitches_WhileTheModuleIsOn()
    {
        var settings = new SettingsViewModel(
            _store, new PlayerDetector(_ => false, () => [], _world.Hub), _world.Hub, () => Task.FromResult<string?>(null), _ => { }, mine: _mine);
        Assert.False(settings.CanRate);
        Assert.True(settings.CardMyRating);
        Assert.True(settings.RateEpisodes);

        await AddModuleAsync();
        await Ui.WaitUntil(() => settings.CanRate, TimeSpan.FromSeconds(10));
        settings.CardMyRating = false;
        settings.RateEpisodes = false;

        Assert.False(_store.Load().Ratings.MyRating);
        Assert.False(_store.Load().RateEpisodes);
        settings.ResetToDefaultsCommand.Execute(null);
        Assert.True(settings.CardMyRating);
        Assert.True(settings.RateEpisodes);
    }

    // ---- The stars ----

    private static (RatingStrip Strip, Window Window, List<int> Picked) Stars(int? value)
    {
        var strip = new RatingStrip { Value = value, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        strip.SetValue(TextElement.FontSizeProperty, 14);
        var window = new Window { Width = 400, Height = 100, Content = strip };
        window.Show();
        Ui.Flush();
        var picked = new List<int>();
        strip.Picked += picked.Add;
        return (strip, window, picked);
    }

    [AvaloniaFact]
    public void TheStars_GiveWhatIsPointedAt_OnRelease()
    {
        var (strip, window, picked) = Stars(40);
        var y = strip.Bounds.Height / 2;

        window.MouseMove(new Point(strip.Bounds.Width - 0.5, y));
        Assert.Equal(100, strip.Preview);
        window.MouseDown(new Point(1, y), MouseButton.Left);
        window.MouseMove(new Point(strip.Bounds.Width / 2 - 2, y));
        Assert.Empty(picked);
        window.MouseUp(new Point(strip.Bounds.Width / 2 - 2, y), MouseButton.Left);

        Assert.Equal(50, Assert.Single(picked), 1.0);
        window.Close();
    }

    [AvaloniaFact]
    public void TheStars_MoveWithTheKeys()
    {
        var (strip, window, picked) = Stars(87);
        strip.Focus();

        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        Assert.Equal(78, strip.Preview);
        Assert.Empty(picked);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal([78], picked);

        window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(strip.Preview);
        Assert.Equal([78], picked);
        window.Close();
    }
}
