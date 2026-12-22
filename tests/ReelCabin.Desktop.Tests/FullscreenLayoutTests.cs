using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public sealed class FullscreenLayoutTests : IDisposable
{
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"reelcabin-fullscreen-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_settingsPath)) File.Delete(_settingsPath);
    }

    [AvaloniaFact]
    public void Settings_OnWideWindow_CentersUnit_AndDocksOutlineBesideColumn()
    {
        var hub = new ActivityHub();
        var store = new SettingsStore(_settingsPath);
        var vm = new SettingsViewModel(store, new PlayerDetector(_ => false, () => [], hub), hub, () => Task.FromResult<string?>(null), _ => { });
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1600, Height = 900, Content = view };
        UiSizes.For(new AppSettings(), 1920, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();

            var header = view.FindControl<Grid>("HeaderGrid")!;
            var sections = view.FindControl<StackPanel>("SectionsPanel")!;
            var outline = view.FindControl<Border>("OutlineRail")!;

            Assert.Contains("docked", outline.Classes);

            var headerLeft = header.TranslatePoint(default, window)!.Value.X;
            var sectionsLeft = sections.TranslatePoint(default, window)!.Value.X;
            var sectionsRight = sections.TranslatePoint(new Point(sections.Bounds.Width, 0), window)!.Value.X;
            var outlineLeft = outline.TranslatePoint(default, window)!.Value.X;
            var outlineRight = outline.TranslatePoint(new Point(outline.Bounds.Width, 0), window)!.Value.X;

            // Header and settings column share the same left edge and sit centered in the viewport.
            Assert.InRange(Math.Abs(headerLeft - sectionsLeft), 0, 2);
            Assert.True(headerLeft > 150, $"Expected centered settings column, got left={headerLeft}.");

            // Outline sits directly beside the settings column (not stranded at the far right edge).
            var gap = outlineLeft - sectionsRight;
            Assert.InRange(gap, 30, 60);
            Assert.True(window.Width - outlineRight > 150, $"Expected outline centered with column, got right margin={window.Width - outlineRight}.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Settings_WithTheOutlineAtTheEdge_KeepsTheHeadingOverTheColumn()
    {
        var hub = new ActivityHub();
        var store = new SettingsStore(_settingsPath);
        var vm = new SettingsViewModel(store, new PlayerDetector(_ => false, () => [], hub), hub, () => Task.FromResult<string?>(null), _ => { });
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Width = 1060, Height = 760, Content = view };
        UiSizes.For(new AppSettings(), 1280, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();

            Assert.DoesNotContain("docked", view.FindControl<Border>("OutlineRail")!.Classes);
            var headerLeft = view.FindControl<Grid>("HeaderGrid")!.TranslatePoint(default, window)!.Value.X;
            var sectionsLeft = view.FindControl<StackPanel>("SectionsPanel")!.TranslatePoint(default, window)!.Value.X;
            Assert.InRange(Math.Abs(headerLeft - sectionsLeft), 0, 2);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Sharing_OnWideWindow_UsesCenteredTwoColumnLayout()
    {
        await using var world = new SharingWorld();
        var page = SharingViewModelTests.Build(world);
        page.Opened();
        await Ui.WaitUntil(() => page.IsLoaded);

        var view = new SharingView { DataContext = page };
        var window = new Window { Width = 1600, Height = 900, Content = view };
        UiSizes.For(new AppSettings(), 1920, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();

            Assert.Contains("wide", view.Classes);

            var primary = view.FindControl<StackPanel>("PrimaryStack")!;
            var secondary = view.FindControl<Border>("SecondaryHost")!;
            var primaryTop = primary.TranslatePoint(default, window)!.Value.Y;
            var secondaryTop = secondary.TranslatePoint(default, window)!.Value.Y;
            var primaryRight = primary.TranslatePoint(new Point(primary.Bounds.Width, 0), window)!.Value.X;
            var secondaryLeft = secondary.TranslatePoint(default, window)!.Value.X;

            Assert.InRange(Math.Abs(primaryTop - secondaryTop), 0, 2);
            Assert.True(secondaryLeft > primaryRight, $"Expected secondary column ({secondaryLeft}) to the right of primary ({primaryRight}).");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Review_OnWideWindow_AlignsHeaderAndListCentered()
    {
        var library = new FakeLibrary();
        var hub = new ActivityHub();
        var vm = new ReviewViewModel(new Titles(library, hub).Services());
        var view = new ReviewView { DataContext = vm };
        var window = new Window { Width = 1600, Height = 900, Content = view };
        UiSizes.For(new AppSettings(), 1920, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();

            var title = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("pageTitle"));
            var list = view.FindControl<ItemsControl>("List")!;
            var titleLeft = title.TranslatePoint(default, window)!.Value.X;
            var listLeft = list.TranslatePoint(default, window)!.Value.X;

            Assert.True(titleLeft > 150, $"Expected centered review header, got left={titleLeft}.");
            Assert.InRange(Math.Abs(titleLeft - listLeft), 0, 2);
        }
        finally
        {
            window.Close();
        }
    }
}
