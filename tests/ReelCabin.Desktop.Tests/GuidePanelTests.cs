using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public sealed class GuidePanelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-guide-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly SettingsStore _store;

    public GuidePanelTests()
    {
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _store.Update(s => s with { TmdbKey = "abc" });
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private (Window Window, GuideViewModel Guide) Shown(double width = 780, double height = 590)
    {
        var keys = new SettingsViewModel(_store, new PlayerDetector(_ => false, () => [], _hub), _hub,
            browsePlayer: () => Task.FromResult<string?>(null), openUrl: _ => { });
        var guide = new GuideViewModel(_store, keys, _hub);
        var window = new Window { Width = width, Height = height, Content = new GuidePanel { DataContext = guide } };
        window.Show();
        Ui.Flush();
        return (window, guide);
    }

    private static List<string> Texts(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    private static void Click(Button button)
    {
        button.Command?.Execute(button.CommandParameter);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Flush();
    }

    private static ScrollViewer Body(Window window) =>
        window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "GuideBody");

    [AvaloniaFact]
    public void PressingAnEntry_ShowsItsPage()
    {
        var (window, _) = Shown();
        var entry = window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.DataContext is GuideEntry { Page: GuidePage.Collections } && b.Classes.Contains("topic"));

        Click(entry);

        Assert.Contains("Right-click a title, or a selection, and choose Add to collection.", Texts(window));
        Assert.Contains("selected", entry.Classes);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ThePlayersPage_ComparesEveryPlayer_WithItsIcon()
    {
        var (window, guide) = Shown();
        guide.ShowCommand.Execute(GuidePage.Players);
        Ui.Flush();

        var table = Body(window).GetVisualDescendants().OfType<GuideTableView>().Single(t => t.Table is not null);
        var texts = Texts(table);
        foreach (var player in new[] { "MPC-HC, MPC-BE", "mpv, mpv.net", "VLC", "PotPlayer", "Kodi", "Media Player", "Movies & TV", "Other program" })
            Assert.Contains(player, texts);
        Assert.Equal(["Player", "Position saved", "Opened yourself", "Joined library", "Watch together"], texts.Take(5));
        // No player is installed here, so each row but Other program shows its drawn icon.
        Assert.Equal(7, table.GetVisualDescendants().OfType<Image>().Count(i => i.Source is not null));

        await guide.PlayersLookup; // the Players page looks for players in the background
        window.Close();
    }

    [AvaloniaFact]
    public async Task ATile_OnTheOverview_OpensItsPage()
    {
        var (window, guide) = Shown();
        var tile = window.GetVisualDescendants().OfType<Button>().First(b => b.DataContext is GuideTile { Page: GuidePage.Folders });

        Click(tile);

        Assert.Equal(GuidePage.Folders, guide.Current.Page);
        await guide.PlayersLookup;
        window.Close();
    }

    [AvaloniaFact]
    public void TheRatingPages_ShowTheirTableAndTheGraphSample()
    {
        var (window, guide) = Shown();

        guide.ShowCommand.Execute(GuidePage.Ratings);
        Ui.Flush();
        var table = Body(window).GetVisualDescendants().OfType<GuideTableView>().Single(t => t.Table is not null);
        Assert.Equal(["Not showing", "Fix"], Texts(table).Take(2));
        Assert.Contains("IMDb ratings", Texts(table));

        guide.ShowCommand.Execute(GuidePage.EpisodeRatings);
        Ui.Flush();
        var picture = Body(window).GetVisualDescendants().OfType<GuidePictureView>().Single(p => p.Picture is not null);
        Assert.Equal(6, picture.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text?.StartsWith('E') == true));
        window.Close();
    }

    [AvaloniaFact]
    public void TheFolderButtons_ShowTheRowsIconBesideRemove()
    {
        var (window, guide) = Shown();
        guide.ShowCommand.Execute(GuidePage.Folders);
        Ui.Flush();

        var table = Body(window).GetVisualDescendants().OfType<GuideTableView>().Single(t => t.Table is not null);
        var icon = Assert.Single(table.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
        Assert.Same(Application.Current!.FindResource("IconRemoveFromLibrary"), icon.Data);
        window.Close();
    }

    [AvaloniaFact]
    public async Task EveryPage_Shows_AndFitsTheWidth()
    {
        var (window, guide) = Shown();

        foreach (var page in Enum.GetValues<GuidePage>())
        {
            guide.ShowCommand.Execute(page);
            Ui.Flush();
            window.UpdateLayout();

            var body = Body(window);
            Assert.True(body.Extent.Height > 100, $"{page} shows nothing");
            Assert.True(body.Extent.Width <= body.Viewport.Width + 1, $"{page} is wider than the guide");
        }

        await guide.PlayersLookup; // the Players page looks for players in the background
        window.Close();
    }

    [AvaloniaFact]
    public async Task EveryPage_TextCanBeSelected_ExceptLinksAndListMarkers()
    {
        var (window, guide) = Shown();

        foreach (var page in Enum.GetValues<GuidePage>())
        {
            guide.ShowCommand.Execute(page);
            Ui.Flush();

            var plain = Body(window).GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t is not SelectableTextBlock && t.IsEffectivelyVisible && (t.Text?.Length ?? 0) > 2)
                .Where(t => t.FindAncestorOfType<Button>() is null && t.FindAncestorOfType<TextBox>() is null && t.FindAncestorOfType<SharingDiagram>() is null
                            && t.FindAncestorOfType<GuidePictureView>() is null)
                .Select(t => t.Text);
            Assert.True(!plain.Any(), $"{page}: {string.Join(" | ", plain)}");
        }

        await guide.PlayersLookup; // the Players page looks for players in the background
        window.Close();
    }

    [AvaloniaFact]
    public void AnotherPage_StartsAtItsTop()
    {
        var (window, guide) = Shown(height: 400);
        guide.ShowCommand.Execute(GuidePage.Browse);
        Ui.Flush();
        Body(window).Offset = new Vector(0, 200);
        Assert.True(Body(window).Offset.Y > 0);

        guide.ShowCommand.Execute(GuidePage.FixMatch);
        Ui.Flush();

        Assert.Equal(0, Body(window).Offset.Y);
        window.Close();
    }

    [AvaloniaFact]
    public void HowSharingWorks_NamesThePort_InThePictureAndTheAdvice()
    {
        var (window, guide) = Shown();

        guide.OpenSharing(50123);
        Ui.Flush();
        var texts = Texts(window);

        Assert.Contains("TCP port 50123 forwarded", texts);
        Assert.Contains(texts, t => t.StartsWith("Forward TCP port 50123 only", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains("47880", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void TheWindow_OpensAtTheGuideSize_OrSmallerInASmallApp()
    {
        var app = new Window { Width = 1600, Height = 1000 };
        app.Show();
        var small = new Window { Width = 600, Height = 500 };
        small.Show();

        var guide = new GuideWindow();
        guide.FitInto(app);
        var squeezed = new GuideWindow();
        squeezed.FitInto(small);

        Assert.Equal((780d, 590d), (guide.Width, guide.Height));
        Assert.Equal((560d, 460d), (squeezed.Width, squeezed.Height));
        app.Close();
        small.Close();
    }

    [AvaloniaFact]
    public void OpeningALowerTopicByShortcut_ScrollsItsSidebarRowIntoView()
    {
        var (window, guide) = Shown(width: 780, height: 590);

        guide.ShowCommand.Execute(GuidePage.SharingSafety);
        Ui.Flush();

        var contents = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "GuideContents");
        var selected = contents.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("selected"));
        var top = selected.TranslatePoint(default, contents)!.Value.Y;
        var bottom = top + selected.Bounds.Height;
        Assert.True(top >= 0 && bottom <= contents.Viewport.Height + 1,
            $"Selected topic is outside sidebar viewport: [{top:0.0}, {bottom:0.0}] vs {contents.Viewport.Height:0.0}");
        window.Close();
    }
}
