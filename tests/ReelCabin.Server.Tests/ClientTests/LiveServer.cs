using ReelCabin.Core.Accounts;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>The real server on a real TLS socket, with one signed-in viewer, for a client that needs the whole way through.</summary>
internal sealed class LiveServer : IAsyncDisposable
{
    private readonly SharingOptions _options;
    private LibraryFolder? _folder;
    private int _lastTmdbId = 100;

    private LiveServer(ServerFixture fixture, SharingOptions options)
    {
        Fixture = fixture;
        _options = options;
        Port = options.Port;
        Fingerprint = CertificateStore.Fingerprint(fixture.NewCertificate());
    }

    public ServerFixture Fixture { get; }

    public int Port { get; }

    public string Fingerprint { get; }

    public Account Sam { get; private set; } = null!;

    public IssuedDevice Phone { get; private set; } = null!;

    public string OwnerName => Fixture.Accounts.Get(LibraryDatabase.OwnerId)!.Name;

    public static async Task<LiveServer> StartAsync(CancellationToken ct)
    {
        var fixture = new ServerFixture();
        var started = await fixture.StartOnFreePortAsync(
            free => new SharingOptions(free, fixture.NewCertificate()) { LoopbackOnly = true }, ct);
        var live = new LiveServer(fixture, started) { Sam = fixture.NewPerson("Sam") };
        live.Phone = fixture.Join(live.Sam);
        return live;
    }

    /// <summary>Stops and starts it on the same address, as when its PC restarts.</summary>
    public async Task RestartAsync(CancellationToken ct)
    {
        await Fixture.Server.StopAsync();
        await Fixture.Server.StartAsync(_options, ct);
    }

    public ApiClient NewClient() =>
        new(new ServerEndpoint("Library", [$"127.0.0.1:{Port}"], Fingerprint), () => Phone.Token, _ => { });

    /// <summary>Adds a film of this many bytes. The file is sparse, so a big one costs nothing.</summary>
    public async Task<(int Id, string Path)> AddFilmAsync(string fileName, long bytes)
    {
        _folder ??= Fixture.AddFolder("films");
        var id = await Fixture.AddFileAsync(_folder, fileName, Fixture.Movie("Heat", ++_lastTmdbId));
        var path = Path.Combine(_folder.Path, fileName);
        await using var file = File.OpenWrite(path);
        file.SetLength(bytes);
        return (id, path);
    }

    public ValueTask DisposeAsync() => Fixture.DisposeAsync();
}
