using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Server;

namespace ReelCabin.Desktop.Player;

/// <summary>What the film's host asks of the main window's other parts.</summary>
/// <param name="Covers">Told when a film covers the window's pages, and when it is gone.</param>
/// <param name="BringUp">Shows the window when it is in the tray, as when a room starts a film.</param>
/// <param name="ToTray">Puts the window in the tray.</param>
/// <param name="ShowTitle">Opens a title's page, which the viewer comes back to.</param>
public sealed record FilmShell(Action<bool> Covers, Action BringUp, Action ToTray, Action<int> ShowTitle);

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

    private readonly BuiltInPlayers _players;
    private readonly PlayerModel _model;
    private readonly Window _window;
    private readonly PlayerView _view;
    private readonly FilmShell _shell;
    private readonly ISleepBlocker _screen;
    private BuiltInPlayer? _player;
    private int _pictures;
    private bool _screenHeld;
    private int? _shownTitle;
    private string? _room;
    private MiniPlayer? _mini;

    /// <param name="players">The app's built-in players. They can play from here on.</param>
    /// <param name="model">What the controls show and do.</param>
    /// <param name="window">The main window.</param>
    /// <param name="view">The player's controls in it.</param>
    /// <param name="shell">The rest of the window.</param>
    /// <param name="screen">Keeps the screen on.</param>
    public FilmHost(BuiltInPlayers players, PlayerModel model, Window window, PlayerView view, FilmShell shell, ISleepBlocker screen)
    {
        (_players, _model, _window, _view, _shell, _screen) = (players, model, window, view, shell, screen);
        view.Attach(model);
        players.Tuning = model.Kept(players.Tuning);
        players.PictureWanted += OnPictureWanted;
        model.Changed += OpenTitlePage;
        view.CloseRequested += Close;
        view.MiniRequested += ShowInMini;
        view.ToTrayRequested += shell.ToTray;
        window.Closed += (_, _) => Close();
        window.PropertyChanged += (_, e) =>
        {
            // In the tray nobody watches. A minimised window stays visible, and its film plays on.
            if (e.Property == Visual.IsVisibleProperty && !window.IsVisible) Rest();
        };
    }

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
        try
        {
            // The next film stays in the small window. One that was started in the library takes the main one.
            var staysSmall = _mini is not null && (_model.IsStarting || _room is not null && _model.Room?.Id == _room);
            (_player, _pictures, _room) = (player, 0, _model.Room?.Id);
            if (staysSmall)
            {
                _mini!.Picture = null;
                _model.Show(player);
            }
            else
            {
                EndMini();
                _shell.BringUp();
                _model.Show(player);
                _view.Show();
                _shell.Covers(true);
            }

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
        if (_player == player) Picture = picture;
    }

    /// <summary>The film's picture, in the window that shows it.</summary>
    private FilmPicture? Picture
    {
        set
        {
            if (_mini is { } mini) mini.Picture = value;
            else _view.Picture = value;
        }
    }

    private void ShowInMini()
    {
        if (_player is null || _mini is not null) return;
        _mini = new MiniPlayer(_model);
        _mini.ReturnRequested += ShowInMain;
        _mini.Closed += (sender, _) =>
        {
            if (ReferenceEquals(sender, _mini)) Close(); // by the viewer, and not because the film moved on
        };
        _mini.Picture = _view.Picture;
        _mini.ShowBeside(_window);
        _view.Hide();
        _shell.Covers(false);
    }

    private void ShowInMain()
    {
        if (_player is null || _mini is not { } mini) return;
        _shell.BringUp();
        _view.Show(mini.Picture);
        _shell.Covers(true);
        EndMini();
        OpenTitlePage();
    }

    private void EndMini()
    {
        var mini = _mini;
        _mini = null;
        mini?.Close();
    }

    // Pressed Back or Escape, or closed the window: the library is back at once, and the player ends behind it.
    private void Close()
    {
        if (_player is not { } player) return;
        Hide();
        player.Close();
    }

    // The window went to the tray. The film waits there, unless a room's host has it, or it plays in a window of its own.
    private void Rest()
    {
        if (_player is null || _mini is not null) return;
        if (_model.InRoom && !_model.CanSteer) Close();
        else _model.Pause();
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
        (_player, _shownTitle) = (null, null);
        KeepScreenOn(null);
        EndMini();
        _view.Hide();
        _model.Leave();
        _players.Tuning = _model.Kept(new PlayerTuning()); // speed, delays and the picture's fit are this sitting's
        _shell.Covers(false);
    }

    // Behind the film, where its page has time to load. With the film in a small window the library is in use.
    private void OpenTitlePage()
    {
        if (_player is null || _mini is not null || _model.Facts?.TitleId is not { } title || title == _shownTitle) return;
        _shownTitle = title;
        _shell.ShowTitle(title);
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
