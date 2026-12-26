using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Server;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// Gives the built-in player its place on the screen: opens the film's picture when a film starts, shows
/// <see cref="PlayerView"/> over the main window, and takes it away when the player is done. The players it listens to keep it
/// alive. All of it runs on the UI thread, which never waits for the player.
/// </summary>
public sealed class FilmHost
{
    // Between two films the player closes and the next one opens. The window doesn't show the library for that moment.
    private static readonly TimeSpan NextFilmWait = TimeSpan.FromMilliseconds(400);

    // A graphics driver that restarts takes the picture with it. More often than this in one film is another fault.
    private const int MostPictures = 4;

    private readonly Window _window;
    private readonly PlayerView _view;
    private readonly Action<bool> _covers;
    private readonly Action _bringUp;
    private readonly ISleepBlocker _screen;
    private BuiltInPlayer? _player;
    private int _pictures;
    private bool _screenHeld;

    /// <param name="players">The app's built-in players. They can play from here on.</param>
    /// <param name="window">The main window.</param>
    /// <param name="view">The player's controls in it.</param>
    /// <param name="covers">Told when a film covers the window's pages, and when it is gone.</param>
    /// <param name="bringUp">Shows the window when it is in the tray, as when a room starts a film.</param>
    /// <param name="screen">Keeps the screen on.</param>
    public FilmHost(BuiltInPlayers players, Window window, PlayerView view, Action<bool> covers, Action bringUp, ISleepBlocker screen)
    {
        (_window, _view, _covers, _bringUp, _screen) = (window, view, covers, bringUp, screen);
        players.PictureWanted += OnPictureWanted;
        view.CloseRequested += Close;
        window.PropertyChanged += (_, e) =>
        {
            // Closed, or put in the tray: nobody watches. A minimised window stays visible, and its film plays on.
            if (e.Property == Visual.IsVisibleProperty && !window.IsVisible) Close();
        };
    }

    private void OnPictureWanted(BuiltInPlayer player)
    {
        player.Changed += () => Dispatcher.UIThread.Post(() => KeepScreenOn(player));
        player.Closed += () => Dispatcher.UIThread.Post(() => _ = LeaveAsync(player));
        Dispatcher.UIThread.Post(() => _ = ShowAsync(player));
    }

    private async Task ShowAsync(BuiltInPlayer player)
    {
        try
        {
            (_player, _pictures) = (player, 0);
            _bringUp();
            _view.Show(player);
            _covers(true);
            await OpenPictureAsync(player);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The player gives up waiting for its picture and says so.
            Trace.TraceError($"The film's picture didn't open: {e}");
        }
    }

    private async Task OpenPictureAsync(BuiltInPlayer player)
    {
        if (++_pictures > MostPictures || ElementComposition.GetElementVisual(_window)?.Compositor is not { } compositor) return;

        var picture = await FilmPicture.OpenAsync(player, compositor);
        if (picture is null)
        {
            await LeaveAsync(player); // it ended meanwhile, maybe before anyone listened
            return;
        }

        picture.Lost += () => Dispatcher.UIThread.Post(() =>
        {
            if (_player == player) _ = OpenPictureAsync(player);
        });
        if (_player == player) _view.Picture = picture;
    }

    // Pressed Back or Escape, or closed the window: the library is back at once, and the player ends behind it.
    private void Close()
    {
        if (_player is not { } player) return;
        Hide();
        player.Close();
    }

    private async Task LeaveAsync(BuiltInPlayer player)
    {
        if (_player != player) return;
        KeepScreenOn(null);
        _view.Picture = null;
        await Task.Delay(NextFilmWait);
        if (_player == player) Hide();
    }

    private void Hide()
    {
        _player = null;
        KeepScreenOn(null);
        _view.Hide();
        _covers(false);
    }

    private void KeepScreenOn(BuiltInPlayer? player)
    {
        if (player is not null && player != _player) return;
        var hold = player?.State is { Open: true, Playing: true };
        if (hold == _screenHeld) return;
        _screenHeld = hold;
        if (hold) _screen.Hold();
        else _screen.Release();
    }
}
