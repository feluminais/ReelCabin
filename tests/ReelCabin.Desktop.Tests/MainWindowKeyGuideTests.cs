using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public partial class MainWindowViewModelTests
{
    private readonly string _guidePath = Path.Combine(Path.GetTempPath(), $"reelcabin-guide-{Guid.NewGuid():N}.json");

    private (MainWindowViewModel Shell, SettingsStore Store) WithGuide(Func<AppSettings, AppSettings>? saved = null)
    {
        var store = new SettingsStore(_guidePath);
        if (saved is not null) store.Update(saved);
        var settings = new SettingsViewModel(store, new ReelCabin.Core.Players.PlayerDetector(_ => false, () => [], _hub),
            _hub, () => Task.FromResult<string?>(null), _ => { });
        var shell = new MainWindowViewModel(_library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub,
            new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
            settings, Posters.None(), new Titles(_library, _hub).Services(), guide: new GuideViewModel(store, settings, _hub));
        return (shell, store);
    }

    private static MainWindow Shown(MainWindowViewModel shell, double width = 1200, double height = 760)
    {
        var window = new MainWindow { DataContext = shell, Width = width, Height = height };
        window.Show();
        Flush();
        window.UpdateLayout();
        return window;
    }

    private static T Named<T>(Window window, string name)
        where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Rect AreaOf(Control control, Window window) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static List<Button> PageEntries(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is NavItem && b.Classes.Contains("nav")).ToList();

    private static GuideWindow? GuideOf(Window window) =>
        window.OwnedWindows.OfType<GuideWindow>().SingleOrDefault(guide => guide.IsVisible);

    private static Visual? Focused(Window window) => window.FocusManager?.GetFocusedElement() as Visual;

    private static void Press(Button button)
    {
        button.Command?.Execute(button.CommandParameter);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Flush();
    }

    [AvaloniaFact]
    public void KeyGuide_WithNoKey_OpensAsItsOwnResizableWindow_WithoutTakingTheFocus()
    {
        var window = Shown(WithGuide().Shell);

        var guide = GuideOf(window)!;

        Assert.Equal(WindowStartupLocation.CenterOwner, guide.WindowStartupLocation);
        Assert.True(guide.CanResize);
        Assert.False(guide.ShowActivated);
        Assert.True(guide.Width < window.Width && guide.Height < window.Height);
        window.Close();
    }

    [AvaloniaFact]
    public void KeyGuide_StaysOpenWhileThePageChanges()
    {
        var shell = WithGuide().Shell;
        var window = Shown(shell);

        Press(PageEntries(window)[1]);

        Assert.Equal(MainWindowViewModel.MoviesPage, shell.NavItems.Single(i => i.IsSelected).Key);
        Assert.NotNull(GuideOf(window));
        window.Close();
    }

    [AvaloniaFact]
    public void GuideButton_SitsAtTheBottomOfTheSidebar()
    {
        var window = Shown(WithGuide(s => s with { TmdbKey = "abc", OmdbKey = "def" }).Shell);
        var button = Named<Button>(window, "GuideButton");
        var area = AreaOf(button, window);
        var entry = AreaOf(PageEntries(window)[0], window);
        var strip = AreaOf(Named<Button>(window, "StatusStrip"), window);

        Assert.True(button.IsEffectivelyVisible);
        Assert.Null(GuideOf(window));
        Assert.Equal(entry.X, area.X, 1.0);
        Assert.Equal(entry.Width, area.Width, 1.0);
        Assert.InRange(strip.Y - area.Bottom, 0, 16);
        window.Close();
    }

    [AvaloniaFact]
    public void GuideButton_IsQuieterThanThePageEntries()
    {
        var window = Shown(WithGuide(s => s with { TmdbKey = "abc" }).Shell);
        var button = Named<Button>(window, "GuideButton");
        var entry = PageEntries(window)[1]; // not the selected one
        var frame = button.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        static TextBlock LabelOf(Button b) => b.GetVisualDescendants().OfType<TextBlock>().Single();

        Assert.Equal(default, frame.BorderThickness);
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)frame.Background!).Color);
        Assert.True(LabelOf(button).FontSize < LabelOf(entry).FontSize);
        Assert.True(button.Opacity < entry.Opacity);
        window.Close();
    }

    [AvaloniaFact]
    public void GuideButton_OpensOneGuide_AndEscapeClosesIt()
    {
        var window = Shown(WithGuide(s => s with { OmdbKey = "def" }).Shell);
        var button = Named<Button>(window, "GuideButton");
        button.Focus();

        Press(button);
        var guide = GuideOf(window)!;
        Press(button);
        Assert.Same(guide, GuideOf(window));
        Assert.True(button.IsEffectivelyVisible);
        Assert.IsType<Button>(Focused(guide));

        guide.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();

        Assert.Null(GuideOf(window));
        Assert.Same(button, Focused(window));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Escape_ClosesTheGuide_WithTheWindowOrItsTextFocused(bool onText)
    {
        var window = Shown(WithGuide(s => s with { OmdbKey = "def" }).Shell);
        Press(Named<Button>(window, "GuideButton"));
        var guide = GuideOf(window)!;
        guide.UpdateLayout();

        if (onText) guide.GetVisualDescendants().OfType<SelectableTextBlock>().First(t => t.IsEffectivelyVisible).Focus();
        else guide.Focus();
        guide.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();

        Assert.Null(GuideOf(window));
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_InTheApp_ClosesAPinnedGuide_ButNotOneThatIsNot_OrBeforeThePageBack()
    {
        var shell = WithGuide().Shell;
        var window = Shown(shell);
        Assert.NotNull(GuideOf(window)); // opened at the start, without the focus

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.NotNull(GuideOf(window));

        shell.Guide!.IsPinned = true;
        shell.OpenBrowse(new BrowseTarget("Drama", [new TitleFilter(Genre: "Drama")]));
        Ui.Arrive(shell);
        Flush();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.IsNotType<BrowseViewModel>(shell.CurrentPage);
        Assert.NotNull(GuideOf(window));

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Flush();
        Assert.Null(GuideOf(window));
        window.Close();
    }

    [AvaloniaFact]
    public void GuidePin_IsOffAtFirst_AndEachClickTurnsItOnOrOff_ForTheGuideOpenedNext_Too()
    {
        var shell = WithGuide().Shell;
        var window = Shown(shell);
        var guide = GuideOf(window)!;
        Assert.False(PinOf(guide).IsChecked);
        Assert.Equal("Always on top of ReelCabin", ToolTip.GetTip(PinOf(guide)));

        ClickPin(guide);
        Assert.True(shell.Guide!.IsPinned);

        guide.Close();
        Flush();
        shell.Guide.OpenCommand.Execute(null);
        Flush();
        var again = GuideOf(window)!;
        Assert.NotSame(guide, again);
        Assert.True(PinOf(again).IsChecked);

        ClickPin(again);
        Assert.False(shell.Guide.IsPinned);
        window.Close();
    }

    private static ToggleButton PinOf(GuideWindow guide) =>
        guide.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Name == "GuidePin");

    private static void ClickPin(GuideWindow guide)
    {
        var pin = PinOf(guide);
        var middle = pin.TranslatePoint(new Point(pin.Bounds.Width / 2, pin.Bounds.Height / 2), guide)!.Value;
        guide.MouseDown(middle, MouseButton.Left);
        guide.MouseUp(middle, MouseButton.Left);
        Flush();
    }

    [AvaloniaTheory]
    [InlineData("GuideCloseButton", false)]
    [InlineData("GuideMute", true)]
    [InlineData(null, false)] // the window's own close button, or Alt+F4
    public void KeyGuide_Dismissed_StaysClosed_AndTheStatusBarSaysWhy(string? name, bool forGood)
    {
        var (shell, store) = WithGuide();
        var window = Shown(shell);
        var guide = GuideOf(window)!;

        if (name is null) guide.Close();
        else Press(Named<Button>(guide, name));
        Flush();
        window.Hide();
        window.Show();
        Flush();

        Assert.Null(GuideOf(window));
        Assert.False(shell.Guide!.IsOpen);
        Assert.True(Named<Button>(window, "KeyProblemButton").IsEffectivelyVisible);
        Assert.Equal(forGood, store.Load().KeyReminderOff);
        window.Close();
    }

    [AvaloniaFact]
    public void HidingTheApp_AndShowingItAgain_BringsTheGuideBackOnce()
    {
        var shell = WithGuide().Shell;
        var window = Shown(shell);

        window.Hide();
        Flush();
        window.Show();
        Flush();

        Assert.NotNull(GuideOf(window));
        Assert.Single(window.OwnedWindows.OfType<GuideWindow>());
        window.Close();
        Flush();
        Assert.True(shell.Guide!.IsOpen); // the app closing is not the guide being dismissed
    }

    [AvaloniaFact]
    public async Task Home_AddKey_OpensTheGuide_AndStaysOnHome()
    {
        var shell = WithGuide(s => s with { KeyReminderOff = true }).Shell;
        var home = Assert.IsType<HomeViewModel>(shell.CurrentPage);
        var window = Shown(shell);
        _library.RaiseChanged();
        await Ui.WaitUntil(() => home.ShowKeyPrompt, Within);

        home.AddKeyCommand.Execute(null);
        Flush();

        Assert.NotNull(GuideOf(window));
        Assert.Same(home, shell.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AQuestionAskedFromTheGuide_OpensOverIt()
    {
        var window = Shown(WithGuide(s => s with { TmdbKey = "abc" }).Shell);
        Press(Named<Button>(window, "GuideButton"));
        var guide = GuideOf(window)!;
        var dialogs = new Dialogs { Owner = window };

        var answer = dialogs.ConfirmAsync("Fetch IMDb ratings for your library?", "Fetch ratings");
        Flush();

        Assert.Single(guide.OwnedWindows).Close(false);
        Assert.False(await answer);
        window.Close();
    }

    [AvaloniaFact]
    public void SmallestWindow_TheGuideFitsInside_WithItsFooterInView()
    {
        var window = Shown(WithGuide().Shell, 720, 480);

        var guide = GuideOf(window)!;
        guide.UpdateLayout();
        var footer = AreaOf(Named<Button>(guide, "GuideCloseButton"), guide);

        Assert.True(guide.ClientSize.Width <= 720 && guide.ClientSize.Height <= 480, $"the guide is {guide.ClientSize}");
        Assert.True(new Rect(guide.ClientSize).Contains(footer), $"the footer at {footer} is outside {guide.ClientSize}");
        Assert.True(Named<ScrollViewer>(guide, "GuideBody").Viewport.Height >= 150);
        window.Close();
    }

    [AvaloniaFact]
    public void WithoutAGuide_ThereIsNoWindowAndNoButton()
    {
        var window = Shown(Create());

        Assert.Null(GuideOf(window));
        Assert.False(Named<Button>(window, "GuideButton").IsEffectivelyVisible);
        window.Close();
    }
}
