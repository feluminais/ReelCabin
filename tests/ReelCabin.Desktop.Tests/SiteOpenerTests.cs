using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>Opening a title's page on IMDb or TMDB from its rating: the link, the question, and turning the question off and on.</summary>
public sealed class SiteOpenerTests : IDisposable
{
    private const string Url = "https://www.imdb.com/title/tt0113277/";

    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-sites-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly SettingsStore _settings;
    private readonly List<string> _asked = [];
    private readonly List<string> _opened = [];
    private AskedAnswer _answer = new(true);

    public SiteOpenerTests() => _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private Task OpenAsync() => new SiteOpener(_settings, (question, _) =>
    {
        _asked.Add(question);
        return Task.FromResult(_answer);
    }, _opened.Add, _hub).OpenAsync("Heat", "IMDb", Url);

    [Fact]
    public async Task Yes_OpensThePage_AndNoDoesNot()
    {
        await OpenAsync();
        Assert.Equal([Url], _opened);

        _answer = new(false, DontAskAgain: true);
        await OpenAsync();
        Assert.Single(_opened);
        Assert.Equal(["Open \"Heat\" on IMDb?", "Open \"Heat\" on IMDb?"], _asked);
        Assert.False(_settings.Load().SkipsQuestions); // a No is never kept
    }

