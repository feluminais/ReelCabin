using System.Collections.Concurrent;
using System.Net;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>A saved address that stopped working, and the client finding the server again on the network.</summary>
public sealed class AddressRecoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Nobody() => $"127.0.0.1:{ServerFixture.FreePort()}";

    private static ServerEndpoint Saved(LiveServer server, params string[] addresses) => new("Library", addresses, server.Fingerprint);

    private static ApiClient Client(ServerEndpoint endpoint, IServerLocator locator, ConcurrentQueue<ConnectionEvent> reports, LiveServer server) =>
        new(endpoint, () => server.Phone.Token, reports.Enqueue, locator: locator);

    // For a saved address on a ClosedPort: refused at once instead of after 2 s.
    private static ApiClient FastClient(
        ServerEndpoint endpoint, IServerLocator locator, ConcurrentQueue<ConnectionEvent> reports, LiveServer server) =>
        new(endpoint, () => server.Phone.Token, reports.Enqueue, locator: locator)
        {
            Connect = FastRefusal.ConnectAsync,
        };

    private static string At(LiveServer server) => $"127.0.0.1:{server.Port}";

    // ---- The client ----

    [Fact]
    public async Task AnotherServerAtTheOldAddress_IsPassedOver_WithoutCryingIdentity()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        await using var stranger = await LiveServer.StartAsync(Ct);
        var locator = new FakeLocator(At(server));
        var reports = new ConcurrentQueue<ConnectionEvent>();
        using var client = Client(Saved(server, At(stranger)), locator, reports, server);

        await client.GetAsync<PingReply>("ping", Ct);

        Assert.Equal([At(server)], locator.Remembered);
        Assert.DoesNotContain(ConnectionEvent.IdentityChanged, reports);
    }

    [Fact]
    public async Task WhenNothingBetterIsFound_AWrongCertificateStillSaysSo()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        await using var stranger = await LiveServer.StartAsync(Ct);
        var locator = new FakeLocator(At(stranger));
        var reports = new ConcurrentQueue<ConnectionEvent>();
        using var client = Client(Saved(server, At(stranger)), locator, reports, server);

        await Assert.ThrowsAsync<IdentityChangedException>(() => client.GetAsync<PingReply>("ping", Ct));

        Assert.Empty(locator.Remembered);
        Assert.Contains(ConnectionEvent.IdentityChanged, reports);
    }

    // Anyone on the network can answer a probe with this server's fingerprint, which is no secret.
    [Fact]
    public async Task AFoundAddressWithAWrongCertificate_ProvesNothing()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        await using var stranger = await LiveServer.StartAsync(Ct);
        var locator = new FakeLocator(At(stranger));
        var reports = new ConcurrentQueue<ConnectionEvent>();
        using var nobody = new ClosedPort();
        using var client = FastClient(Saved(server, nobody.Address), locator, reports, server);

        await Assert.ThrowsAsync<ServerUnreachableException>(() => client.GetAsync<PingReply>("ping", Ct));

        Assert.Empty(locator.Remembered);
        Assert.Equal([ConnectionEvent.Unreachable], reports);
    }

    [Fact]
    public async Task ABlockingCall_LeavesAWrongCertificate_ToOneThatCanSearch()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        await using var stranger = await LiveServer.StartAsync(Ct);
        var locator = new FakeLocator(At(server));
        var reports = new ConcurrentQueue<ConnectionEvent>();
        using var client = Client(Saved(server, At(stranger)), locator, reports, server);

        Assert.Throws<ServerUnreachableException>(() => client.Get<PingReply>("ping"));

        Assert.Equal(0, locator.Searches);
        Assert.Equal([ConnectionEvent.Unreachable], reports);
    }

    [Fact]
    public async Task APost_ThatNeverReachedAServer_IsSentToTheFoundOne()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        var locator = new FakeLocator(At(server));
        using var nobody = new ClosedPort();
        using var client = FastClient(Saved(server, nobody.Address), locator, [], server);

        var reply = await client.SendAsync<SessionReply>(
            HttpMethod.Post, "sign-in", new SignInRequest { Name = "Sam", Password = ServerFixture.Password, DeviceName = "Laptop" }, Ct);

        Assert.Equal("Sam", reply.Name);
        Assert.Equal([At(server)], locator.Remembered);
    }

    [Fact]
    public async Task AWrite_ThatMayHaveArrived_IsNotSentAgain_ButARead_Is()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        using var certificate = server.Fixture.NewCertificate();
        var time = new FakeTimeProvider();
        await using var stuck = await FakeApi.StartAsync(certificate, FakeApi.HangAsync);
        var locator = new FakeLocator();
        using var client = new ApiClient(
            new ServerEndpoint("Library", [stuck.Address], CertificateStore.Fingerprint(certificate)), () => null, _ => { }, time, locator);

        var write = client.SendAsync(HttpMethod.Put, "files/1/watched", new WatchedRequest(true), Ct);
        await Wait.UntilAsync(() => stuck.Count("files/1/watched") == 1, TimeSpan.FromSeconds(30));
        time.Advance(TimeSpan.FromSeconds(11));
        await Assert.ThrowsAsync<ServerUnreachableException>(() => write);
        Assert.Equal(0, locator.Searches);

        var read = client.GetAsync<PingReply>("ping", Ct);
        await Wait.UntilAsync(() => stuck.Count("ping") == 1, TimeSpan.FromSeconds(30));
        time.Advance(TimeSpan.FromSeconds(11));
        await Assert.ThrowsAsync<ServerUnreachableException>(() => read);
        Assert.Equal(1, locator.Searches);
    }

    [Fact]
    public async Task ARefusal_FromTheSavedAddress_SearchesForNothing()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        var locator = new FakeLocator(At(server));
        using var client = Client(Saved(server, At(server)), locator, [], server);

        await Assert.ThrowsAsync<ApiException>(() => client.GetAsync<PingReply>("titles/999999", Ct));

        Assert.Equal(0, locator.Searches);
    }

    [Fact]
    public async Task TheMonitor_ConnectsThroughAFoundAddress()
    {
        await using var server = await LiveServer.StartAsync(Ct);
        ConnectionMonitor monitor = null!;
        using var nobody = new ClosedPort();
        using var client = new ApiClient(
            Saved(server, nobody.Address),
            () => server.Phone.Token,
            happened => monitor.Report(happened),
            locator: new FakeLocator(At(server)))
        {
            Connect = FastRefusal.ConnectAsync,
        };
        monitor = new ConnectionMonitor(client);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var running = monitor.RunAsync(stop.Token);
        await Wait.UntilAsync(() => monitor.State == ConnectionState.Connected, TimeSpan.FromSeconds(30));

        await stop.CancelAsync();
        await Task.WhenAny(running);
    }

    // ---- The search ----

    [Fact]
    public async Task TheLocator_AsksForItsServer_AtMostOnceInTenSeconds()
    {
        var time = new FakeTimeProvider();
        var finder = new CountingFinder("192.168.1.30:47880");
        var locator = new ServerLocator(finder, new string('a', 64), _ => { }, time);

        var first = await locator.LocateAsync(Ct);
        var second = await locator.LocateAsync(Ct);
        time.Advance(TimeSpan.FromSeconds(10));
        await locator.LocateAsync(Ct);

        Assert.Equal(["192.168.1.30:47880"], first);
        Assert.Equal(first, second);
        Assert.Equal(2, finder.Asked.Count);
        Assert.All(finder.Asked, asked => Assert.Equal(new string('a', 64), asked));
    }

    // ---- What is saved ----

    [Fact]
    public void Remember_PutsTheAddressFirst_KeepsEight_AndTouchesNothingElse()
    {
        using var folder = new TempSettings();
        var print = new string('a', 64);
        var addresses = Enumerable.Range(1, 8).Select(n => $"10.0.0.{n}:47880").ToArray();
        folder.Settings.Update(s => s with
        {
            Connection = new StoredConnection(new ServerEndpoint("Library", addresses, print), "Sam", "Laptop", null),
        });

        ConnectionAddresses.Remember(folder.Settings, print.ToUpperInvariant(), "192.168.1.30:47880");
        ConnectionAddresses.Remember(folder.Settings, print, "10.0.0.5:47880");

        var saved = folder.Settings.Load().Connection!;
        Assert.Equal(8, saved.Endpoint.Addresses.Count);
        Assert.Equal(["10.0.0.5:47880", "192.168.1.30:47880", "10.0.0.1:47880"], saved.Endpoint.Addresses.Take(3));
        // A sign-out stays a sign-out.
        Assert.Null(saved.ProtectedToken);
        Assert.Equal(("Sam", "Laptop"), (saved.AccountName, saved.DeviceName));
    }

    [Fact]
    public void Remember_AnotherServersAddress_IsIgnored()
    {
        using var folder = new TempSettings();
        ConnectionAddresses.Remember(folder.Settings, new string('a', 64), "192.168.1.30:47880");
        Assert.Null(folder.Settings.Load().Connection);

        folder.Settings.Update(s => s with
        {
            Connection = new StoredConnection(new ServerEndpoint("Library", ["10.0.0.1:47880"], new string('a', 64)), "Sam", "Laptop", "blob"),
        });
        ConnectionAddresses.Remember(folder.Settings, new string('b', 64), "192.168.1.30:47880");

        Assert.Equal(["10.0.0.1:47880"], folder.Settings.Load().Connection!.Endpoint.Addresses);
    }

    private sealed class FakeLocator(params string[] found) : IServerLocator
    {
        public int Searches { get; private set; }

        public List<string> Remembered { get; } = [];

        public Task<IReadOnlyList<string>> LocateAsync(CancellationToken ct)
        {
            Searches++;
            return Task.FromResult<IReadOnlyList<string>>(found);
        }

        public void Reached(string address) => Remembered.Add(address);
    }

    private sealed class CountingFinder(string address) : IServerFinder
    {
        public List<string?> Asked { get; } = [];

        public Task<IReadOnlyList<FoundServer>> FindAsync(string? fingerprint, CancellationToken ct)
        {
            Asked.Add(fingerprint);
            return Task.FromResult<IReadOnlyList<FoundServer>>([new FoundServer(address, fingerprint!, null, ApiVersion.Current)]);
        }
    }

    private sealed class TempSettings : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-addresses-").FullName;

        public TempSettings() => Settings = new SettingsStore(Path.Combine(_dir, "settings.json"));

        public SettingsStore Settings { get; }

        public void Dispose() => Directory.Delete(_dir, recursive: true);
    }

    // On the handler's own connect, so a saved address that a real refused connect rules out, and the search after it,
    // stay covered.
    [Collection(RealTime.Name)]
    public sealed class RealConnect
    {
        [Fact]
        public async Task ADeadSavedAddress_IsFoundByDiscovery_AndRemembered()
        {
            await using var server = await LiveServer.StartAsync(Ct);
            var reached = new List<string>();
            var finder = new ServerFinder(
                () => [new IPEndPoint(IPAddress.Loopback, server.Fixture.Server.DiscoveryPort!.Value)], TimeSpan.FromMilliseconds(700));
            var reports = new ConcurrentQueue<ConnectionEvent>();
            using var client = Client(Saved(server, Nobody()), new ServerLocator(finder, server.Fingerprint, reached.Add), reports, server);

            await client.GetAsync<PingReply>("ping", Ct);

            Assert.Equal([At(server)], reached);
            // The found address now goes first, for a caller that can't search too.
            client.Get<PingReply>("ping");
            Assert.DoesNotContain(ConnectionEvent.Unreachable, reports);
        }
    }
}
