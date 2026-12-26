using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Server;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>
/// The real composition on a temp data folder and a free port, listening on loopback only so no firewall prompt comes
/// up. The Run key, the sleep state and the network are all stand-ins, so a test leaves nothing on the PC.
/// </summary>
internal sealed class SharingWorld : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-sharing-").FullName;
    private readonly List<IDisposable> _disposables = [];

    public SharingWorld()
    {
        Services = Composition.Build(Paths, services =>
        {
            services.AddSingleton(_ => new HttpClient(new NoNetwork()));
            services.AddSingleton(sp => new Connectivity(
                _ => Task.FromResult(false), TimeProvider.System, sp.GetRequiredService<ActivityHub>()));
            services.AddSingleton<IRunKey>(RunKey);
            services.AddSingleton<IFirewall>(Firewall);
            services.AddSingleton<ISleepBlocker>(Sleep);
            services.AddSingleton(sp => new SharingController(
                sp.GetRequiredService<SettingsStore>(),
                sp.GetRequiredService<CertificateStore>(),
                sp.GetRequiredService<InviteStore>(),
                sp.GetRequiredService<StreamRegistry>(),
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<ViewerSearches>(),
                () =>
                {
                    Interlocked.Increment(ref _serversBuilt);
                    return ServerFailure is { } failure ? throw failure : sp.GetRequiredService<SharingServer>();
                },
                () =>
                {
                    NetworkHangs?.Wait();
                    return NetworkFailure is { } failure ? throw failure : OnPublicNetwork;
                },
                loopbackOnly: true,
                localAddresses: () => LocalAddresses,
                onPublicNetwork: _ => ConnectionsArePublic,
                time: Clock));
        });
        Settings.Update(s => s with { Sharing = s.Sharing with { Port = Port } });
    }

    private int _serversBuilt;

    public int ServersBuilt => Volatile.Read(ref _serversBuilt);

    public int Port { get; } = FreePort();

    public bool OnPublicNetwork { get; set; }

    /// <summary>What Windows says about the network a connection arrives on. Null when it won't say.</summary>
    public bool? ConnectionsArePublic { get; set; } = false;

    /// <summary>This PC's addresses on its networks, as the app would read them. None unless a test says.</summary>
    public IReadOnlyList<string> LocalAddresses { get; set; } = [];

    /// <summary>Holds the network check until set.</summary>
    public ManualResetEventSlim? NetworkHangs { get; set; }

    /// <summary>The clock of the sharing controller's waits. Read when the controller is first asked for.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>What the network check throws, when set.</summary>
    public Exception? NetworkFailure { get; set; }

    /// <summary>What building the server throws, when set: a failure that has nothing to do with binding.</summary>
    public Exception? ServerFailure { get; set; }

    public FakeRunKey RunKey { get; } = new();

    public FakeSleepBlocker Sleep { get; } = new();

    public FakeFirewall Firewall { get; } = new();

    public ServiceProvider Services { get; }

    public DataPaths Paths => new(Path.Combine(_dir, "library.db"), Path.Combine(_dir, "settings.json"), Path.Combine(_dir, "images"));

    public SettingsStore Settings => Services.GetRequiredService<SettingsStore>();

    public SharingController Sharing => Services.GetRequiredService<SharingController>();

    public StreamRegistry Streams => Services.GetRequiredService<StreamRegistry>();

    public ActivityHub Hub => Services.GetRequiredService<ActivityHub>();

    public AccountService Accounts => Services.GetRequiredService<AccountService>();

    public ViewerSearches Searches => Services.GetRequiredService<ViewerSearches>();

    public Uri Ping => new($"https://127.0.0.1:{Port}/api/v1/ping");

    /// <summary>The SHA-256 of the certificate the last request through <see cref="TlsClient"/> saw.</summary>
    public string? ServedFingerprint { get; private set; }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void OpenDatabase() => Services.GetRequiredService<LibraryDatabase>().Open().Dispose();

    /// <summary>A library folder with nothing in it.</summary>
    /// <returns>The folder's id.</returns>
    public int AddFolder(string name) =>
        Services.GetRequiredService<FolderStore>().Add(Directory.CreateDirectory(Path.Combine(_dir, "library", name)).FullName).Id;

    public void SetSharing(Func<SharingSettings, SharingSettings> change) =>
        Settings.Update(s => s with { Sharing = change(s.Sharing) });

    public async Task AssertRefusedAsync()
    {
        var at = new IPEndPoint(IPAddress.Loopback, Port);
        var thrown = await Assert.ThrowsAnyAsync<SocketException>(async () =>
        {
            await using var connected = await FastRefusal.ConnectAsync(at, TestContext.Current.CancellationToken);
        });
        Assert.Equal(SocketError.ConnectionRefused, thrown.SocketErrorCode);
    }

    public HttpClient TlsClient()
    {
#pragma warning disable MA0039, CA5359 // The certificate is self-signed, and these tests read it instead of pinning it.
        var client = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                ServedFingerprint = certificate!.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
                return true;
            },
        });
