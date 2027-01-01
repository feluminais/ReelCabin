using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Server;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// Gives the built-in player its place on the screen: opens the film's picture when a film starts, shows it in a
/// <see cref="FilmWindow"/>, and takes that away when the player is done. The players it listens to keep it alive. All of it runs
/// on the UI thread, which never waits for the player.
/// </summary>
public sealed class FilmHost
{
    // Between two films the player closes and the next one opens. The window stays for that moment.
    private static readonly TimeSpan NextFilmWait = TimeSpan.FromMilliseconds(400);

    // A graphics driver that restarts takes the picture with it. More often than this in one film is another fault.
    private const int MostPictures = 4;

    private readonly BuiltInPlayers _players;
    private readonly PlayerModel _model;
    private readonly Window _library;
    private readonly ISleepBlocker _screen;
    private FilmWindow? _window;
    private BuiltInPlayer? _player;
    private int _pictures;
    private bool _screenHeld;
    private string? _room;
    private MiniPlayer? _mini;
    private bool _isOver;

    /// <param name="players">The app's built-in players. They can play from here on.</param>
    /// <param name="model">What the controls show and do.</param>
    /// <param name="library">The main window. Films end with it.</param>
    /// <param name="screen">Keeps the screen on.</param>
    public FilmHost(BuiltInPlayers players, PlayerModel model, Window library, ISleepBlocker screen)
    {
        (_players, _model, _library, _screen) = (players, model, library, screen);
        players.Tuning = model.Kept(players.Tuning);
        players.PictureWanted += OnPictureWanted;
        library.Closed += (_, _) =>
        {
            End();
            _window?.CloseWithLibrary();
        };
    }

    /// <summary>The film's window, once there was a film. Hidden between films and while one is in the small window.</summary>
    internal FilmWindow? Window => _window;

    /// <summary>The small window, while the film is in it.</summary>
    internal MiniPlayer? Mini => _mini;

    private void OnPictureWanted(BuiltInPlayer player)
    {
        player.Changed += () => Dispatcher.UIThread.Post(() => KeepScreenOn(player));
        player.Closed += () => Dispatcher.UIThread.Post(() => _ = LeaveAsync(player));
        Dispatcher.UIThread.Post(() => _ = ShowAsync(player));
    }

    private async Task ShowAsync(BuiltInPlayer player)
    {
        if (_isOver)
        {
            player.Close(); // a window for it would keep the app open
            return;
        }

        try
        {
            // The next film stays where this one is, which can be the small window, or behind what the viewer does meanwhile. One
            // that was started in the library comes to the front.
            var goesOn = _model.IsStarting || _room is not null && _model.Room?.Id == _room;
            (_player, _pictures, _room) = (player, 0, _model.Room?.Id);
            if (goesOn && _mini is { } mini)
            {
                mini.Picture = null;
                _model.Show(player);
            }
            else
            {
                EndMini();
                _model.Show(player);
                var window = _window ??= Opened();
                window.View.Show();
                if (!goesOn || !window.IsVisible) window.Present();
            }

            await OpenPictureAsync(player);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The player gives up waiting for its picture and says so.
            Trace.TraceError($"The film's picture didn't open: {e}");
        }
    }

    private FilmWindow Opened()
    {
        var window = new FilmWindow(_model, _library);
        window.CloseRequested += Close;
        window.Closed += (_, _) => End();
        window.View.CloseRequested += Close;
        window.View.MiniRequested += ShowInMini;
        return window;
    }

    private async Task OpenPictureAsync(BuiltInPlayer player)
    {
        if (++_pictures > MostPictures || _window is null || ElementComposition.GetElementVisual(_window)?.Compositor is not { } compositor) return;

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
        if (_player == player) Picture = picture;
    }

    /// <summary>The film's picture, in the window that shows it.</summary>
    private FilmPicture? Picture
    {
        set
        {
            if (_mini is { } mini) mini.Picture = value;
            else if (_window is { } window) window.View.Picture = value;
        }
    }

    private void ShowInMini()
    {
        if (_player is null || _mini is not null || _window is not { } window) return;
        _mini = new MiniPlayer(_model);
        _mini.ReturnRequested += ShowInWindow;
        _mini.Closed += (sender, _) =>
        {
            if (ReferenceEquals(sender, _mini)) Close(); // by the viewer, and not because the film moved on
        };
        _mini.Picture = window.View.Picture;
        _mini.ShowBeside(window);
        PutAway(window);
    }

    private void ShowInWindow()
    {
        if (_player is null || _mini is not { } mini || _window is not { } window) return;
        window.View.Show(mini.Picture);
        window.Present();
        EndMini();
    }

    private void EndMini()
    {
        var mini = _mini;
        _mini = null;
        mini?.Close();
    }

    // Pressed Back or Escape, or closed the window: it is gone at once, and the player ends after it.
    private void Close()
    {
        if (_player is not { } player) return;
        Hide();
        player.Close();
    }

    // The app closes, which can take the film's window before the library's.
    private void End()
    {
        _isOver = true;
        Close();
    }

    private async Task LeaveAsync(BuiltInPlayer player)
    {
        if (_player != player) return;
        KeepScreenOn(null);
        Picture = null;
        _model.Unfollow();
        if (player.State.Failed || _model.Problem is not null) return; // the page says why, until the viewer leaves it

        // A film whose stream or drive is slow takes longer to close, and the next one waits for that.
        do await Task.Delay(NextFilmWait);
        while (_player == player && _model.IsStarting);
        if (_player == player) Hide();
    }

    private void Hide()
    {
        _player = null;
        KeepScreenOn(null);
        EndMini();
        if (_window is { } window) PutAway(window);
        _model.Leave();
        _players.Tuning = _model.Kept(new PlayerTuning()); // speed, delays and the picture's fit are this sitting's
    }

    // Whoever used the film's window goes on in the library. Windows would give the focus to any program that comes next.
    private void PutAway(FilmWindow window)
    {
        var wasUsed = window is { IsVisible: true, IsActive: true };
        window.PutAway();
        if (wasUsed && _library is { IsVisible: true, WindowState: not WindowState.Minimized }) _library.Activate();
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
