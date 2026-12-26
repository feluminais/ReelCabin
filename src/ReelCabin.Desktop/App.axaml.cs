using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Remote;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using ReelCabin.Server;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop;

public partial class App : Application
{
    // Closing waits at most this long for services to stop. The window is already gone by then.
    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(10);

    private ServiceProvider? _services;
    private Func<Task>? _stopHost;
    private TrayController? _tray;
    private FirstRunWindow? _startWindow;

    // Where a corrupt settings file was moved to at this start, until the activity log of the shell has said so.
    private string? _settingsKept;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        AppIcons.Follow(this);
        Controls.ComboBoxSearch.Install();
        Controls.ComboBoxDropdown.Install();
        Controls.ScrollFocus.Install();
        // Fluent caches its stock control accents against Dark even for variants derived from Dark.
        var dark = Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>().Single().Palettes[Avalonia.Styling.ThemeVariant.Dark];
        var defaultAccent = dark.Accent;
        ActualThemeVariantChanged += (_, _) =>
        {
            dark.Accent = Appearance.Named.Contains(ActualThemeVariant) &&
                Resources.TryGetResource("AccentBrush", ActualThemeVariant, out var brush) &&
                brush is Avalonia.Media.ISolidColorBrush accent ? accent.Color : defaultAccent;
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // The headless test app has no desktop lifetime, so tests never build the real services.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += OnExit;

            // One listener for the whole run: what it brings up changes when first run hands over to the shell.
            Program.Instance?.Listen(() => Dispatcher.UIThread.Post(BringToFront));
            Start(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var paths = DataPaths.Default;
        var settings = new SettingsStore(paths.Settings);
        var read = settings.TryLoad();
        RequestedThemeVariant = Appearance.Resolve((read as SettingsReadResult.Ok)?.Settings.ThemeId);
        var saved = (read as SettingsReadResult.Ok)?.Settings.Connection;
        switch (ModeGate.Decide(read, File.Exists(paths.Database)))
        {
            case StartupChoice.RunLocal:
                RunLocal(desktop, paths);
                break;
            case StartupChoice.RunRemote:
                RunRemote(desktop, paths, saved!);
                break;
            case StartupChoice.ShowConnect:
                ShowStartWindow(desktop, paths, settings, StartStep.Connect, saved);
                break;
            case StartupChoice.ShowSettingsError:
                ShowStartWindow(desktop, paths, settings, StartStep.SettingsProblem, null);
                break;
            case StartupChoice.ShowSettingsReset:
                _settingsKept = ((SettingsReadResult.Corrupt)read).KeptAs;
                ShowStartWindow(desktop, paths, settings, StartStep.SettingsReset, null);
                break;
            default:
                ShowStartWindow(desktop, paths, settings, StartStep.Choice, null);
                break;
        }
    }

    private void RunLocal(IClassicDesktopStyleApplicationLifetime desktop, DataPaths paths)
    {
        var services = Composition.Build(paths, restart: AppRestart.For(desktop));
        var (window, tray) = BuildShell(services);
        var host = services.GetRequiredService<AppHost>();
        _stopHost = host.StopAsync;
        host.Start();

        // The lifetime shows whatever is set as MainWindow, so a start in the tray leaves it unset.
        if (_startWindow is null && StartWithWindows.IsTrayStart(desktop.Args)) _ = tray.StartHiddenAsync(host.SharingSettled);
        else Present(desktop, window);
    }

    // Nothing holds a viewer in the tray at startup, so a --tray start left from when this PC shared its library shows the
    // window.
    private void RunRemote(IClassicDesktopStyleApplicationLifetime desktop, DataPaths paths, StoredConnection connection)
    {
        var services = RemoteComposition.Build(paths, connection, restart: AppRestart.For(desktop));
        var (window, _) = BuildShell(services);
        var host = services.GetRequiredService<RemoteHost>();
        _stopHost = host.StopAsync;
        host.Start();
        Present(desktop, window);
    }

    private (MainWindow Window, TrayController Tray) BuildShell(ServiceProvider services)
    {
        _services = services;
        services.GetRequiredService<ErrorReporter>().Install();
        if (_settingsKept is { } kept)
        {
            SettingsNotice.LogReset(services.GetRequiredService<Core.Activity.ActivityHub>(), kept);
            _settingsKept = null;
        }

        var shell = services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = shell };
        // Both are kept alive by the window and settings events they listen to.
        _ = new WindowSize(window, services.GetRequiredService<SettingsStore>());
        _ = new UiSizeController(window, services.GetRequiredService<SettingsStore>(), Resources);
        var dialogs = services.GetRequiredService<Dialogs>();
        dialogs.Owner = window;
        var party = services.GetRequiredService<PartyBarViewModel>();
        PartyWindow? roomWindow = null;
        void OpenRoom(bool activate)
        {
            roomWindow ??= new PartyWindow { DataContext = party };
            roomWindow.Present(activate);
        }

        party.OpenWindowRequested += () => OpenRoom(activate: true);
        var (detector, saved) = (services.GetRequiredService<PlayerDetector>(), services.GetRequiredService<SettingsStore>());
        new RoomOpener(party, () => detector.Resolve(saved.Load())?.Id == PlayerDetector.BuiltInId, () => OpenRoom(activate: false)).Listen();

        var close = new CloseChoice(services.GetRequiredService<SettingsStore>(), dialogs.AskQuitOrTrayAsync,
            question => dialogs.ConfirmAsync(question, "Quit"));
        var tray = new TrayController(window, [.. services.GetServices<ITrayReason>(), new PartyTrayReason(party)],
            close.ConfirmQuitAsync,
            () => OpenRoom(activate: true),
            close.AskOnCloseAsync);
        _tray = tray;
        TrayIcon.SetIcons(this, [tray.Icon]);
        window.ToTrayRequested += tray.HideToTray;
        var players = services.GetRequiredService<BuiltInPlayers>();
        var film = services.GetRequiredService<PlayerModel>();
        if (services.GetService<RemoteHost>() is { } remote) remote.GaveUp += film.Lose;
        _ = new FilmHost(players, film, window, window.Film,
            new FilmShell(open => shell.IsFilmOpen = open, tray.ShowWindow, tray.HideToTray, shell.OpenTitleBehind),
            new SleepBlocker(screen: true));
        if (window.TryGetPlatformHandle() is { } handle) _ = new FilmOnKeys(film, new WindowsMediaKeys(handle.Handle));
        _ = Task.Run(players.Warm);
        var closing = new ShellClosing(tray, services.GetService<PlayerExitPrompt>(), services.GetRequiredService<Core.Playback.IPlaybackService>());
        window.Closing += (sender, e) =>
        {
            if (!tray.HideForRoom(e, party.IsVisible))
                closing.OnClosing(sender, e);
        };
        window.Closed += (_, _) => roomWindow?.CloseWithLibrary();
        return (window, tray);
    }