#pragma warning restore MA0039, CA5359
        _disposables.Add(client);
        return client;
    }

    public async Task<PingReply> PingAsync()
    {
        var reply = await TlsClient().GetFromJsonAsync<PingReply>(Ping, ApiJson.Options, TestContext.Current.CancellationToken);
        return reply!;
    }

    /// <summary>A person with a device, signed in as a real client would be.</summary>
    public IssuedDevice NewDevice(string name = "Anna")
    {
        var account = Services.GetRequiredService<AccountService>().AddPerson(name, null);
        return Services.GetRequiredService<DeviceStore>().Issue(account.Id, "Phone", "198.51.100.1");
    }

    /// <summary>A stream in the registry with nothing behind it, for what only counts them.</summary>
    public StreamLease OpenStream(bool isDownload = false, string? quality = null)
    {
        var device = NewDevice().Device;
        var accounts = Services.GetRequiredService<AccountStore>();
        var account = accounts.Get(device.UserId)!;
        var who = new RequestViewer(accounts.ViewerOf(account), account, device);
        var lease = Streams.Open(
            who, new ReachableFile(1, 1, "unused", "Movie.mkv", "Movie", null, null, false), CancellationToken.None, out _, isDownload, quality);
        _disposables.Add(lease);
        return lease;
    }

    /// <summary>A movie far bigger than a socket holds, so its stream stays open until something ends it.</summary>
    /// <returns>The file's id.</returns>
    public async Task<int> AddLongMovieAsync()
    {
        var path = Directory.CreateDirectory(Path.Combine(_dir, "library")).FullName;
        await using (var movie = File.Create(Path.Combine(path, "Movie.mkv"))) movie.SetLength(256L * 1024 * 1024);

        var folder = Services.GetRequiredService<FolderStore>().Add(path);
        await Services.GetRequiredService<LibraryScanner>().ScanAsync(folder, TestContext.Current.CancellationToken);
        var titles = Services.GetRequiredService<TitleStore>();
        var titleId = titles.Upsert(new TitleDetails(1, TitleKind.Movie, "Movie", 2020, null, "About.", 7.0, "/poster.jpg", 100, []));
        var file = Services.GetRequiredService<FileStore>().ByFolder(folder.Id).Single();
        Assert.True(new MatchStore(Services.GetRequiredService<LibraryDatabase>()).SetMatch(file.Id, titleId, titles.EpisodeIds(titleId, []), 1.0, "auto"));
        // As the app does after a scan: the sharing server keeps part of the library between requests until told.
        Services.GetRequiredService<LocalLibrary>().NotifyChanged();
        return file.Id;
    }

    /// <summary>Opens a long response and leaves it open.</summary>
    public async Task<Stream> OpenBodyAsync(string route, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"https://127.0.0.1:{Port}{route}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await TlsClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        _disposables.Add(response);
        return await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Streams.CloseAll();
        await Sharing.StopForExitAsync();
        foreach (var disposable in _disposables) disposable.Dispose();
        await Services.DisposeAsync();

        // Pooled connections keep library.db open, and a request may still be finishing.
        for (var attempt = 1; ; attempt++)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_dir, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(20);
            }
        }
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("Tests don't use the network.");
    }

    /// <summary>Says whether the PC is held awake, and leaves the real power state alone.</summary>
    public sealed class FakeSleepBlocker : ISleepBlocker
    {
        private volatile bool _held;

        public bool Held => _held;

        public void Hold() => _held = true;

        public void Release() => _held = false;
    }
}

/// <summary>Stands in for the HKCU Run key, so no test writes to the registry.</summary>
/// <summary>A firewall that keeps its state in memory: <see cref="AllowAsync"/> sets it as the netsh commands would.</summary>
internal sealed class FakeFirewall : IFirewall
{
    public FirewallState? State { get; set; } = new(FirewallAccess.Allowed, FirewallAccess.NoRule);

    /// <summary>What the owner answers to Windows' consent prompt.</summary>
    public bool Consents { get; set; } = true;

    public Exception? Failure { get; set; }

    public List<bool> Allowed { get; } = [];

    public int SettingsOpened { get; private set; }

    public FirewallState? Read() => State;

    public Task<bool> AllowAsync(bool publicToo)
    {
        Allowed.Add(publicToo);
        if (Failure is { } failure) return Task.FromException<bool>(failure);
        if (!Consents) return Task.FromResult(false);
        State = new FirewallState(FirewallAccess.Allowed, publicToo ? FirewallAccess.Allowed : FirewallAccess.NoRule);
        return Task.FromResult(true);
    }

    public void OpenSettings() => SettingsOpened++;
}

internal sealed class FakeRunKey : IRunKey
{
    public string? Command { get; private set; }

    public bool Refuses { get; set; }

    public void Set(string? command)
    {
        if (Refuses) throw new UnauthorizedAccessException("The key is locked.");
        Command = command;
    }
}

/// <summary>A reason a test switches by hand.</summary>
internal sealed class FakeTrayReason : ITrayReason
{
    public event Action? Changed;

    public bool Applies { get; private set; }

    public string Status { get; set; } = "Busy";

    public string? QuitQuestion { get; set; }

    public bool ShowsWhenOver { get; set; }

    public void Set(bool applies)
    {
        Applies = applies;
        Changed?.Invoke();
    }
}
