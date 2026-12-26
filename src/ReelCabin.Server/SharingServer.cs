using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Party;
using ReelCabin.Core.Remote;
using ReelCabin.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HttpProtocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols;
using ListenOptions = Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions;

namespace ReelCabin.Server;

public sealed record SharingOptions(int Port, X509Certificate2 Certificate)
{
    /// <summary>For tests: only this PC can connect, and so Windows Firewall has nothing to ask about.</summary>
    public bool LoopbackOnly { get; init; }

    /// <summary>
    /// One address's share of the connections, so a stranger can't hold them all. A family behind one router counts as
    /// one address, and one busy device can peak near 15, and a refused connection reads to a viewer as a dead server, so
    /// this leaves room for several devices. A stranger would need 4 addresses to fill the server.
    /// </summary>
    public int ConnectionsPerAddress { get; init; } = 64;

    /// <summary>
    /// Whether to turn away what arrives on an address of this PC's own: connections, and discovery probes from that
    /// address's network. Asked as each one arrives, on a server thread.
    /// </summary>
    public Func<IPAddress, bool> Refuses { get; init; } = _ => false;

    /// <summary>The library's name, which discovery gives out while a new device is expected.</summary>
    public string ServerName { get; init; } = "";

    /// <summary>The hosts and ports a new device is told to connect to, asked for as each one joins.</summary>
    public Func<IReadOnlyList<string>> Addresses { get; init; } = () => [];

    /// <summary>
    /// The UDP port that answers <see cref="Discovery"/>, or 0 for any free one. The app asks for
    /// <see cref="Discovery.Port"/>. With <see cref="LoopbackOnly"/> this is ignored and any free one is taken.
    /// </summary>
    public int DiscoveryPort { get; init; }
}

public sealed class PortInUseException(int port, Exception innerException) : Exception($"Port {port} is in use.", innerException)
{
    public int Port { get; } = port;
}

/// <summary>Who the server tells a new device it is.</summary>
/// <param name="Fingerprint">The SHA-256 of the certificate it serves.</param>
/// <param name="Addresses">Where to connect to it, asked for as each device joins.</param>
/// <param name="IsNearby">Whether a caller's address is near enough to join with a code.</param>
public sealed record ServerIdentity(
    string Name, string Fingerprint, Func<IReadOnlyList<string>> Addresses, Func<IPAddress, bool> IsNearby);