    // Before the lifetime has started it shows MainWindow itself. After first run nobody else will, and the first-run window
    // closes last: with no window left, the app would exit.
    private void Present(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        desktop.MainWindow = window;
        if (_startWindow is not { } start) return;

        window.Show();
        _startWindow = null;
        start.Close();
    }

    private void ShowStartWindow(IClassicDesktopStyleApplicationLifetime desktop, DataPaths paths, SettingsStore settings, StartStep step, StoredConnection? saved)
    {
        var connect = new ConnectViewModel(settings, Environment.MachineName, AppRestart.For(desktop).Run, saved);
        var actions = new StartActions(
            () => RunLocal(desktop, paths),
            () => Start(desktop),
            () => desktop.Shutdown());
        var previous = _startWindow;
        _startWindow = new FirstRunWindow { DataContext = new FirstRunViewModel(settings, connect, step, paths.Settings, actions, _settingsKept) };
        desktop.MainWindow = _startWindow;
        if (previous is null) return;

        _startWindow.Show();
        previous.Close();
    }

    private void BringToFront()
    {
        if (_tray is { } tray)
        {
            tray.ShowWindow();
        }
        else if (_startWindow is { } window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
    }

    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_services is not { } services || _stopHost is not { } stopHost) return;

        // Off the UI thread and bounded: the watcher alone can take 30 s to stop.
        var stop = Task.Run(async () =>
        {
            await stopHost().ConfigureAwait(false);
            await services.DisposeAsync().ConfigureAwait(false);
        });
        try
        {
            stop.Wait(ShutdownWait);
        }
        catch (AggregateException)
        {
            // Nothing left to report to: the window is closed and the process is exiting.
        }
    }
}