    [Fact]
    public async Task DontAskAgain_OpensWithoutAsking_UntilAskAgain()
    {
        _answer = new(true, DontAskAgain: true);
        await OpenAsync();
        await OpenAsync();
        Assert.Single(_asked);
        Assert.Equal(2, _opened.Count);

        _settings.Update(s => s.AskAgain());
        await OpenAsync();
        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public void AskAgain_BringsBackTheCloseQuestionAndTheKeyReminderToo()
    {
        var skipped = new AppSettings { KeyReminderOff = true, Sharing = new() { Port = 5000, CloseWindow = CloseWhileSharing.Quit } };
        Assert.True(skipped.SkipsQuestions);

        var back = skipped.AskAgain();
        Assert.False(back.SkipsQuestions);
        Assert.False(back.KeyReminderOff);
        Assert.Equal(CloseWhileSharing.Ask, back.Sharing.CloseWindow);
        Assert.Equal(5000, back.Sharing.Port);
    }

    [AvaloniaFact]
    public void Settings_OffersAskAgain_OnlyWhileAQuestionIsOff()
    {
        var model = new SettingsViewModel(_settings, new PlayerDetector(_ => false, () => [], _hub), _hub, () => Task.FromResult<string?>(null), _ => { });
        Assert.False(model.SkipsQuestions);

        _settings.Update(s => s with { SkippedQuestions = SkippableQuestions.OpenSite });
        Assert.True(model.SkipsQuestions);

        model.AskAgainCommand.Execute(null);
        Assert.False(model.SkipsQuestions);
        Assert.Equal(SkippableQuestions.None, _settings.Load().SkippedQuestions);
    }

    [AvaloniaTheory]
    [InlineData("Yes", true)]
    [InlineData("No", false)]
    public async Task TheQuestion_SaysWhichPage_AndAnswersWithTheTick(string button, bool yes)
    {
        var owner = new Window();
        owner.Show();

        var answer = new Dialogs { Owner = owner }.AskAsync("Open \"Heat\" on IMDb?", Url);
        Ui.Flush();
        var dialog = Assert.Single(owner.OwnedWindows);
        Assert.Contains(Url, dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        dialog.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(new AskedAnswer(yes, DontAskAgain: yes), await answer);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task ATitlesRatings_OpenItsPages_OnceTheyAreKnown()
    {
        var library = new FakeLibrary();
        library.Details[1] = FakeLibrary.Movie(1, "Heat") with { TmdbId = 949, TmdbRating = 7.9, ImdbRating = 8.3 };
        library.Next[1] = 10;
        var titles = new Titles(library, _hub);
        titles.Search.WithCast[(949, TitleKind.Movie)] = new(949, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, [], ImdbId: "tt0113277", Cast: []);
        var sites = new List<string>();
        var page = new TitleViewModel(1, titles.Services() with
        {
            OpenSite = (title, site, url) =>
            {
                sites.Add($"{title} {site} {url}");
                return Task.CompletedTask;
            },
        }, titles.Navigation());
        await page.OpenAsync();

        Assert.Equal(["Open on TMDB", "Open on IMDb"], page.RatingLinks.Select(r => r.OpenText));
        foreach (var rating in page.RatingLinks) await rating.Open!.ExecuteAsync(null);
        Assert.Equal(["Heat TMDB https://www.themoviedb.org/movie/949", "Heat IMDb " + Url], sites);
    }

    [AvaloniaFact]
    public async Task ARatingWithNoKnownPage_IsOnlyText()
    {
        var library = new FakeLibrary();
        library.Details[1] = FakeLibrary.Movie(1, "Heat") with { TmdbId = 949, TmdbRating = 7.9, ImdbRating = 8.3 };
        library.Next[1] = 10;
        var titles = new Titles(library, _hub); // the source gives no IMDb id
        var page = titles.Page(1);
        await page.OpenAsync();
        var window = new Window { Width = 1000, Height = 800, Content = new TitleView { DataContext = page } };
        window.Show();
        Ui.Flush();

        var imdb = page.RatingLinks.Single(r => r.Pick.Source == RatingSource.Imdb);
        Assert.False(imdb.CanOpen);
        var label = window.GetVisualDescendants().OfType<RatingLabel>().Single(l => l.DataContext is RatingLink { Pick.Source: RatingSource.Imdb } && l.IsEffectivelyVisible);
        Assert.Null(label.FindAncestorOfType<Button>());
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("dark", 0)]
    [InlineData("dark", 1234)]
    [InlineData("light", 0)]
    [InlineData("light", 1234)]
    public async Task ATitlesRatings_HaveTheTextColour_AndOnlyOnesThatOpenAreTintedUnderThePointer(string theme, int votes)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var store = new SettingsStore(world.SettingsPath);
        store.Update(s => s with { Ratings = s.Ratings with { ShowVoteCounts = true } });
        world.Titles.Ratings = new RatingSwitches(store);
        world.Library.Details[1] = FakeLibrary.Movie(1, "Heat") with
        {
            TmdbId = 949, TmdbRating = 7.9, ImdbRating = 8.3, TmdbVotes = votes, ImdbVotes = votes, Overview = "A crew and a detective.",
        };
        var shell = world.Shell();
        // In the app's own window, whose styles reach the page too.
        var window = new MainWindow
        {
            DataContext = shell, Width = 1280, Height = 800, RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        shell.OpenTitle(1);
        Ui.Arrive(shell);
        await Ui.WaitUntil(() => shell.CurrentPage is TitleViewModel { IsLoaded: true });
        Ui.Flush();
        window.UpdateLayout();

        var normal = Colour(window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "A crew and a detective.").Foreground);
        window.TryFindResource("AccentTextBrush", window.ActualThemeVariant, out var accent);
        var ratings = window.GetVisualDescendants().OfType<RatingLabel>().Where(l => l.DataContext is RatingLink && l.IsEffectivelyVisible).ToList();
        Assert.Equal([true, false], ratings.Select(b => ((RatingLink)b.DataContext!).CanOpen)); // TMDB's page is known, IMDb's is not
        foreach (var rating in ratings)
        {
            Assert.Equal(votes, rating.Votes);
            var star = rating.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First();
            var number = rating.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.Equal((normal, normal), (Colour(star.Stroke), Colour(number.Foreground)));

            window.MouseMove(number.TranslatePoint(new Point(4, number.Bounds.Height / 2), window)!.Value);
            Ui.Flush();
            Assert.True(number.IsPointerOver);
            var hovered = ((RatingLink)rating.DataContext!).CanOpen ? Colour((IBrush?)accent) : normal;
            Assert.Equal((hovered, hovered), (Colour(star.Stroke), Colour(number.Foreground)));
        }

        window.Close();

        static Color Colour(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    }
}
