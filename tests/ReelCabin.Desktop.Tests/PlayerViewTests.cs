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
/// The built-in player in its window, on the real libmpv with the processor alone and no sound device. Skipped until
/// scripts/Get-Libmpv.ps1 has fetched the DLL. The film is the 40 s one Core's tests use.
/// </summary>
public sealed class PlayerViewTests : IDisposable
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Folder(), "..", ".."));
    internal static readonly string Film = Path.Combine(Root, "tests", "ReelCabin.Core.Tests", "Fixtures", "Media", "player.mkv");

    private readonly BuiltInPlayers _players =
        Players(new Dictionary<string, string>(StringComparer.Ordinal) { ["hwdec"] = "no", ["ao"] = "null" });

    private readonly Window _library = new() { Width = 800, Height = 600 };
    private readonly SettingsStore _settings;
    private readonly SharingWorld.FakeSleepBlocker _screen = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rc-player-" + Guid.NewGuid().ToString("N"));
    private readonly PlayerModel _model;
    private readonly FakePlayback _playback = new();
    private readonly FilmHost _host;
    private FilmFacts? _facts;

    public PlayerViewTests()
    {
        _settings = new SettingsStore(Path.Combine(_folder, "settings.json"));
        _settings.Update(s => s with { PlayerWindow = new WindowSettings { Width = 640, Height = 360 } });
        _model = new PlayerModel(new PlayerParts(
            _settings, _playback, new ActivityHub(TimeProvider.System), TimeProvider.System)
        {
            Previews = _players.Previews,
            Find = _ => _facts,
        });
        _host = new FilmHost(_players, _model, _library, _screen);
    }

    private FilmWindow Window => _host.Window!;

    private PlayerView View => Window.View;

    private bool IsShown => _host.Window is { IsVisible: true };

    public void Dispose()
    {
        _library.Close();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task ShowsTheFilm_KeepsTheScreenOn_AndLeavesOnEscape()
    {
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State is { Open: true, Playing: true });
        Assert.True(IsShown);
        Assert.True(_screen.Held);
        Frames.Save(Window, "bare-player");

        Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        await Ui.WaitUntil(() => !_screen.Held);
        Assert.False(player.State.Playing);

        Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(IsShown);
        Assert.Null(View.Picture);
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
        if (IsShown) Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        else player.Close(); // there is nothing to press Escape in

        await Ui.WaitUntil(() => _players.Current is null && !IsShown);
        await player.DisposeAsync();
        Ui.Flush();
        Assert.Null(_host.Window?.View.Picture);
        Assert.False(_screen.Held);
    }

    [AvaloniaFact]
    public async Task InTheMiniPlayer_TheFilmPlaysOn_AndComesBack()
    {
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State is { Open: true, Playing: true });
        var picture = View.Picture;

        Window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        var mini = _host.Mini!;
        Assert.False(IsShown);
        Assert.Null(View.Picture);
        Assert.Same(picture, mini.Picture);
        Assert.True(player.State.Playing);
        mini.Focus(); // as Windows does with a click on it
        mini.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert.True(IsShown);
        Assert.Same(picture, View.Picture);
        Assert.False(mini.IsVisible);
        Assert.Null(_host.Mini);
        Assert.True(player.State.Playing);

        Window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        _host.Mini!.Close();
        await Ui.WaitUntil(() => _players.Current is null);
        Assert.False(IsShown);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AFilmFromTheLibrary_LeavesTheMiniPlayer_AndTheNextOneOfThePlayerStays()
    {
        Open();
        var first = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && first.State is { Open: true });
        Window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert.NotNull(_host.Mini);

        await first.DisposeAsync();
        var second = Play();
        await Ui.WaitForFramesUntil(() => second.State.Open);
        Assert.Null(_host.Mini);
        Assert.True(IsShown);

        Window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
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
        Assert.False(IsShown);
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
            uncovered |= !IsShown;
            return IsLit() && third.State.Open;
        });
        Assert.False(uncovered);
        await Task.Delay(600, TestContext.Current.CancellationToken); // the earlier ones have left by now
        Ui.Flush();
        Assert.True(IsShown);
        Assert.NotNull(View.Picture);
        await third.DisposeAsync();
        await Ui.WaitUntil(() => !IsShown);
    }

    [AvaloniaFact]
    public async Task ANextFilmThatIsSlowToStart_KeepsFullScreen()
    {
        Open();
        var first = Play();
        await Ui.WaitUntil(() => first.State.Open);
        Window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.None);
        var starts = new TaskCompletionSource();
        _playback.PlayGate = starts.Task;
        _model.PlayEpisode(new FilmEpisode(9, "Season 1", 2, "S1 E2", "The next one", false));
        await first.DisposeAsync();
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Ui.Flush();
        Assert.True(IsShown);
        Assert.Equal(WindowState.FullScreen, Window.WindowState);

        starts.SetResult(); // and it couldn't start after all
        await Ui.WaitUntil(() => !IsShown);
        Assert.Equal(WindowState.Normal, Window.WindowState);
    }

    [AvaloniaFact]
    public async Task ThePictureUnderThePointer_ShowsOverTheSeekBar_AndGoesWithTheFilm()
    {
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State.Open);
        PointAt(0.5);
        Assert.True(View.Preview.IsVisible); // the time doesn't wait for the picture
        await Ui.WaitForFramesUntil(() => View.PreviewFrame.IsVisible);
        Assert.Equal("0:20 · Chapter 2", View.PreviewText.Text);
        Assert.Equal(208 * 9 / 16.0, View.PreviewFrame.Bounds.Height, 1.0);
        Frames.Save(Window, "player-preview-real");

        // Kept, so it is there at once. A place without one keeps the last picture for a moment.
        PointAt(0.75);
        Assert.True(View.PreviewFrame.IsVisible);
        await Ui.WaitForFramesUntil(() => View.PreviewText.Text!.StartsWith("0:30", StringComparison.Ordinal) && View.PreviewFrame.IsVisible);
        PointAt(0.5);
        Assert.True(View.PreviewFrame.IsVisible);

        Window.MouseMove(new Point(300, 100), RawInputModifiers.None);
        Assert.False(View.Preview.IsVisible);
        PointAt(0.5);
        Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(View.Preview.IsVisible);
        Assert.Null(View.PreviewPicture.Source);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ALowPlayer_ShowsTheTimeWithoutAPicture()
    {
        _settings.Update(s => s with { PlayerWindow = new WindowSettings { Width = 640, Height = 290 } });
        Open();
        var player = Play();
        await Ui.WaitForFramesUntil(() => IsLit() && player.State.Open);
        PointAt(0.5);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Ui.Flush();
        Assert.True(View.Preview.IsVisible);
        Assert.False(View.PreviewFrame.IsVisible);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task WithTheLibraryInTheTray_TheFilmPlaysOn()
    {
        Open();
        var player = Play();
        await Ui.WaitUntil(() => _model.IsOpen && player.State.Playing);
        _library.Hide();
        Ui.Flush();
        Assert.True(player.State.Playing);
        Assert.True(IsShown);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_EndsTheFilm_AndTheNextOneOpensInIt()
    {
        Open();
        var player = Play();
        await Ui.WaitUntil(() => player.State.Open);
        var window = Window;
        window.Width = 700;
        Ui.Flush();
        var toLibrary = 0; // a window without a screen stays active behind another one
        _library.Activated += (_, _) => toLibrary++;
        window.Close();
        Ui.Flush();
        Assert.False(window.IsVisible);
        Assert.Equal(1, toLibrary);
        await Ui.WaitUntil(() => _players.Current is null);
        await player.DisposeAsync();

        var next = Play();
        await Ui.WaitForFramesUntil(() => IsShown && IsLit() && next.State.Open);
        Assert.Same(window, Window);
        Assert.Equal(700, window.ClientSize.Width);
        await next.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ClosingTheLibrary_EndsTheFilm_AndClosesItsWindow()
    {
        Open();
        var player = Play();
        await Ui.WaitUntil(() => player.State.Open);
        var (window, closed) = (Window, false);
        window.Closed += (_, _) => closed = true;
        window.Width = 720;
        Ui.Flush();
        _library.Close();
        Assert.True(closed);
        Assert.Equal(720, _settings.Load().PlayerWindow?.Width);
        await Ui.WaitUntil(() => _players.Current is null);
        await player.DisposeAsync();

        // One that was on its way when the app closed.
        var late = Play();
        await Ui.WaitUntil(() => _players.Current is null);
        Assert.False(IsShown);
        await late.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheWindow_IsNamedAfterTheFilm_AndItsControlsGrowWithIt()
    {
        _settings.Update(s => s with { PlayerWindow = null });
        _facts = new FilmFacts(7, "South Park") { EpisodeLine = "S11 E3" };
        Open();
        var player = Play();
        await Ui.WaitUntil(() => player.State.Open && Window.Title == "South Park · S11 E3");
        Assert.Equal(16 / 9.0, Window.ClientSize.Width / Window.ClientSize.Height, 0.02);

        var before = Assert.IsType<double>(Window.Resources["UiScale"]);
        Window.Width = 2300;
        Ui.Flush();
        Assert.True((double)Window.Resources["UiScale"]! > before);
        await player.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheWindowComesToTheFront_ForAFilmFromTheLibraryOnly()
    {
        Open();
        var first = Play();
        await Ui.WaitUntil(() => first.State.Open);
        Window.WindowState = WindowState.Minimized;
        var starts = new TaskCompletionSource();
        _playback.PlayGate = starts.Task;
        _model.PlayEpisode(new FilmEpisode(9, "Season 1", 2, "S1 E2", "The next one", false));
        await first.DisposeAsync();
        var second = Play();
        await Ui.WaitUntil(() => second.State.Open);
        starts.SetResult();
        Ui.Flush();
        Assert.Equal(WindowState.Minimized, Window.WindowState);

        await second.DisposeAsync();
        var third = Play();
        await Ui.WaitUntil(() => third.State.Open);
        Assert.Equal(WindowState.Normal, Window.WindowState);
        await third.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task FullScreen_EndsWithTheFilm_AndTheControlsHideWhileItPlays()
    {
        Open();
        var player = Play();
        await Ui.WaitUntil(() => player.State.Open);
        Window.WindowState = WindowState.Maximized;
        Window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.None);
        Assert.Equal(WindowState.FullScreen, Window.WindowState);

        var controls = View.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "Overlay");
        Assert.True(controls.IsVisible);
        await Ui.WaitUntil(() => !controls.IsVisible);
        Window.MouseMove(new Point(100, 100), RawInputModifiers.None);
        Assert.True(controls.IsVisible);

        await player.DisposeAsync();
        await Ui.WaitUntil(() => !IsShown);
        Assert.Equal(WindowState.Maximized, Window.WindowState);
    }

    /// <summary>Players on the DLL kept in artifacts, with some of libmpv's options changed.</summary>
    internal static BuiltInPlayers Players(IReadOnlyDictionary<string, string> overrides) => new(Path.Combine(Root, "artifacts"), overrides: overrides);

    private static string Folder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    private void Open()
    {
        Assert.SkipUnless(_players.IsAvailable, "scripts/Get-Libmpv.ps1 hasn't fetched libmpv.");
        _library.Show();
        Ui.Flush();
    }

    private void PointAt(double at)
    {
        Window.MouseMove(View.Seek.TranslatePoint(new Point(View.Seek.XOf(at), View.Seek.Bounds.Height / 2), Window)!.Value, RawInputModifiers.None);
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
        if (!IsShown) return false;
        using var frame = Assert.IsAssignableFrom<Bitmap>(Window.CaptureRenderedFrame());
        var pixels = new int[frame.PixelSize.Width];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        frame.CopyPixels(new PixelRect(0, frame.PixelSize.Height / 2, pixels.Length, 1), pinned.AddrOfPinnedObject(), pixels.Length * 4, pixels.Length * 4);
        pinned.Free();
        return pixels.Any(pixel => (pixel & 0xffffff) != 0);
    }
}
