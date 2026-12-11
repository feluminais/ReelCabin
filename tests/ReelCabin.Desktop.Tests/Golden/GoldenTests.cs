using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// Each page as a person sees it, compared with a baseline frame (see <see cref="Golden"/>), in the Dark theme (what
/// the default theme shows on a Windows set to dark mode) and in Light, the one light theme. The settings name the
/// theme drawn. The main window is 1280x800, and a window of its own (first run, a sharing dialog, the guide) keeps the
/// size it takes beside it.
/// </summary>
public sealed class GoldenTests
{
    private const int Width = 1280;
    private const int Height = 800;

    // Theme and display scale in percent.
    public static TheoryData<string, int> Looks => new()
    {
        { "dark", 100 },
        { "light", 100 },
        { "dark", 150 },
    };

    public static TheoryData<string> Themes => new() { "dark", "light" };

    [AvaloniaTheory]
    [MemberData(nameof(Looks))]
    public async Task Home(string theme, int scale)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var shell = world.Shell();
        await Show(shell, theme, scale, "home", () =>
        {
            world.Library.RaiseChanged(); // what a finished scan does: Home reads the library
            return Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
        });
    }

    // A title page finds its poster's file on the thread pool after it has loaded, out of sight of Golden.Settle, which
    // waits only for posters that have a file to decode. So the page counts as open once the file is there.
    [AvaloniaTheory]
    [MemberData(nameof(Looks))]
    public async Task TitleShow(string theme, int scale)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var shell = world.Shell();
        await Show(shell, theme, scale, "title-show", () =>
        {
            shell.OpenTitle(GoldenWorld.ShowId);
            Ui.Arrive(shell);
            return Ui.WaitUntil(() => shell.CurrentPage is TitleViewModel
            {
                IsLoaded: true, Graph.IsComplete: true, PosterLocalPath: not null,
            });
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task TitleFilm(string theme)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var shell = world.Shell();
        await Show(shell, theme, 100, "title-film", () =>
        {
            shell.OpenTitle(GoldenWorld.FilmId);
            Ui.Arrive(shell);
            return Ui.WaitUntil(() =>
                shell.CurrentPage is TitleViewModel { IsLoaded: true, PosterLocalPath: not null });
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public Task Library(string theme) =>
        Page(theme, "library", MainWindowViewModel.MoviesPage, page => page is TitleGridViewModel { IsLoaded: true });

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public Task Collections(string theme) =>
        Page(theme, "collections", MainWindowViewModel.CollectionsPage, page => page is CollectionsViewModel { IsLoaded: true });

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public Task Watchlist(string theme) =>
        Page(theme, "watchlist", MainWindowViewModel.WatchlistPage, page => page is WatchlistViewModel { IsLoaded: true });

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public Task Settings(string theme) =>
        Page(theme, "settings", MainWindowViewModel.SettingsPage, page => page is SettingsViewModel { PlayerStatus.Length: > 0 });

    // The palette over Home with a word typed: the library's match first, then what TMDB found once the online wait is
    // over.
    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task Search(string theme)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var shell = world.Shell();
        await Show(shell, theme, 100, "search", async () =>
        {
            world.Library.RaiseChanged();
            await Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
            shell.OpenSearchCommand.Execute(null);
            shell.Search.Query = "dark";
            await Ui.WaitUntil(() => shell.Search.LibraryTask.IsCompleted);
            world.Titles.Clock.Advance(SearchPaletteViewModel.OnlineDelay);
            await Ui.WaitUntil(() => shell.Search.Rows.Any(r => r.Text == "Dark Waters"));
            // The posters' files are found on the thread pool, as a title page's is.
            await Ui.WaitUntil(() => shell.Search.Rows.All(r => r.Poster is not { PosterPath: not null, PosterLocalPath: null }));
        });
    }

    // The guide at its first page, in its own window beside the main one.
    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task Guide(string theme)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var shell = world.Shell();
        var window = Dressed(new MainWindow { DataContext = shell, Width = Width, Height = Height }, theme);
        window.Show();
        try
        {
            shell.Guide!.OpenAt(GuidePage.Overview);
            Ui.Flush();
            var guide = window.OwnedWindows.OfType<GuideWindow>().Single();
            await Golden.Check(Dressed(guide, theme), $"guide-{theme}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task FirstRun(string theme)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var settings = new SettingsStore(world.SettingsPath);
        var model = new FirstRunViewModel(settings, new ConnectViewModel(settings, "Laptop", () => true, null), StartStep.Choice,
            world.SettingsPath, new StartActions(() => { }, () => { }, () => { }), null);
        var window = Dressed(new FirstRunWindow { DataContext = model }, theme);
        window.Show();
        try
        {
            await Golden.Check(window, $"first-run-{theme}");
        }
        finally
        {
            window.Close();
        }
    }

    // Sharing's Add person dialog as it opens, over the main window, with the library's two folders to choose from.
    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task Sharing(string theme)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var owner = Dressed(new MainWindow { DataContext = world.Shell(), Width = Width, Height = Height }, theme);
        owner.Show();
        try
        {
            var folders = world.Library.FolderRows.Select(f => new FolderChoice(f, isChecked: false)).ToList();
            var panel = new SharingPanel { Step = new AddPersonStep(folders, _ => Task.CompletedTask) };
            var dialog = Dressed(new SharingDialog(panel), theme);
            _ = dialog.ShowDialog(owner);
            try
            {
                await Golden.Check(dialog, $"sharing-{theme}");
            }
            finally
            {
                dialog.Close();
            }
        }
        finally
        {
            owner.Close();
        }
    }

    // A page the sidebar opens, once it has loaded.
    private static async Task Page(string theme, string name, string key, Func<object, bool> loaded)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld(theme);
        var shell = world.Shell();
        await Show(shell, theme, 100, name, () =>
        {
            shell.NavigateCommand.Execute(key);
            Ui.Arrive(shell);
            return Ui.WaitUntil(() => loaded(shell.CurrentPage));
        });
    }

    private static async Task Show(MainWindowViewModel shell, string theme, int scale, string page, Func<Task> open)
    {
        var window = Dressed(new MainWindow { DataContext = shell, Width = Width, Height = Height }, theme, scale);
        window.Show();
        try
        {
            if (scale != 100) window.SetRenderScaling(scale / 100.0);
            await open();
            var name = scale == 100 ? $"{page}-{theme}" : $"{page}-{theme}-{scale}";
            await Golden.Check(window, name);
        }
        finally
        {
            window.Close();
        }
    }

    // The theme, and the sizes the app's UiSizeController gives with the default settings, a 1280 wide main window and
    // Windows' animation effects off (the still look Golden.Begin holds). Set on each window alone, so nothing app-wide
    // is left for the next test. A text box's caret blinks on a timer, so it stays shown instead: a focused box then
    // looks the same in every frame.
    private static T Dressed<T>(T window, string theme, int scale = 100)
        where T : TopLevel
    {
        window.RequestedThemeVariant = Appearance.Resolve(theme);
        UiSizes.For(new AppSettings(), Width, animations: false).Apply(window.Resources, scale / 100.0);
        window.Styles.Add(new Style(x => x.OfType<TextBox>())
        {
            Setters = { new Setter(TextBox.CaretBlinkIntervalProperty, TimeSpan.Zero) },
        });
        return window;
    }
}
