using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Sizing;

/// <summary>
/// Opens a window at the size it was last given and saves a new size when it closes. Until someone resizes it, the main window
/// shows Home whole (<see cref="Fit"/>), and the film's takes most of its screen (<see cref="FitFilm"/>).
/// </summary>
public sealed class WindowSize
{
    private const int HomeTitles = 5;

    // The fixed heights around Home's two rows: the title strip, the page's top margin, the status bar, the 12 px under
    // each heading, the 20 px between the rows and the 16 px below them.
    private const double HomeChrome = 40 + 12 + 28 + 2 * 12 + 20 + 16;

    private const double FilmPart = 0.75;

    // Rounding to whole pixels moves the size by less than this. Anything more is a resize.
    private const double Rounding = 2;

    private readonly Window _window;
    private readonly SettingsStore _store;
    private readonly Func<AppSettings, WindowSettings, AppSettings> _keep;
    private readonly WindowSettings _saved;
    private readonly Size _opened;
    private Size _size;
    private bool _maximized;

    /// <summary>The main window's.</summary>
    public WindowSize(Window window, SettingsStore store)
        : this(window, window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary, store, settings => settings.Window,
            (settings, size) => settings with { Window = size }, (settings, room) => Fit(settings, room, SystemAnimations.Enabled()))
    {
    }

    private WindowSize(Window window, Screen? screen, SettingsStore store, Func<AppSettings, WindowSettings?> read,
        Func<AppSettings, WindowSettings, AppSettings> keep, Func<AppSettings, Size, Size> fit)
    {
        (_window, _store, _keep) = (window, store, keep);
        var settings = store.Load();
        _saved = read(settings) ?? new WindowSettings();

        var room = Room(screen);
        _opened = _size = _saved is { Width: { } width, Height: { } height }
            ? new Size(Math.Min(width, room.Width), Math.Min(height, room.Height))
            : fit(settings, room);
        window.Width = _opened.Width;
        window.Height = _opened.Height;
        _maximized = _saved.Maximized;
        if (_maximized) window.WindowState = WindowState.Maximized;

        window.PropertyChanged += (_, e) =>
        {
            // Maximising changes the size before the state, so look once both are set.
            if (e.Property == TopLevel.ClientSizeProperty || e.Property == Window.WindowStateProperty)
                Dispatcher.UIThread.Post(Note);
        };
        window.Closed += (_, _) => Save();
    }

    /// <summary>The built-in player's window's, which opens on <paramref name="screen"/>.</summary>
    public static WindowSize OfFilm(Window window, Screen? screen, SettingsStore store) =>
        new(window, screen, store, settings => settings.PlayerWindow, (settings, size) => settings with { PlayerWindow = size }, (_, room) => FitFilm(room));

    /// <summary>As much of <paramref name="room"/> as leaves the library in reach, in the shape of most films.</summary>
    public static Size FitFilm(Size room)
    {
        if (double.IsInfinity(room.Width)) return new Size(1280, 720);
        var height = Math.Min(room.Height, room.Width * 9 / 16) * FilmPart;
        return new Size(WholePixels(height * 16 / 9), WholePixels(height));
    }

    /// <summary>
    /// The window size at which Home shows five titles a row and both rows whole, at the chosen UI and tile sizes. With
    /// less <paramref name="room"/> it shows as many whole titles as fit, and Home scrolls.
    /// </summary>
    public static Size Fit(AppSettings settings, Size room, bool animations = true)
    {
        var size = HomeSize(settings, HomeTitles, animations);
        for (var titles = HomeTitles - 1; size.Width > room.Width && titles > 0; titles--)
            size = HomeSize(settings, titles, animations);

        return new Size(Math.Min(size.Width, room.Width), Math.Min(size.Height, room.Height));
    }

    private static Size HomeSize(AppSettings settings, int titles, bool animations)
    {
        // A wide window draws everything larger, which can take it past the next step. The sizes only grow, so this ends.
        var sizes = UiSizes.For(settings, 0, animations);
        while (UiSizes.For(settings, Width(sizes), animations) is var larger && larger != sizes) sizes = larger;

        // A heading is as tall as its text, or as the 32 px arrows beside it.
        var heading = Math.Max(32, Math.Ceiling(sizes.PageTitleFontSize * 1.34));
        return new Size(Width(sizes), WholePixels(HomeChrome + 2 * heading + sizes.ContinueShelfHeight + sizes.RecentShelfHeight));

        double Width(UiSizes s) =>
            WholePixels(s.SidebarWidth + 2 * s.PageGutter + titles * s.PosterWidth + (titles - 1) * s.PosterGap);
    }

    // A multiple of 4 is a whole number of pixels at 125%, 150% and 175% display scaling.
    private static double WholePixels(double value) => Math.Ceiling(value / 4) * 4;

    private static Size Room(Screen? screen) =>
        screen is null ? Size.Infinity : screen.WorkingArea.Size.ToSize(screen.Scaling);

    private void Note()
    {
        // Full screen is a film's. The window goes back to what it was before.
        if (!_window.IsVisible || _window.WindowState is WindowState.Minimized or WindowState.FullScreen) return;

        _maximized = _window.WindowState == WindowState.Maximized;
        if (_window.WindowState == WindowState.Normal) _size = _window.ClientSize;
    }

    private void Save()
    {
        var resized = Math.Abs(_size.Width - _opened.Width) > Rounding || Math.Abs(_size.Height - _opened.Height) > Rounding;
        var now = resized
            ? new WindowSettings { Width = _size.Width, Height = _size.Height, Maximized = _maximized }
            : _saved with { Maximized = _maximized };
        if (now == _saved) return;

        try
        {
            _store.Update(s => _keep(s, now));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnreadableException)
        {
            // The next start opens at the size before.
        }
    }
}
