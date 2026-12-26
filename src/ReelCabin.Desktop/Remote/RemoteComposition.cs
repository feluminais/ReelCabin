using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Updates;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Remote;

/// <summary>
/// The service graph of a viewer: the same shell over the server's library. No database, scanner, watcher or sharing
/// server exists here. Building and resolving starts nothing and reaches no network: <see cref="RemoteHost.Start"/> does
/// that. Dispose the provider with <c>DisposeAsync</c>. A change of server or account restarts the process, so one graph
/// keeps one token, and the provider disposing is what replaces the client and the library.
/// </summary>
public static class RemoteComposition
{
    /// <param name="paths">The data folder.</param>
    /// <param name="connection">The server. <see cref="ModeGate.HasUsableEndpoint"/> has passed its endpoint.</param>
    /// <param name="overrides">Runs last, so a test can replace a registration.</param>
    /// <param name="restart">How this run starts over, or null when it can't.</param>
    public static ServiceProvider Build(DataPaths paths, StoredConnection connection, Action<IServiceCollection>? overrides = null, AppRestart? restart = null)
    {
        var services = new ServiceCollection();

        Composition.AddBasics(services, paths, restart);

        services.AddSingleton<IServerFinder>(_ => new ServerFinder());
        services.AddSingleton<IServerLocator>(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            var fingerprint = connection.Endpoint.Fingerprint;
            return new ServerLocator(
                sp.GetRequiredService<IServerFinder>(),
                fingerprint,
                address => ConnectionAddresses.Remember(settings, fingerprint, address),
                sp.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton(sp => Link.Open(
            connection,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IServerLocator>(),
            sp.GetService<LinkParts>()));
        services.AddSingleton(sp => sp.GetRequiredService<Link>().Client);
        services.AddSingleton(sp => sp.GetRequiredService<Link>().Monitor);
        services.AddSingleton(sp => sp.GetRequiredService<Link>().Token);

        services.AddSingleton(sp => new RemoteLibrary(sp.GetRequiredService<ApiClient>(), sp.GetRequiredService<ConnectionMonitor>()));
        services.AddSingleton<ILibrary>(sp => sp.GetRequiredService<RemoteLibrary>());
        services.AddSingleton<ICollectionLibrary>(sp => sp.GetRequiredService<RemoteLibrary>());
        services.AddSingleton<IFacetSearch>(sp => new LocalFacetSearch(sp.GetRequiredService<ILibrary>(), watchlist: null));
        services.AddSingleton<ISearchService>(sp => new RemoteSearchService(sp.GetRequiredService<ApiClient>()));
        services.AddSingleton(sp => new RemoteImages(
            sp.GetRequiredService<ApiClient>(), paths.Images, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton(sp => new PosterLoader(sp.GetRequiredService<RemoteImages>().GetAsync));

        services.AddSingleton(sp => new StreamProxy(
            sp.GetRequiredService<ApiClient>(), time: sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new ProgressOutbox(
            sp.GetRequiredService<ApiClient>(),
            paths.Outbox(connection.Endpoint.Fingerprint, connection.AccountName),
            sp.GetRequiredService<TimeProvider>(),
            () => !ConnectionMonitor.IsFinal(sp.GetRequiredService<ConnectionMonitor>().State),
            sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton(sp => new ConnectionSpeedTest(sp.GetRequiredService<ApiClient>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new RemotePlaybackSource(
            sp.GetRequiredService<ApiClient>(), sp.GetRequiredService<StreamProxy>(), sp.GetRequiredService<ProgressOutbox>(),
            sp.GetRequiredService<ConnectionSpeedTest>()));
        // Only here: a PC with its own library plays its files as they are.
        services.AddSingleton<IQualitySource>(sp => sp.GetRequiredService<RemotePlaybackSource>());
        services.AddSingleton<IPlaybackSource>(sp => sp.GetRequiredService<RemotePlaybackSource>());
        services.AddSingleton(sp => new BuiltInPlayers(AppContext.BaseDirectory, sp.GetRequiredService<StreamProxy>().SubtitlesOfAsync));
        services.AddSingleton(sp => new StreamReconnect(
            sp.GetRequiredService<BuiltInPlayers>(), sp.GetRequiredService<ApiClient>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new PlaybackService(
            sp.GetRequiredService<RemotePlaybackSource>(),
            sp.GetRequiredService<ProgressOutbox>(),
            sp.GetRequiredService<PlayerDetector>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ActivityHub>(),
            (player, tracks) => player.Id == PlayerDetector.BuiltInId
                ? sp.GetRequiredService<BuiltInPlayers>().Create(tracks)
                : PlayerSessionFactory.Create(player, tracks),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPlaybackService>(sp => sp.GetRequiredService<PlaybackService>());
        services.AddSingleton<IPartyService>(sp => new RemotePartyService(sp.GetRequiredService<ApiClient>(), sp.GetRequiredService<ConnectionMonitor>()));

        services.AddSingleton(sp => AppCapabilities.Remote(sp.GetRequiredService<ConnectionMonitor>()));
        services.AddSingleton(new ShellParts(() => Task.CompletedTask, RescanAll: null, Folders: null, Sharing: null, Addons: null));
        services.AddSingleton(sp => new RemoteHost(
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<ConnectionMonitor>(),
            sp.GetRequiredService<RemoteLibrary>(),
            sp.GetRequiredService<RemotePlaybackSource>(),
            sp.GetRequiredService<PlaybackService>(),
            sp.GetRequiredService<StreamProxy>(),
            sp.GetRequiredService<ProgressOutbox>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<UpdateChecker>(),
            sp.GetRequiredService<ViewerAccount>(),
            sp.GetRequiredService<KeepAwake>(),
            sp.GetRequiredService<StreamReconnect>()));
        services.AddSingleton<ITrayReason>(sp => new PlaybackTrayReason(sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<PlaybackService>()));

        services.AddSingleton(sp => new ViewerAccount(
            connection,
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ApiClient>(),
            sp.GetRequiredService<DeviceToken>(),
            sp.GetRequiredService<ConnectionMonitor>(),
            sp.GetRequiredService<IPlaybackService>(),
            sp.GetRequiredService<ProgressOutbox>(),
            sp.GetRequiredService<AppRestart>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<RemotePlaybackSource>(),
            name => paths.Outbox(connection.Endpoint.Fingerprint, name),
            sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton(sp => new ModeSwitch(
            sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<AppRestart>(), sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            return new AccountViewModel(
                sp.GetRequiredService<ViewerAccount>(),
                sp.GetRequiredService<ModeSwitch>(),
                sp.GetRequiredService<ActivityHub>(),
                (question, yes) => dialogs.ConfirmAsync(question, yes));
        });
        services.AddSingleton(sp => new ConnectionPanelViewModel(
            sp.GetRequiredService<ConnectionMonitor>(), connection.Endpoint.ServerName, sp.GetRequiredService<ViewerAccount>().ReturnToConnect));

        // PlayerExitPrompt stays out: leaving a player running would stop the proxy under it.
        Composition.AddViewModels(services);
        overrides?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>The client reports to the monitor, which listens through the client, so the two are made together.</summary>
    private sealed record Link(ApiClient Client, ConnectionMonitor Monitor, DeviceToken Token)
    {
        public static Link Open(
            StoredConnection connection, TimeProvider time, IServerLocator locator, LinkParts? parts)
        {
            var token = new DeviceToken(connection.ProtectedToken);
            ConnectionMonitor? monitor = null;
            void Report(ConnectionEvent happened) => monitor?.Report(happened);
            var client = new ApiClient(connection.Endpoint, token.Read, Report, time, locator, parts?.Connect);
            monitor = new ConnectionMonitor(client, parts?.MonitorTime ?? time);
            return new Link(client, monitor, token);
        }
    }
}

/// <summary>
/// What makes the viewer's link to its server differ from the default, for tests: the app registers none.
/// </summary>
/// <param name="Connect">The client's connect, or null for the handler's own. See <see cref="ApiClient"/>.</param>
/// <param name="MonitorTime">The clock of the monitor's waits between tries, or null for the app's clock.</param>
internal sealed record LinkParts(
    Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? Connect = null,
    TimeProvider? MonitorTime = null);
