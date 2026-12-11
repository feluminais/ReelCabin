using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public sealed class ThemeListTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-themes-").FullName;
    private readonly ActivityHub _hub = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [AvaloniaFact]
    public void EachThemeInTheList_ShowsItsOwnTile()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var settings = new SettingsViewModel(store, new PlayerDetector(_ => false, () => [], _hub), _hub,
            browsePlayer: () => Task.FromResult<string?>(null), openUrl: _ => { });
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Width = 640, Height = 700, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var list = view.FindControl<ItemsControl>("ThemePicker")!;
            Assert.Same(settings.ThemeOptions, list.ItemsSource);

            var tiles = list.GetVisualDescendants().OfType<ThemeTile>().Select(t => t.ThemeId).Distinct().Order().ToArray();
            Assert.Equal(settings.ThemeOptions.Select(o => o.Id).Order().ToArray(), tiles);
            Assert.All(list.GetVisualDescendants().OfType<ThemeTile>(), t => Assert.True(t.Bounds.Width > 0 && t.Bounds.Height > 0));

            // Clicking a theme swatch selects and persists it.
            var starPlatinum = list.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is ThemeOption { Id: Appearance.StarPlatinumId });
            starPlatinum.Command!.Execute(starPlatinum.CommandParameter);
            Ui.Flush();
            Assert.Equal(Appearance.StarPlatinumId, settings.SelectedTheme?.Id);
            Assert.Contains("selected", starPlatinum.Classes);

            // UI size segmented selector exposes all five sizes directly.
            var sizes = view.FindControl<ItemsControl>("UiSizePicker")!;
            var sizeButtons = sizes.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(settings.UiSizeOptions.Count, sizeButtons.Length);
            var larger = sizeButtons.Single(b => b.DataContext is UiSizeOption { Percent: 115 });
            larger.Command!.Execute(larger.CommandParameter);
            Ui.Flush();
            Assert.Equal(115, settings.SelectedUiSize?.Percent);
            Assert.Contains("selected", larger.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DefaultWindow_FitsAllSixThemes_AndScrollsWhenTheStripOverflows()
    {
        using var stack = new ShellStack();
        var shell = stack.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = shell };
        window.Show();
        try
        {
            shell.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
            Ui.Arrive(shell);
            Ui.Flush();
            window.UpdateLayout();
            Ui.Flush();
            var view = window.GetVisualDescendants().OfType<SettingsView>().Single();
            var list = view.FindControl<ItemsControl>("ThemePicker")!;
            var scroller = view.FindControl<ScrollViewer>("ThemeScroller")!;
            var previous = view.FindControl<Button>("ThemePrevButton")!;
            var next = view.FindControl<Button>("ThemeNextButton")!;
            Assert.Equal(6, list.ItemCount);
            Assert.True(scroller.Viewport.Width > 0);
            Assert.InRange(scroller.Extent.Width - scroller.Viewport.Width, -1, 1);
            Assert.False(previous.IsVisible);
            Assert.False(next.IsVisible);

            var themes = Assert.IsType<SettingsViewModel>(view.DataContext).ThemeOptions;
            list.ItemsSource = themes.Append(new ThemeOption("new-theme", "New theme")).ToArray();
            window.UpdateLayout();
            Ui.Flush();
            Assert.True(previous.IsVisible);
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsVisible);
            Assert.True(next.IsEnabled);
            next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Ui.Flush();
            Assert.True(scroller.Offset.X > 0);
            Assert.True(previous.IsEnabled);

            list.ItemsSource = themes;
            window.Width = window.MinWidth;
            window.UpdateLayout();
            Ui.Flush();
            Assert.True(next.IsVisible);
            window.Width = 1200;
            window.UpdateLayout();
            Ui.Flush();
            Assert.False(next.IsVisible);
            Assert.Equal(0, scroller.Offset.X);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1000)]
    [InlineData(500)]
    public void EveryThemeOption_HasTheSameSize(double windowWidth)
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var settings = new SettingsViewModel(store, new PlayerDetector(_ => false, () => [], _hub), _hub,
            browsePlayer: () => Task.FromResult<string?>(null), openUrl: _ => { });
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Width = windowWidth, Height = 700, Content = view };
        window.Show();
        try
        {
            Ui.Flush();
            var list = view.FindControl<ItemsControl>("ThemePicker")!;
            var buttons = list.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(settings.ThemeOptions.Count, buttons.Length);

            var expectedWidth = buttons[0].Bounds.Width;
            var expectedHeight = buttons[0].Bounds.Height;
            Assert.True(expectedWidth > 0 && expectedHeight > 0);
            Assert.All(buttons, b =>
            {
                Assert.Equal(expectedWidth, b.Bounds.Width, precision: 1);
                Assert.Equal(expectedHeight, b.Bounds.Height, precision: 1);
            });

            var tiles = list.GetVisualDescendants().OfType<ThemeTile>().ToArray();
            Assert.Equal(settings.ThemeOptions.Count, tiles.Length);
            Assert.All(tiles, t =>
            {
                Assert.Equal(tiles[0].Bounds.Width, t.Bounds.Width, precision: 1);
                Assert.Equal(tiles[0].Bounds.Height, t.Bounds.Height, precision: 1);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EveryThemeTile_ShowsThreeDistinctColors()
    {
        Avalonia.Styling.ThemeVariant[] themes = [Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark, .. Appearance.Named];
        foreach (var theme in themes)
        {
            var brushes = ThemeTile.Colours(theme);
            Assert.Equal(3, brushes.Length);
            var colors = brushes.Select(b => Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(b).Color).ToList();
            Assert.Equal(3, colors.Distinct().Count());
            Assert.True(Avalonia.Application.Current!.TryGetResource("PageBrush", theme, out var page));
            Assert.True(Avalonia.Application.Current!.TryGetResource("AccentBrush", theme, out var accent));
            Assert.Equal(((Avalonia.Media.ISolidColorBrush)page!).Color, colors[0]);
            Assert.Equal(((Avalonia.Media.ISolidColorBrush)accent!).Color, colors[1]);

            if (theme == Appearance.StarPlatinum)
                Assert.Equal(Avalonia.Media.Color.Parse("#F2C230"), colors[2]);
            else
            {
                Assert.True(Avalonia.Application.Current!.TryGetResource("SystemControlForegroundBaseHighBrush", theme, out var ink));
                Assert.Equal(((Avalonia.Media.ISolidColorBrush)ink!).Color, colors[2]);
            }
        }
    }
}
