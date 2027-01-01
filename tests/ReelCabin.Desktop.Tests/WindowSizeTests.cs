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

public class WindowSizeTests : IDisposable
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"reelcabin-window-{Guid.NewGuid():N}.json");
    private readonly SettingsStore _store;

    public WindowSizeTests() => _store = new SettingsStore(_settingsPath);

    public void Dispose() => File.Delete(_settingsPath);

    [AvaloniaTheory]
    [InlineData(100, 100)]
    [InlineData(90, 75)]
    [InlineData(115, 120)]
    [InlineData(130, 100)]
    [InlineData(150, 100)]
    [InlineData(150, 135)]
    public async Task Fit_ShowsFiveTitlesARow_OnHomeAndMovies_AndBothHomeRowsWhole(int uiSize, int posterSize)
    {
        _library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Movies"));
        for (var i = 1; i <= 8; i++)
        {
            _library.Continue.Add(FakeLibrary.Resume(i, $"Film {i}"));
            _library.Recent.Add(FakeLibrary.Card(i, $"Film {i}"));
            _library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i}"));
        }

        var settings = new AppSettings { UiSizePercent = uiSize, PosterSizePercent = posterSize };
        var size = WindowSize.Fit(settings, Size.Infinity);
        var shell = Shell();
        var home = Assert.IsType<HomeViewModel>(shell.CurrentPage);
        _library.RaiseChanged();
        await Ui.WaitUntil(() => home.IsLoaded);
        var window = new MainWindow { DataContext = shell, Width = size.Width, Height = size.Height };
        UiSizes.For(settings, size.Width).Apply(window.Resources, 1);
        window.Show();
        Ui.Flush();
        try
        {
            var views = window.GetVisualDescendants().OfType<ScrollViewer>().ToList();
            foreach (var name in new[] { "ContinueRow", "RecentRow" })
            {
                var row = views.Single(v => v.Name == name);
                var fifth = row.GetVisualDescendants().OfType<PosterCard>().ElementAt(4);
                var right = fifth.TranslatePoint(new Point(fifth.Bounds.Width, 0), row)!.Value.X;
                Assert.InRange(row.Bounds.Width - right, 0, 4);
            }

            var page = views.Single(v => v.Name == "Page");
            Assert.InRange(page.Viewport.Height - ((Control)page.Content!).DesiredSize.Height, 0, 6);

            shell.NavigateCommand.Execute(MainWindowViewModel.MoviesPage);
            Ui.Arrive(shell);
            var movies = Assert.IsType<TitleGridViewModel>(shell.CurrentPage);
            await Ui.WaitUntil(() => movies.IsLoaded);
            Ui.Flush();
            var tiles = window.GetVisualDescendants().OfType<ItemsRepeater>().Single(r => r.Name == "Cards").Children;
            Assert.Equal(5, tiles.Count(t => t.Bounds.Top == 0 && t.Bounds.Left >= 0));
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Fit_WithLessRoom_ShowsFewerWholeTitles()
    {
        var full = WindowSize.Fit(new AppSettings(), Size.Infinity);

        var fitted = WindowSize.Fit(new AppSettings(), new Size(full.Width - 1, 672));

        Assert.Equal(new Size(full.Width - 176 - 16, 672), fitted);
    }

    [Theory]
    [InlineData(1920, 1032, 1376, 776)]
    [InlineData(1280, 690, 920, 520)]
    [InlineData(3440, 1400, 1868, 1052)]
    [InlineData(1080, 1872, 812, 456)]
    public void AFilmsWindow_TakesThreeQuartersOfItsScreen(double width, double height, double wide, double high) =>
        Assert.Equal(new Size(wide, high), WindowSize.FitFilm(new Size(width, height)));

    [AvaloniaFact]
    public void Unresized_IsNotSaved_SoTheNextStartFitsAgain()
    {
        var window = Open();
        window.Close();

        Assert.Null(_store.Load().Window);
    }

    [AvaloniaFact]
    public void Resized_OpensAtThatSize_WhateverTheUiSize()
    {
        var window = Open();
        window.Width = 900;
        window.Height = 600;
        Ui.Flush();
        window.Close();
        _store.Update(s => s with { UiSizePercent = 130 });

        var again = Open();

        Assert.Equal(new Size(900, 600), again.ClientSize);
        again.Close();
    }

    [AvaloniaFact]
    public void FullScreenOfAFilm_IsNotKept_AndTheWindowIsStillMaximizedNextTime()
    {
        var window = Open();
        window.WindowState = WindowState.Maximized;
        Ui.Flush();
        window.WindowState = WindowState.FullScreen;
        Ui.Flush();
        window.Close();
        Assert.Equal(new WindowSettings { Maximized = true }, _store.Load().Window);
    }

    [AvaloniaFact]
    public void Maximized_OpensMaximized_AndKeepsTheFittedSizeUnderneath()
    {
        var window = Open();
        window.WindowState = WindowState.Maximized;
        Ui.Flush();
        window.Close();
        Assert.Equal(new WindowSettings { Maximized = true }, _store.Load().Window);

        var again = Open();
        Assert.Equal(WindowState.Maximized, again.WindowState);
        again.WindowState = WindowState.Normal;
        Ui.Flush();
        again.Close();

        Assert.Equal(new WindowSettings(), _store.Load().Window);
    }

    private Window Open()
    {
        var window = new Window();
        _ = new WindowSize(window, _store);
        window.Show();
        Ui.Flush();
        return window;
    }

    private MainWindowViewModel Shell() =>
        new(_library, new StatusBarViewModel(_hub), new ActivityPanelViewModel(_hub), _hub,
            new FoldersViewModel(_library, new IdleFolderActions(), _hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true)),
            new SettingsViewModel(_store, new PlayerDetector(_ => false, () => [], _hub), _hub, () => Task.FromResult<string?>(null), _ => { }),
            Posters.Local([]), new Titles(_library, _hub, new FakePlayback()) { Posters = Posters.Local([]) }.Services());
}
