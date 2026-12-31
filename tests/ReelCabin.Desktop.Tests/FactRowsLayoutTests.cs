using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The rows of facts on a title's page and their switches in Settings. The frames are saved by <see cref="Frames"/>.
/// </summary>
public sealed class FactRowsLayoutTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-fact-rows-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly TitleFacts Facts = new(
        ["Drama", "Action", "Crime", "Thriller"], [new PersonRef(1, "Christian Bale")], [new PersonRef(525, "Christopher Nolan")], "en", 152)
    {
        Writers = [new PersonRef(525, "Christopher Nolan"), new PersonRef(527, "Jonathan Nolan"), new PersonRef(3894, "David S. Goyer")],
        Producers = [new PersonRef(282, "Charles Roven"), new PersonRef(556, "Emma Thomas"), new PersonRef(525, "Christopher Nolan")],
        AgeRating = "PG-13", Countries = ["GB", "US"], Collection = "The Dark Knight Collection",
        Studios = [new StudioRef("Legendary Pictures", 923), new StudioRef("Syncopy", 9996), new StudioRef("DC Comics", 429)],
        Keywords = ["joker", "sadism", "chaos", "secret identity", "crime fighter", "superhero", "anti hero", "scarecrow", "tragic hero",
            "organized crime", "anti villain", "criminal mastermind", "vigilante", "neo-noir", "bold", "suspenseful"],
    };

    private static readonly TitleDetails Movie = new(155, TitleKind.Movie, "The Dark Knight", 2008, null, "x", 8.5, null, 152, [],
        ImdbId: "tt0468569", Facts: Facts, From: TitleSource.Tmdb | TitleSource.Omdb,
        Cast: Enumerable.Range(1, 12).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}")).ToList())
    {
        Extras = new TitleExtras
        {
            Tagline = "Welcome to a world without rules.", Released = new DateOnly(2008, 7, 16), RottenTomatoes = 94, Metacritic = 85,
            Awards = "Won 2 Oscars. 164 wins & 165 nominations total", Budget = 185_000_000, BoxOffice = 1_004_558_444,
            TrailerUrl = "https://www.youtube.com/watch?v=kmJLuwP3MbY", Website = "https://example.com/",
        },
    };

    [AvaloniaTheory]
    [InlineData(1100, false)]
    [InlineData(1100, true)]
    [InlineData(720, true)]
    public async Task TheRows_LineUp_AndStayInsideThePage(int width, bool everything)
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        var titles = new Titles(_library, _hub);
        if (everything) titles.PageFields = _ => (TitleFields)(-1);
        _library.Details[1] = FakeLibrary.Movie(1, "The Dark Knight") with
        {
            TmdbId = 155, Facts = Facts,
            Overview = "Batman raises the stakes in his war on crime. With the help of Lt. Jim Gordon and District Attorney Harvey Dent, "
                + "Batman sets out to dismantle the remaining criminal organizations that plague the streets.",
        };
        var page = titles.Page(1);
        await page.RefreshAsync();
        page.Facts.ShowDetails(155, TitleKind.Movie, Movie);

        var window = new Window { Width = width, Height = 1000, Content = new TitleView { DataContext = page } };
        window.Show();
        try
        {
            Settle(window);
            Frames.Save(window, $"title-{width}-{(everything ? "all" : "default")}");

            var rows = window.GetVisualDescendants().OfType<TitleFactRows>().Single();
            var labels = rows.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.DataContext is FactRow).ToList();
            var values = rows.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.DataContext is FactLink).ToList();
            Assert.Equal(page.Facts.Rows.Count, labels.Count);

            var labelEnd = labels.Max(l => In(l, window).Right);
            Assert.All(values, v => Assert.InRange(In(v, window).Left, labelEnd, width));
            Assert.All(values, v => Assert.True(In(v, window).Right <= width, $"{v.Text} ends at {In(v, window).Right}"));
            Assert.Single(page.Facts.Rows.Select((_, i) => rows.GetVisualDescendants().OfType<ItemsControl>().Skip(1).ElementAt(i))
                .Select(v => Math.Round(In(v, window).Left)).Distinct());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADescriptionFromWikipedia_SaysSoUnderIt()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        var facts = Facts with { Keywords = null, AgeRating = null };
        _library.Details[1] = FakeLibrary.Movie(1, "The Dark Knight") with
        {
            TmdbId = -468569, Facts = facts, Overview = "The Dark Knight is a 2008 superhero film directed by Christopher Nolan.",
        };
        var page = new Titles(_library, _hub).Page(1);
        await page.RefreshAsync();
        page.Facts.ShowDetails(-468569, TitleKind.Movie, Movie with
        {
            TmdbId = -468569, Facts = facts, From = TitleSource.Wikidata, OverviewUrl = "https://en.wikipedia.org/wiki/The_Dark_Knight",
        });

        var window = new Window { Width = 1100, Height = 800, Content = new TitleView { DataContext = page } };
        window.Show();
        try
        {
            Settle(window);
            Frames.Save(window, "title-wikipedia");

            var link = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ArticleLink");
            var description = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == page.Overview);
            Assert.True(link.IsEffectivelyVisible);
            Assert.True(In(link, window).Top >= In(description, window).Bottom);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(null, null)]
    [InlineData("a", null)]
    [InlineData("a", "b")]
    public void TheSwitches_AreAPartOfSettings(string? tmdb, string? omdb)
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(new AppSettings { TmdbKey = tmdb, OmdbKey = omdb });
        var settings = new SettingsViewModel(
            store, new PlayerDetector(_ => false, () => [], _hub), _hub, () => Task.FromResult<string?>(null), _ => { });
        var window = new Window { Width = 1200, Height = 900, Content = new SettingsView { DataContext = settings } };
        window.Show();
        try
        {
            Settle(window);
            var panel = window.GetVisualDescendants().OfType<TitlePageFieldsPanel>().Single();
            panel.BringIntoView(new Rect(0, 0, panel.Bounds.Width, 700));
            Settle(window);
            Frames.Save(window, $"settings-title-page-{(omdb is not null ? "both" : tmdb is not null ? "tmdb" : "none")}");

            Assert.True(panel.IsEffectivelyVisible);
            Assert.Equal(settings.TitlePage.Groups.Sum(g => g.Fields.Count), panel.GetVisualDescendants().OfType<CheckBox>().Count());
        }
        finally
        {
            window.Close();
        }
    }

    private static Rect In(Visual visual, Visual window) => new(visual.TranslatePoint(default, window)!.Value, visual.Bounds.Size);

    private static void Settle(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Ui.Flush();
            window.UpdateLayout();
        }
    }
}
