using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Server;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The built-in player in a window, on the real libmpv with the processor alone and no sound device. Skipped until
/// scripts/Get-Libmpv.ps1 has fetched the DLL. The film is the 40 s one Core's tests use.
/// </summary>
public sealed class PlayerViewTests : IDisposable
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Folder(), "..", ".."));
    internal static readonly string Film = Path.Combine(Root, "tests", "ReelCabin.Core.Tests", "Fixtures", "Media", "player.mkv");

    private readonly BuiltInPlayers _players =
        Players(new Dictionary<string, string>(StringComparer.Ordinal) { ["hwdec"] = "no", ["ao"] = "null" });

    private readonly PlayerView _view = new();
    private readonly Window _window;
    private readonly SharingWorld.FakeSleepBlocker _screen = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rc-player-" + Guid.NewGuid().ToString("N"));
    private readonly PlayerModel _model;
    private readonly FakePlayback _playback = new();
    private readonly FilmHost _host;
    private bool _covered;

    public PlayerViewTests()
    {
        _window = new Window { Width = 640, Height = 360, Content = _view };
        _model = new PlayerModel(new PlayerParts(
            new SettingsStore(Path.Combine(_folder, "settings.json")), _playback, new ActivityHub(TimeProvider.System), TimeProvider.System)
        {
            Previews = _players.Previews,
        });
        _host = new FilmHost(_players, _model, _window, _view, new FilmShell(covers => _covered = covers, () => { }, () => { }, _ => { }), _screen);
    }

    public void Dispose()
    {
        _window.Close();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task ShowsTheFilm_KeepsTheScreenOn_AndLeavesOnEscape()
    {
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State is { Open: true, Playing: true });
        Assert.True(_covered);
        Assert.True(_screen.Held);
        Frames.Save(_window, "bare-player");

        _window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        await Ui.WaitUntil(() => !_screen.Held);
        Assert.False(player.State.Playing);

        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(_covered);
        Assert.Null(_view.Picture);
        await Ui.WaitUntil(() => _players.Current is null);
        await player.DisposeAsync();
        await Ui.WaitForFramesUntil(() => !IsLit());
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(40)]
    [InlineData(120)]
    public async Task ClosingWhileAFilmOpens_EndsIt(int afterMs)
    {
        Open();
        var player = Play();
        await Task.Delay(afterMs, TestContext.Current.CancellationToken);
        Ui.Flush();
        var isShown = _covered;
        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        if (!isShown) player.Close(); // Escape came before there was anything to close

        await Ui.WaitUntil(() => _players.Current is null && !_covered);
        await player.DisposeAsync();
        Ui.Flush();
        Assert.Null(_view.Picture);
        Assert.False(_screen.Held);
    }

    [AvaloniaFact]
    public async Task InTheMiniPlayer_TheFilmPlaysOn_AndComesBack()
    {
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State is { Open: true, Playing: true });
        var picture = _view.Picture;

        _window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        var mini = _host.Mini!;
        Assert.False(_covered);
        Assert.Null(_view.Picture);
        Assert.Same(picture, mini.Picture);
        Assert.True(player.State.Playing);
        _window.Hide(); // to the tray: the film has a window of its own
        Ui.Flush();
        Assert.True(player.State.Playing);
        _window.Show();
        Ui.Flush();

        mini.Focus(); // as Windows does with a click on it
        mini.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert.True(_covered);
        Assert.Same(picture, _view.Picture);
        Assert.False(mini.IsVisible);
        Assert.Null(_host.Mini);
        Assert.True(player.State.Playing);

        _window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        _host.Mini!.Close();
        await Ui.WaitUntil(() => _players.Current is null);
        Assert.False(_covered);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AFilmFromTheLibrary_LeavesTheMiniPlayer_AndTheNextOneOfThePlayerStays()
    {
        Open();
        var first = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && first.State is { Open: true });
        _window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert.NotNull(_host.Mini);

        await first.DisposeAsync();
        var second = Play();
        await Ui.WaitForFramesUntil(() => second.State.Open);
        Assert.Null(_host.Mini);
        Assert.True(_covered);

        _window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        var mini = _host.Mini;
        var starts = new TaskCompletionSource();
        _playback.PlayGate = starts.Task;
        _model.PlayEpisode(new FilmEpisode(9, "Season 1", 2, "S1 E2", "The next one", false)); // asked for in the player itself
        await second.DisposeAsync();
        var third = Play();
        await Ui.WaitForFramesUntil(() => third.State.Open);
        starts.SetResult();
        Assert.Same(mini, _host.Mini);
        Assert.NotNull(mini!.Picture);
        Assert.False(_covered);
        mini.Close();
        await third.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheNextFilm_TakesTheWindow_WithoutShowingWhatIsUnderIt()
    {
        Open();
        var first = Play();
        await Ui.WaitForFramesUntil(IsLit);
        await first.DisposeAsync();
        var second = Play();
        await second.DisposeAsync(); // while it opens
        var third = Play();

        var uncovered = false;
        await Ui.WaitForFramesUntil(() =>
        {
            uncovered |= !_covered;
            return IsLit() && third.State.Open;
        });
        Assert.False(uncovered);
        await Task.Delay(600, TestContext.Current.CancellationToken); // the earlier ones have left by now
        Ui.Flush();
        Assert.True(_covered);
        Assert.NotNull(_view.Picture);
        await third.DisposeAsync();
        await Ui.WaitUntil(() => !_covered);
    }

    [AvaloniaFact]
    public async Task ANextFilmThatIsSlowToStart_KeepsFullScreen()
    {
        Open();
        var first = Play();
        await Ui.WaitUntil(() => first.State.Open);
        _window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.None);
        var starts = new TaskCompletionSource();
        _playback.PlayGate = starts.Task;
        _model.PlayEpisode(new FilmEpisode(9, "Season 1", 2, "S1 E2", "The next one", false));
        await first.DisposeAsync();
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Ui.Flush();
        Assert.True(_covered);
        Assert.Equal(WindowState.FullScreen, _window.WindowState);

        starts.SetResult(); // and it couldn't start after all
        await Ui.WaitUntil(() => !_covered);
        Assert.Equal(WindowState.Normal, _window.WindowState);
    }

    [AvaloniaFact]
    public async Task ThePictureUnderThePointer_ShowsOverTheSeekBar_AndGoesWithTheFilm()
    {
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State.Open);
        PointAt(0.5);
        Assert.True(_view.Preview.IsVisible); // the time doesn't wait for the picture
        await Ui.WaitForFramesUntil(() => _view.PreviewFrame.IsVisible);
        Assert.Equal("0:20 · Chapter 2", _view.PreviewText.Text);
        Assert.Equal(208 * 9 / 16.0, _view.PreviewFrame.Bounds.Height, 1.0);
        Frames.Save(_window, "player-preview-real");

        // Kept, so it is there at once. A place without one keeps the last picture for a moment.
        PointAt(0.75);
        Assert.True(_view.PreviewFrame.IsVisible);
        await Ui.WaitForFramesUntil(() => _view.PreviewText.Text!.StartsWith("0:30", StringComparison.Ordinal) && _view.PreviewFrame.IsVisible);
        PointAt(0.5);
        Assert.True(_view.PreviewFrame.IsVisible);

        _window.MouseMove(new Point(300, 100), RawInputModifiers.None);
        Assert.False(_view.Preview.IsVisible);
        PointAt(0.5);
        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(_view.Preview.IsVisible);
        Assert.Null(_view.PreviewPicture.Source);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ALowPlayer_ShowsTheTimeWithoutAPicture()
    {
        _window.Height = 290;
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State.Open);
        PointAt(0.5);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Ui.Flush();
        Assert.True(_view.Preview.IsVisible);
        Assert.False(_view.PreviewFrame.IsVisible);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task InTheTray_TheFilmWaits()
    {
        Open();
        var player = Play();
        await Ui.WaitUntil(() => _model.IsOpen && player.State.Playing);
        _window.Hide();
        await Ui.WaitUntil(() => !player.State.Playing);
        Assert.True(_covered);

        _window.Show();
        _window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Ui.WaitUntil(() => _players.Current is null);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_EndsTheFilm()
    {
        Open();
        var player = Play();
        await Ui.WaitUntil(() => player.State.Open);
        _window.Close();
        await Ui.WaitUntil(() => _players.Current is null);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task FullScreen_EndsWithTheFilm_AndTheControlsHideWhileItPlays()
    {
        Open();
        _window.WindowState = WindowState.Maximized;
        var player = Play();
        await Ui.WaitUntil(() => player.State.Open);
        _window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.None);
        Assert.Equal(WindowState.FullScreen, _window.WindowState);

        var controls = _view.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "Overlay");
        Assert.True(controls.IsVisible);
        await Ui.WaitUntil(() => !controls.IsVisible);
        _window.MouseMove(new Point(100, 100), RawInputModifiers.None);
        Assert.True(controls.IsVisible);

        await player.DisposeAsync();
        await Ui.WaitUntil(() => !_covered);
        Assert.Equal(WindowState.Maximized, _window.WindowState);
    }

    /// <summary>Players on the DLL kept in artifacts, with some of libmpv's options changed.</summary>
    internal static BuiltInPlayers Players(IReadOnlyDictionary<string, string> overrides) => new(Path.Combine(Root, "artifacts"), overrides: overrides);

    private static string Folder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    private void Open()
    {
        Assert.SkipUnless(_players.IsAvailable, "scripts/Get-Libmpv.ps1 hasn't fetched libmpv.");
        _window.Show();
        Ui.Flush();
    }

    private void PointAt(double at)
    {
        _window.MouseMove(_view.Seek.TranslatePoint(new Point(_view.Seek.XOf(at), _view.Seek.Bounds.Height / 2), _window)!.Value, RawInputModifiers.None);
        Ui.Flush();
    }

    // As PlaybackService does: a player that closed is disposed on another thread.
    private BuiltInPlayer Play()
    {
        var player = _players.Create(new PlaybackTracks());
        player.Event += e =>
        {
            if (e is PlaybackEvent.Closed) _ = Task.Run(async () => await player.DisposeAsync());
        };
        _ = player.StartAsync(Film, null, TestContext.Current.CancellationToken);
        return player;
    }

    // The row in the middle of the window shows something else than black.
    private bool IsLit()
    {
        using var frame = Assert.IsAssignableFrom<Bitmap>(_window.CaptureRenderedFrame());
        var pixels = new int[frame.PixelSize.Width];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        frame.CopyPixels(new PixelRect(0, frame.PixelSize.Height / 2, pixels.Length, 1), pinned.AddrOfPinnedObject(), pixels.Length * 4, pixels.Length * 4);
        pinned.Free();
        return pixels.Any(pixel => (pixel & 0xffffff) != 0);
    }
}
