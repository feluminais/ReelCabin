using Avalonia.Headless.XUnit;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// Three pages in the 1280x800 main window, each compared with a baseline frame (see <see cref="Golden"/>). All three
/// are drawn in the Dark theme, and Home also in Light, the one light theme.
/// </summary>
public sealed class GoldenTests
{
    private const int Width = 1280;
    private const int Height = 800;

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public Task Home(string theme) => Check($"home-{theme}", theme, (world, shell) =>
    {
        world.Library.RaiseChanged(); // what a finished scan does: Home reads the library
        return Ui.WaitUntil(() => shell.CurrentPage is HomeViewModel { IsLoaded: true });
    });

    // A title page finds its poster's file on the thread pool after it has loaded, out of sight of Golden.Settle, which
    // waits only for posters that have a file to decode. So the page counts as open once the file is there.
    [AvaloniaFact]
    public Task TitleShow() => Check("title-show-dark", "dark", (_, shell) =>
    {
        shell.OpenTitle(GoldenWorld.ShowId);
        Ui.Arrive(shell);
        return Ui.WaitUntil(() => shell.CurrentPage is TitleViewModel
        {
            IsLoaded: true, Graph.IsComplete: true, PosterLocalPath: not null,
        });
    });

    [AvaloniaFact]
    public Task Library() => Check("library-dark", "dark", (_, shell) =>
    {
        shell.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
        Ui.Arrive(shell);
        return Ui.WaitUntil(() => shell.CurrentPage is TitleGridViewModel { IsLoaded: true });
    });

    // The window gets the theme, and the sizes the app's UiSizeController gives with the default settings and Windows'
    // animation effects off (the still look Golden.Begin holds). Set on the window alone, so nothing app-wide is left
    // for the next test.
    private static async Task Check(string name, string theme, Func<GoldenWorld, MainWindowViewModel, Task> open)
    {
        using var scene = Golden.Begin();
        using var world = new GoldenWorld();
        var shell = world.Shell();
        var window = new MainWindow
        {
            DataContext = shell, Width = Width, Height = Height, RequestedThemeVariant = Appearance.Resolve(theme),
        };
        UiSizes.For(new AppSettings(), Width, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            await open(world, shell);
            await Golden.Check(window, name);
        }
        finally
        {
            window.Close();
        }
    }
}
