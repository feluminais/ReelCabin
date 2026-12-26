using Avalonia.Headless.XUnit;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Remote;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using ReelCabin.Server;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

public sealed class RemoteCompositionTests
{
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class Player : IPlayerSession
    {
        public bool TracksProgress { get; set; } = true;

        public event Action<PlaybackEvent>? Event;

        public string Locator { get; private set; } = "";

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action? OnClose { get; set; }

        public void Raise(PlaybackEvent e) => Event?.Invoke(e);

        public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct)
        {
            Locator = filePath;
            Started.TrySetResult();
            return Task.CompletedTask;
        }

        public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult<TimeSpan?>(null);

        public void Detach() => throw new InvalidOperationException("A viewer's player is never left running without the app.");

        public ValueTask DisposeAsync()
        {
            OnClose?.Invoke();
            Closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A viewer's PC with its own data folder, joined to a real server on loopback.</summary>
    internal sealed class Viewer : IAsyncDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-viewer-").FullName;
        private bool _stopped;
        private int _restarts;

        private Viewer(
            SharingWorld world,
            StoredConnection connection,
            string token,
            Player player,
            bool restartWorks,
            bool appLink)
        {
            World = world;
            Connection = connection;
            Token = token;
            this.Player = player;
            new SettingsStore(Paths.Settings).Save(new AppSettings { Mode = AppMode.Server, DefaultPlayerId = "mpv", Connection = connection });
            Services = RemoteComposition.Build(Paths, connection, services =>
            {
                services.AddSingleton(sp => new PlaybackService(
                    sp.GetRequiredService<RemotePlaybackSource>(),
                    sp.GetRequiredService<ProgressOutbox>(),
                    new PlayerDetector(_ => true, () => [], sp.GetRequiredService<ActivityHub>()),
                    sp.GetRequiredService<SettingsStore>(),
                    sp.GetRequiredService<ActivityHub>(),
                    (_, _) => player,
                    PlaybackClock));

                // A clock that stands still: nothing sends on the outbox's timer, so what's sent, the host sent.
                services.AddSingleton(sp => new ProgressOutbox(
                    sp.GetRequiredService<ApiClient>(),
                    Paths.Outbox(connection.Endpoint.Fingerprint, connection.AccountName),
                    new ManualClock()));

                // A server that is off refuses at once, and the monitor tries again only when the test moves its clock.
                if (!appLink)
                {
                    services.AddSingleton(new LinkParts(FastRefusal.ConnectAsync, MonitorClock));
                }

                // What a search finds of a server listening on loopback only: nothing, but at once.
                services.AddSingleton<IServerFinder>(new NoServerFound());

                services.AddSingleton(sp => new RemoteHost(
                    sp.GetRequiredService<ActivityHub>(),
                    sp.GetRequiredService<ConnectionMonitor>(),
                    sp.GetRequiredService<RemoteLibrary>(),
                    sp.GetRequiredService<RemotePlaybackSource>(),
                    sp.GetRequiredService<PlaybackService>(),
                    sp.GetRequiredService<StreamProxy>(),
                    sp.GetRequiredService<ProgressOutbox>(),
                    Grace,
                    account: sp.GetService<ViewerAccount>()));

                // Dialogs have no window here, and would answer no.
                services.AddSingleton(sp => new AccountViewModel(
                    sp.GetRequiredService<ViewerAccount>(),
                    sp.GetRequiredService<ModeSwitch>(),
                    sp.GetRequiredService<ActivityHub>(),
                    (_, _) => Task.FromResult(true)));
            }, new AppRestart(restartWorks ? "ReelCabin.exe" : null, (_, _) => Interlocked.Increment(ref _restarts), () => { }));
        }

        public SharingWorld World { get; }

        public StoredConnection Connection { get; }

        /// <summary>The device token in the clear, for a test that asks the server itself.</summary>
        public string Token { get; }

        public ManualClock PlaybackClock { get; } = new();

        public Player Player { get; }

        public ManualClock Grace { get; } = new();

        /// <summary>The clock of the monitor's waits between tries. Its only timer is the wait in progress.</summary>
        public ManualClock MonitorClock { get; } = new();

        public int Restarts => Volatile.Read(ref _restarts);

        public DataPaths Paths => new(Path.Combine(_dir, "library.db"), Path.Combine(_dir, "settings.json"), Path.Combine(_dir, "images"));

        public ServiceProvider Services { get; }

        public RemoteHost Host => Services.GetRequiredService<RemoteHost>();

        public ConnectionMonitor Monitor => Services.GetRequiredService<ConnectionMonitor>();

        public PlaybackService Playback => Services.GetRequiredService<PlaybackService>();

        public ActivityHub Hub => Services.GetRequiredService<ActivityHub>();

        /// <param name="appLink">
        /// Keeps the app's own client and monitor clock, for a test that never loses the server: there a refusal takes
        /// 2 s and the monitor waits on the real clock.
        /// </param>
        public static async Task<Viewer> JoinAsync(
            SharingWorld world, bool signIn = true, bool restartWorks = true, bool appLink = false)
        {
            world.OpenDatabase();
            world.SetSharing(s => s with { HomeAddress = "127.0.0.1" });
            await world.Sharing.SetOnAsync(true);
            var account = world.Accounts.AddPerson("Sam", null);
            Assert.True(InviteString.TryDecode(world.Sharing.CreateInvite(account.Id), out var invite));
            var token = world.Services.GetRequiredService<DeviceStore>().Issue(account.Id, "Laptop", "198.51.100.1").Token;
            var stored = signIn ? RemoteSession.Protect(token) : "this was never protected";
            var endpoint = new ServerEndpoint(invite.ServerName, invite.Addresses, invite.Fingerprint);
            var connection = new StoredConnection(endpoint, "Sam", "Laptop", stored);
            return new Viewer(world, connection, token, new Player(), restartWorks, appLink);
        }

        public async Task ConnectedAsync()
        {
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Monitor.Changed += OnChanged;
            OnChanged();
            await connected.Task.WaitAsync(Within, Ct);
            Monitor.Changed -= OnChanged;

            void OnChanged()
            {
                if (Monitor.State == ConnectionState.Connected) connected.TrySetResult();
            }
        }

        /// <summary>Lets the monitor's wait between tries run out, once the monitor has started it.</summary>
        /// <remarks>
        /// One pending timer means the monitor's wait only while nothing else arms timers on
        /// <see cref="MonitorClock"/>.
        /// </remarks>
        /// <param name="wait">How long the monitor waits there: its schedule is fixed, so a test knows it.</param>
        public async Task MonitorWaitsOutAsync(TimeSpan wait)
        {
            await Wait.UntilAsync(() => MonitorClock.PendingTimers == 1, Within, "the monitor waits to try again");
            MonitorClock.Advance(wait);
        }

        public async Task StopAsync()
        {
            if (_stopped) return;

            _stopped = true;
            await Host.StopAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await Services.DisposeAsync();
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class NoServerFound : IServerFinder
    {
        public Task<IReadOnlyList<FoundServer>> FindAsync(string? fingerprint, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FoundServer>>([]);
    }

    [AvaloniaFact]
    public async Task RemoteComposition_Resolves_MainWindow()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        var window = new MainWindow { DataContext = viewer.Services.GetRequiredService<MainWindowViewModel>() };
        window.Show();
        window.Close();

        Assert.NotNull(viewer.Services.GetRequiredService<ISearchService>());
        Assert.IsType<RemoteLibrary>(viewer.Services.GetRequiredService<ILibrary>());
        Assert.IsType<LocalFacetSearch>(viewer.Services.GetRequiredService<IFacetSearch>());
    }

    [Fact]
    public async Task RemoteComposition_WatchTogether_GoesThroughTheServer()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        Assert.IsType<RemotePartyService>(viewer.Services.GetRequiredService<IPartyService>());
        Assert.NotNull(viewer.Services.GetRequiredService<PartySession>());
        var bar = viewer.Services.GetRequiredService<PartyBarViewModel>();
        Assert.Same(bar, viewer.Services.GetRequiredService<MainWindowViewModel>().Party);
        Assert.Same(bar, viewer.Services.GetRequiredService<TitleServices>().Party);
        Assert.Null(viewer.Services.GetService<PartyHub>());
    }

    [AvaloniaFact]
    public async Task RemoteComposition_NoDatabaseFile_Created()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        viewer.Services.GetRequiredService<MainWindowViewModel>();
        viewer.Host.Start();
        await viewer.ConnectedAsync();

        Assert.False(File.Exists(viewer.Paths.Database));
    }