/// <summary>
/// The HTTPS server inside the desktop app. It listens only between <see cref="StartAsync"/> and <see cref="StopAsync"/>.
/// </summary>
/// <param name="parties">The watch-together rooms. Every one ends when the server stops.</param>
/// <param name="logs">Where the host's warnings and errors go, or null for nowhere.</param>
/// <param name="time">The clock, or null for the real one.</param>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
public sealed class SharingServer(
    AccountService service, AccountStore accounts, DeviceStore devices, SharedLibrary library, StreamRegistry streams, SharingLog log,
    PairingCodes pairing, InviteStore invites, PartyHub parties, ILoggerProvider? logs = null, TimeProvider? time = null)
{
    private const int MaxBodyBytes = 64 * 1024;
    private const int MaxConnections = 256;
    private const string Api = "/api/v1";

    // Kestrel cuts whatever is still open after this, so a stuck client can't hold up closing the app.
    internal static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    // Shorter than Kestrel's defaults, which let a silent connection sit for minutes. Neither touches a response in progress.
    private static readonly TimeSpan IdleConnectionLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HeadersLimit = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private WebApplication? _app;
    private DiscoveryResponder? _discovery;
    private int _partyRecheckQueued;
    private readonly Lock _partyGate = new();
    private Task _partyChecks = Task.CompletedTask;
    private StreamWatch? _watch;
    private QualitySessions? _quality;
    private SmallerCopies? _copies;

    /// <summary>The UDP port discovery answers on, or null while stopped or when it couldn't be bound.</summary>
    public int? DiscoveryPort => Volatile.Read(ref _discovery)?.Port;

    public bool IsRunning => Volatile.Read(ref _app) is not null;

    /// <exception cref="PortInUseException">Something else holds the port.</exception>
    /// <exception cref="InvalidOperationException">The server is already running.</exception>
    public async Task StartAsync(SharingOptions options, CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_app is not null) throw new InvalidOperationException("The server is already running.");

            var app = BuildHost(options);
            try
            {
                await app.StartAsync(ct);
            }
            catch (Exception e)
            {
                await app.DisposeAsync();
                if (e is IOException { InnerException: AddressInUseException }) throw new PortInUseException(options.Port, e);
                throw;
            }

            Volatile.Write(ref _app, app);
            await StartDiscoveryAsync(options);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_app is not { } app) return;

            Volatile.Write(ref _app, null);
            // A code shown now could never be typed anywhere.
            pairing.StopAll();
            if (_discovery is { } discovery)
            {
                Volatile.Write(ref _discovery, null);
                await discovery.DisposeAsync();
            }

            using var timeout = new CancellationTokenSource(StopTimeout, _time);
            try
            {
                await app.StopAsync(timeout.Token);
            }
            finally
            {
                await app.DisposeAsync();
                // A re-check queued by a change just before the stop still reads the library, and once stopped nothing
                // of the server should. A conversion likewise has to let go of its process and files. Both share the stop's
                // limit, past which the stop goes on and leaves them running.
                Task partyChecks;
                lock (_partyGate) partyChecks = _partyChecks;
                var checks = Volatile.Read(ref _watch) is { } watch
                    ? Task.WhenAll(watch.Settled, partyChecks)
                    : partyChecks;
                var conversions = Volatile.Read(ref _quality)?.Settled ?? Task.CompletedTask;
                var copying = Volatile.Read(ref _copies)?.Settled ?? Task.CompletedTask;
                await Task.WhenAll(checks, conversions, copying).WaitAsync(timeout.Token).ConfigureAwait(
                    ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                // The stop-time clears run before Kestrel drains open requests, and one of those can keep the base again
                // or open a room.
                library.Owner.ForgetSnapshot();
                parties.EndAll();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// Maps every route. Anything not public lands in the authenticated group, and the fallback there answers whatever
    /// no route matched, so a stranger learns nothing about what exists.
    /// </summary>
    public void MapTo(WebApplication app, ServerIdentity identity)
    {
        app.Use(AnswerBadBodies);

        Public.Map(app.MapGroup(Api), service, accounts);
        Endpoints.Pairing.Map(app.MapGroup(Api), pairing, identity, accounts, invites, log);

        var auth = new DeviceAuth(devices, accounts, log, _time);
        var authenticated = app.MapGroup("").AddEndpointFilter(auth).WithMetadata(auth);
        var api = authenticated.MapGroup(Api);
        Session.Map(api, service, accounts, _time);
        Library.Map(api, library);
        Collections.Map(api, library);
        Search.Map(api, library, _time);

        var watch = new StreamWatch(streams, service, accounts, devices, library);
        Volatile.Write(ref _watch, watch);
        var slots = new ConversionSlots();
        var quality = new QualitySessions(library.Quality, streams, service, slots, _time);
        Volatile.Write(ref _quality, quality);
        var copies = new SmallerCopies(streams, service, slots, _time);
        Volatile.Write(ref _copies, copies);
        Playback.Map(api, library, streams, watch, log, quality);
        Quality.Map(api, library, streams, watch, quality, _time);
        Smaller.Map(api, library, streams, watch, quality, copies);
        Extras.Map(api, library);
        MediaInfo.Map(api, library, _time);
        var events = new EventHub(service, streams, library.Owner, parties, _time);
        Events.Map(api, events, watch, app.Lifetime.ApplicationStopping);
        Parties.Map(api, parties);
        // Not started by hand here: a start that fails on the port would leave these listening to the events for good.
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            watch.Start();
            quality.Start();
            copies.Start();
            events.Start();
            WatchParties();
            streams.Started += LogStarted;
            _ = library.Prefetch?.KeepAsync(app.Lifetime.ApplicationStopping);
        });
        // Kestrel waits for open requests while it stops, and a stream would use up the whole timeout.
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            streams.Started -= LogStarted;
            UnwatchParties();
            events.Dispose();
            watch.Dispose();
            streams.CloseAll();
            quality.Dispose();
            copies.Dispose();
            parties.EndAll();
        });

        authenticated.MapFallback("{*path}", () => ApiResults.Error(ApiErrorCode.NotFound));
    }

    private async Task StartDiscoveryAsync(SharingOptions options)
    {
        var fingerprint = CertificateStore.Fingerprint(options.Certificate);
        var discovery = new DiscoveryResponder(
            // The name goes out only while the owner is waiting for a device: the default one holds a Windows user name.
            () => (options.Port, fingerprint, pairing.Active is null ? null : options.ServerName),
            options.LoopbackOnly ? IPAddress.IsLoopback : DiscoveryResponder.OnAcceptedNetwork(_time, options.Refuses),
            _time);
        var bound = options.LoopbackOnly
            ? discovery.TryStart(IPAddress.Loopback, 0)
            : discovery.TryStart(IPAddress.Any, options.DiscoveryPort);
        if (bound) Volatile.Write(ref _discovery, discovery);
        else await discovery.DisposeAsync();
    }

    // A member whose token dies or whose access goes leaves the room at once, so the others stop waiting for them.
    private void WatchParties()
    {
        service.AccountClosed += parties.RemoveAccount;
        service.DeviceSignedOut += parties.RemoveDevice;
        service.AccessChanged += OnPartyAccessChanged;
        library.Owner.ContentChanged += RecheckPartiesSoon;
    }

    private void UnwatchParties()
    {
        service.AccountClosed -= parties.RemoveAccount;
        service.DeviceSignedOut -= parties.RemoveDevice;
        service.AccessChanged -= OnPartyAccessChanged;
        library.Owner.ContentChanged -= RecheckPartiesSoon;
    }

    // Read afresh: the viewer a member last called with holds the folders as they were. Only that account's members are
    // checked, so this runs where the change came from.
    private void OnPartyAccessChanged(int userId)
    {
        if (accounts.Get(userId) is { Disabled: false } account) parties.RemoveUnreachable(accounts.ViewerOf(account));
        else parties.RemoveAccount(userId);
    }

    // A library edit can come from the UI thread and in bursts, and can take any member's file away, so the recheck runs
    // on the pool and the edits pile up into one.
    private void RecheckPartiesSoon()
    {
        if (Interlocked.Exchange(ref _partyRecheckQueued, 1) == 1) return;

        var check = Task.Run(() =>
        {
            // Cleared first: an edit arriving during the check must get a check of its own.
            Volatile.Write(ref _partyRecheckQueued, 0);
            parties.RemoveUnreachable();
        });
        lock (_partyGate) _partyChecks = _partyChecks.IsCompleted ? check : Task.WhenAll(_partyChecks, check);
    }

    // Once a day per title: a token cycling through files could otherwise push everything else out of the capped log.
    private void LogStarted(StreamSession session) => log.AddOncePerDay(SharingEvent.StartedWatching, session.UserId, session.Title);

    // Kestrel enforces the limit as a body is read, which a chunked body needs. A declared length can be refused at once.
    private static async Task AnswerBadBodies(HttpContext context, RequestDelegate next)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            await ApiResults.Error(ApiErrorCode.TooLarge).ExecuteAsync(context);
            return;
        }

        try
        {
            await next(context);
        }
        catch (BadHttpRequestException e) when (!context.Response.HasStarted)
        {
            var code = e.StatusCode == StatusCodes.Status413PayloadTooLarge ? ApiErrorCode.TooLarge : ApiErrorCode.BadRequest;
            await ApiResults.Error(code).ExecuteAsync(context);
        }
    }

    private WebApplication BuildHost(SharingOptions options)
    {
        // The empty builder reads no appsettings, environment variables or command line, so nothing beside the app can
        // add a listener or turn request logging on.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddRoutingCore();
        // Below Warning, ASP.NET logs each request's path and query string.
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        if (logs is not null) builder.Logging.AddProvider(logs);

        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = MaxBodyBytes;
            kestrel.Limits.MaxConcurrentConnections = MaxConnections;
            kestrel.Limits.KeepAliveTimeout = IdleConnectionLimit;
            kestrel.Limits.RequestHeadersTimeout = HeadersLimit;
            var perAddress = new ConnectionLimit(options.ConnectionsPerAddress);
            var accepted = new LocalAddressCheck(options.Refuses);
            void Configure(ListenOptions listen)
            {
                // The client speaks HTTP/1.1 only, so nothing else is offered.
                listen.Protocols = HttpProtocols.Http1;

                // Ahead of TLS, so a refused connection costs no handshake.
                listen.Use(accepted.Wrap);
                listen.Use(perAddress.Wrap);
                listen.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificate = options.Certificate,
                    SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                });
            }

            if (options.LoopbackOnly) kestrel.Listen(IPAddress.Loopback, options.Port, Configure);
            else kestrel.ListenAnyIP(options.Port, Configure);
        });

        var app = builder.Build();
        // A private address, or one on a subnet of this PC's own where the network hands out public ones.
        var onThisNetwork = DiscoveryResponder.OnThisNetwork(_time);
        MapTo(app, new ServerIdentity(
            options.ServerName, CertificateStore.Fingerprint(options.Certificate), options.Addresses,
            address => LocalNetwork.IsPrivate(address) || onThisNetwork(address)));
        return app;
    }
}
