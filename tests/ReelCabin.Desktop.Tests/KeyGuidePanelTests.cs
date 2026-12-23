using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public sealed class KeyGuidePanelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-guide-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly List<string> _opened = [];
    private readonly SettingsStore _store;

    public KeyGuidePanelTests() => _store = new SettingsStore(Path.Combine(_dir, "settings.json"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private (Window Window, GuideViewModel Guide) Shown()
    {
        var keys = new SettingsViewModel(_store, new PlayerDetector(_ => false, () => [], _hub), _hub,
            browsePlayer: () => Task.FromResult<string?>(null), openUrl: _opened.Add);
        var guide = new GuideViewModel(_store, keys, _hub);
        var window = new Window { Width = 800, Height = 600, Content = new GuidePanel { DataContext = guide } };
        window.Show();
        Ui.Flush();
        return (window, guide);
    }

    private static T Find<T>(Window window, string name)
        where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Button button)
    {
        button.Command?.Execute(button.CommandParameter);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Ui.Flush();
    }

    [AvaloniaTheory]
    [InlineData("GuideTmdbKeyBox", "GuideTmdbSave")]
    [InlineData("GuideOmdbKeyBox", "GuideOmdbSave")]
    public void SaveButton_SavesThatKey_AndTheFooterSaysDone(string box, string save)
    {
        var (window, guide) = Shown();
        var footer = Find<Button>(window, "GuideCloseButton");
        Assert.Equal("Skip for now", footer.Content);

        Find<TextBox>(window, box).Text = " abc ";
        Click(Find<Button>(window, save));

        Assert.True(_store.Load() is { TmdbKey: "abc" } or { OmdbKey: "abc" });
        Assert.Equal("Done", footer.Content);
        Assert.True(guide.IsOpen);
        window.Close();
    }

    [AvaloniaFact]
    public void StartWithoutAKey_TurnsWikidataOn_AndTheGuideSaysSo()
    {
        var (window, guide) = Shown();
        Assert.False(_store.Load().Wikidata); // nothing is sent before it is chosen
        var part = Find<StackPanel>(window, "NoKeyPart");
        part.BringIntoView();
        Ui.Flush();
        Frames.Save(window, "guide-no-key");

        Click(Find<Button>(window, "StartWithoutKeyButton"));

        Assert.True(_store.Load().Wikidata);
        Assert.True(guide.IsOpen);
        Assert.False(guide.CanMute);
        Assert.Equal("Done", Find<Button>(window, "GuideCloseButton").Content);
        Assert.False(Find<Button>(window, "StartWithoutKeyButton").IsEffectivelyVisible);
        Frames.Save(window, "guide-no-key-on");
        Assert.Empty(Overflow.In(part));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("GuideTmdbKeyBox")]
    [InlineData("GuideOmdbKeyBox")]
    public void Enter_InAKeyBox_Saves_AndLeavesTheGuideOpen(string box)
    {
        var (window, guide) = Shown();
        var field = Find<TextBox>(window, box);
        field.Focus();
        field.Text = "abc";

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Ui.Flush();

        Assert.True(_store.Load() is { TmdbKey: "abc" } or { OmdbKey: "abc" });
        Assert.True(guide.IsOpen);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("TmdbSignUpLink", SettingsViewModel.TmdbSignUpUrl)]
    [InlineData("TmdbApiLink", SettingsViewModel.HelpUrl)]
    [InlineData("OmdbKeyLink", SettingsViewModel.OmdbHelpUrl)]
    public void Link_OpensItsPage(string link, string url)
    {
        var (window, _) = Shown();

        Click(Find<Button>(window, link));

        Assert.Equal([url], _opened);
        window.Close();
    }

    [AvaloniaFact]
    public void TheTable_StartsWithRatings_ForBothKeysAndThePack()
    {
        var (window, _) = Shown();

        var row = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Ratings" && t.Parent is Grid);
        Assert.Equal(1, Grid.GetRow(row));
        var cells = ((Grid)row.Parent!).Children.OfType<TextBlock>().Where(t => Grid.GetRow(t) == 1)
            .OrderBy(Grid.GetColumn).Select(t => t.Text);
        Assert.Equal(["Ratings", "TMDB", "IMDb", "IMDb", "No"], cells);
        window.Close();
    }

    [AvaloniaFact]
    public void PressOnEmptySpace_TakesTheCaretOutOfAKeyBox()
    {
        var (window, _) = Shown();
        var field = Find<TextBox>(window, "GuideTmdbKeyBox");
        field.Focus();

        var empty = new Point(300, 4); // above the page's title
        window.MouseDown(empty, MouseButton.Left);
        window.MouseUp(empty, MouseButton.Left);
        Ui.Flush();

        Assert.False(field.IsFocused);
        Assert.NotNull(window.FocusManager?.GetFocusedElement()); // Escape still has somewhere to start from
        window.Close();
    }
}