    [Fact]
    public async Task RemoteComposition_HasNoScanner()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        Assert.Null(viewer.Services.GetService<LibraryScanner>());
        Assert.Null(viewer.Services.GetService<LibraryDatabase>());
        Assert.Null(viewer.Services.GetService<LibraryWatcher>());
        Assert.Null(viewer.Services.GetService<PlayerWatcher>());
        Assert.Null(viewer.Services.GetService<SharingServer>());
        Assert.Null(viewer.Services.GetService<SharingViewModel>());
        Assert.Null(viewer.Services.GetService<AppHost>());

        // Leaving a player running would stop the proxy under it.
        Assert.Null(viewer.Services.GetService<PlayerExitPrompt>());
    }

    [AvaloniaFact]
    public async Task RemoteComposition_HasNoSharingPage()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        var shell = viewer.Services.GetRequiredService<MainWindowViewModel>();

        Assert.DoesNotContain(shell.NavItems, item => item.Key is MainWindowViewModel.SharingPage or MainWindowViewModel.AddonsPage);
        Assert.Null(shell.Guide); // the owner's keys answer for a viewer
        Assert.NotNull(viewer.Services.GetRequiredService<ReelCabin.Core.Updates.UpdateChecker>()); // viewers hear of releases too
        Assert.False(viewer.Services.GetRequiredService<SettingsViewModel>().CanOpenKeyGuide);
    }

    [AvaloniaFact]
    public async Task Local_Composition_Unchanged()
    {
        await using var world = new SharingWorld();

        var shell = world.Services.GetRequiredService<MainWindowViewModel>();

        Assert.Contains(shell.NavItems, item => item.Key == MainWindowViewModel.FoldersPage);
        Assert.Equal([MainWindowViewModel.SharingPage, MainWindowViewModel.AddonsPage, MainWindowViewModel.SettingsPage],
            shell.NavItems.Select(item => item.Key).TakeLast(3));
        Assert.NotNull(world.Services.GetRequiredService<AppHost>());
        Assert.NotNull(world.Services.GetRequiredService<LibraryScanner>());
        Assert.NotNull(world.Services.GetRequiredService<PlayerExitPrompt>());
        Assert.IsType<LocalLibrary>(world.Services.GetRequiredService<ILibrary>());
        Assert.Null(world.Services.GetService<RemoteHost>());
        Assert.Null(world.Services.GetService<ConnectionMonitor>());
        Assert.Equal(AppMode.Unset, world.Settings.Load().Mode);
    }

    [Fact]
    public async Task RemoteHost_TriggersFirstLoad()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        var changes = 0;
        viewer.Services.GetRequiredService<ILibrary>().Changed += () => Interlocked.Increment(ref changes);

        viewer.Host.Start();

        await Wait.UntilAsync(() => Volatile.Read(ref changes) > 0, Within);
    }

    [Fact]
    public async Task RemoteHost_AViewerHasNoKeyToAskFor()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        viewer.Host.Start();

        Assert.Equal(KeyState.Ok, viewer.Hub.Current.KeyState);
    }

    [Fact]
    public async Task RemoteHost_StatusFollowsTheConnection()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await Wait.UntilAsync(() => viewer.Hub.Current.Online, Within);

        viewer.Monitor.Report(ConnectionEvent.Unreachable);

        await Wait.UntilAsync(() => !viewer.Hub.Current.Online, Within);
    }

    [Fact]
    public async Task UndecryptableToken_EndsSignedOut()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world, signIn: false);

        viewer.Host.Start();

        await Wait.UntilAsync(() => viewer.Monitor.State == ConnectionState.SignedOut, Within);
    }

    [Fact]
    public async Task IdentityChanged_StaysUntilRetry_ThenConnects()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        viewer.Host.Start();
        await viewer.ConnectedAsync();

        viewer.Monitor.Report(ConnectionEvent.IdentityChanged);

        Assert.Equal(ConnectionState.IdentityChanged, viewer.Monitor.State);

        viewer.Monitor.Retry();

        await viewer.ConnectedAsync();
    }

    [Fact]
    public async Task Posters_ComeFromTheServerThroughRemoteImages()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        Directory.CreateDirectory(world.Paths.Images);
        await File.WriteAllBytesAsync(Path.Combine(world.Paths.Images, "w342abc.jpg"), [1, 2, 3], Ct);

        var loaded = await viewer.Services.GetRequiredService<PosterLoader>().LoadAsync("/abc.jpg", Ct);

        Assert.Equal(Path.Combine(viewer.Paths.Images, "remote", "w342abc.jpg"), loaded);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(loaded!, Ct));
    }

    [Fact]
    public void Outbox_IsPerServerAndAccount()
    {
        var paths = new DataPaths(@"C:\data\library.db", @"C:\data\settings.json", @"C:\data\images");
        var endpoint = new ServerEndpoint("Library", ["host:1"], new string('A', 64));
        var mine = paths.Outbox(endpoint.Fingerprint, "Sam");

        Assert.Equal(mine, paths.Outbox(endpoint.Fingerprint.ToLowerInvariant(), "Sam"));
        Assert.NotEqual(mine, paths.Outbox(endpoint.Fingerprint, "Anna"));
        Assert.NotEqual(mine, paths.Outbox(new string('B', 64), "Sam"));
        Assert.Equal(@"C:\data", Path.GetDirectoryName(mine));
        Assert.Matches("^pending-progress-[0-9a-f]+\\.json$", Path.GetFileName(mine));
    }

    [Fact]
    public async Task Outbox_WritesItsFileUnderItsOwnName()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);

        viewer.Services.GetRequiredService<ProgressOutbox>().Save(1, 10, 100);

        Assert.True(File.Exists(viewer.Paths.Outbox(viewer.Connection.Endpoint.Fingerprint, "Sam")));
    }

    [Fact]
    public async Task Reconnecting_FlushesTheOutbox()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        var file = await world.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        var outbox = viewer.Services.GetRequiredService<ProgressOutbox>();
        await world.Sharing.SetOnAsync(false);
        await Wait.UntilAsync(() => viewer.Monitor.State == ConnectionState.Unreachable, Within);
        outbox.Save(file, 60, 100);

        await world.Sharing.SetOnAsync(true);
        await viewer.MonitorWaitsOutAsync(ConnectionMonitor.FirstWait);

        await Wait.UntilAsync(() => outbox.Waiting(file) is null, Within);
    }

    [Fact]
    public async Task Playing_ThenTheOwnerStops_ThePausedViewerHearsAtOnce()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world, appLink: true); // the app's own client and monitor clock
        var file = await world.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.Playback.PlayAsync(file, fromStart: true, Ct);

        var reasons = new List<ApiErrorCode>();
        viewer.Host.GaveUp += reasons.Add;

        // Opened past the proxy, whose copy of a cut stream would speak up: as with a paused player, only the event can.
        await using var body = await world.OpenBodyAsync($"/api/v1/files/{file}/stream", viewer.Token);
        await Wait.UntilAsync(() => world.Streams.Current.Count == 1, Within);

        Assert.True(world.Streams.Stop(world.Streams.Current[0].Id));

        await viewer.Player.Closed.Task.WaitAsync(Within, Ct);
        var owner = world.Services.GetRequiredService<AccountStore>().Get(LibraryDatabase.OwnerId)!.Name;
        await Wait.UntilAsync(
            () => viewer.Hub.Recent.Any(entry => entry.Message == $"{owner} stopped this stream"),
            Within);
        Assert.Null(viewer.Playback.CurrentPlayer);
        Assert.Equal([ApiErrorCode.StreamStopped], reasons);
    }

    /// <summary>A viewer with a file open at 115 s, unsent because nothing has asked for a send, whose server has just gone.</summary>
    private static async Task<int> PlayThenLoseTheServerAsync(Viewer viewer)
    {
        var file = await viewer.World.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.Playback.PlayAsync(file, fromStart: true, Ct);
        viewer.Player.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1000)));
        viewer.Player.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(115)));
        await viewer.World.Sharing.SetOnAsync(false);

        // The monitor sets its state before it raises Changed, so the state alone can show before the timer is armed.
        await Wait.UntilAsync(() => viewer.Grace.PendingTimers == 1, Within);
        return file;
    }

    [Fact]
    public async Task ServerGone_ThePlayerLastsTheGrace_ThenCloses()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        var file = await PlayThenLoseTheServerAsync(viewer);
        var reasons = new List<ApiErrorCode>();
        viewer.Host.GaveUp += reasons.Add;

        viewer.Grace.Advance(TimeSpan.FromSeconds(59));

        Assert.False(viewer.Player.Closed.Task.IsCompleted);
        Assert.NotNull(viewer.Playback.CurrentPlayer);
        Assert.Empty(reasons);

        viewer.Grace.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([ApiErrorCode.Unreachable], reasons);

        // By the time the timer returns, the player's claim counts for nothing.
        viewer.Player.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(1000)));
        viewer.Player.Raise(new PlaybackEvent.Ended());
        await viewer.Player.Closed.Task.WaitAsync(Within, Ct);
        var outbox = viewer.Services.GetRequiredService<ProgressOutbox>();
        Assert.Equal(115, outbox.Waiting(file)?.PositionS);
        Assert.NotEqual(true, outbox.Waiting(file)?.Watched);
        Assert.Contains(viewer.Hub.Recent, entry => entry.Message == "Can't reach the server");
    }

    [Fact]
    public async Task ServerBackInsideTheGrace_ThePlayerStays()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        await PlayThenLoseTheServerAsync(viewer);
        viewer.Grace.Advance(TimeSpan.FromSeconds(30));

        await world.Sharing.SetOnAsync(true);
        await viewer.MonitorWaitsOutAsync(ConnectionMonitor.FirstWait);
        await viewer.ConnectedAsync();
        viewer.Grace.Advance(TimeSpan.FromSeconds(120));

        Assert.False(viewer.Player.Closed.Task.IsCompleted);
        Assert.NotNull(viewer.Playback.CurrentPlayer);
    }

    // A Retry that fails reports Unreachable again, and a wait that restarted on that could be put off for good.
    [Fact]
    public async Task RetryThatFails_DoesNotExtendTheGrace()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        await PlayThenLoseTheServerAsync(viewer);
        viewer.Grace.Advance(TimeSpan.FromSeconds(30));

        // Added after the host's handler, so hearing it here means the host has heard it too.
        var failedAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.Monitor.Changed += () =>
        {
            if (viewer.Monitor.State == ConnectionState.Unreachable) failedAgain.TrySetResult();
        };
        viewer.Monitor.Retry();
        await failedAgain.Task.WaitAsync(Within, Ct);
        viewer.Grace.Advance(TimeSpan.FromSeconds(30));

        await viewer.Player.Closed.Task.WaitAsync(Within, Ct);
    }

    [Fact]
    public async Task Stopping_DuringTheGrace_LeavesNoTimer()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        await PlayThenLoseTheServerAsync(viewer);
        Assert.Equal(1, viewer.Grace.PendingTimers);

        await viewer.StopAsync();

        Assert.Equal(0, viewer.Grace.PendingTimers);
    }

    [Fact]
    public async Task Playing_ConnectionStaysUp_NothingIsAbandoned()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        var file = await world.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.Playback.PlayAsync(file, fromStart: true, Ct);

        viewer.Monitor.Report(ConnectionEvent.Listening);

        Assert.False(viewer.Player.Closed.Task.IsCompleted);
        Assert.NotNull(viewer.Playback.CurrentPlayer);
    }

    // The file goes while the connection stays up, so only the failed stream can say so. The proxy answers the player
    // after raising, and by then the session must have ended: this is the order the false-watched guarantee rests on.
    [Fact]
    public async Task AStreamThatFails_EndsTheSessionBeforeThePlayerHearsOfIt()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        var file = await world.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.Playback.PlayAsync(file, fromStart: true, Ct);
        File.Delete(Path.Combine(Path.GetDirectoryName(world.Paths.Database)!, "library", "Movie.mkv"));
        var reasons = new List<ApiErrorCode>();
        viewer.Host.GaveUp += reasons.Add;

        using var player = new HttpClient();
        using var answer = await player.GetAsync(viewer.Player.Locator, HttpCompletionOption.ResponseHeadersRead, Ct);

        Assert.Equal(System.Net.HttpStatusCode.BadGateway, answer.StatusCode);
        Assert.Equal([ApiErrorCode.FileMissing], reasons);
        Assert.Null(viewer.Playback.CurrentPlayer);
        Assert.Contains(viewer.Hub.Recent, entry => entry.Message.StartsWith("File missing", StringComparison.Ordinal));
        Assert.Equal(ConnectionState.Connected, viewer.Monitor.State);
    }

    [Fact]
    public async Task Stopping_ClosesThePlayerWhileTheProxyStillWorks()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world);
        var file = await world.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.Playback.PlayAsync(file, fromStart: true, Ct);
        var proxy = viewer.Services.GetRequiredService<StreamProxy>();
        var proxyUp = false;
        viewer.Player.OnClose = () =>
        {
            try
            {
                proxy.StartAsync().GetAwaiter().GetResult();
                proxyUp = true;
            }
            catch (StreamUnavailableException)
            {
                proxyUp = false;
            }
        };

        await viewer.StopAsync();

        Assert.True(proxyUp);
        Assert.True(viewer.Player.Closed.Task.IsCompleted);
    }

    [Fact]
    public async Task Stopping_SavesThePositionForTheServer()
    {
        await using var world = new SharingWorld();
        await using var viewer = await Viewer.JoinAsync(world, appLink: true); // the app's own client and monitor clock
        var file = await world.AddLongMovieAsync();
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.Playback.PlayAsync(file, fromStart: true, Ct);
        viewer.Player.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1000)));
        viewer.Player.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(115)));
        var progress = world.Services.GetRequiredService<ProgressStore>();

        await viewer.StopAsync();
        await viewer.Services.GetRequiredService<ProgressOutbox>().DisposeAsync();

        var account = world.Services.GetRequiredService<AccountStore>().All().Single(a => a.Name == "Sam");
        Assert.Equal(115, progress.Get(account.Id, file)?.PositionS);
    }

    [Fact]
    public async Task Replaced_TheLibraryStopsListening()
    {
        await using var world = new SharingWorld();
        var viewer = await Viewer.JoinAsync(world);
        var library = viewer.Services.GetRequiredService<RemoteLibrary>();
        var monitor = viewer.Monitor;
        var changes = 0;
        library.Changed += () => changes++;
        viewer.Host.Start();
        await viewer.ConnectedAsync();
        await viewer.DisposeAsync();
        changes = 0;

        monitor.Report(ConnectionEvent.Listening);
        monitor.Report(ConnectionEvent.Unreachable);
        monitor.Report(ConnectionEvent.Listening);

        Assert.Equal(0, changes);
    }
}
