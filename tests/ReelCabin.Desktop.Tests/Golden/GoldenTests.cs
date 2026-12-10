using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// Each page as a person sees it, compared with a baseline frame (see <see cref="Golden"/>), in the Dark theme (what
/// the default theme shows on a Windows set to dark mode) and in Light, the one light theme. The settings name the
/// theme drawn. The main window is 1280x800.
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
            return Ui.WaitUntil(() => shell.CurrentPage is TitleViewModel { IsLoaded: true, Graph.IsComplete: true });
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
