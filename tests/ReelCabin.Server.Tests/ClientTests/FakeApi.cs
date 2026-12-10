using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HttpProtocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols;
using ListenOptions = Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>
/// A TLS socket that answers however a test says, for what the real server won't do on demand: hang, go quiet, lie about
/// its version. It listens on both loopback addresses, so a test can reach it by name or by either address.
/// </summary>
internal sealed class FakeApi : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Socket[] _sockets;
    private bool _disposed;

    private FakeApi(WebApplication app, int port, Socket[] sockets)
    {
        _app = app;
        Port = port;
        _sockets = sockets;
    }

    public int Port { get; }

    public string Address => $"127.0.0.1:{Port}";

    /// <summary>Path and query of every request, in order.</summary>
    public ConcurrentQueue<string> Urls { get; } = new();

    /// <summary>The Authorization header of every request, empty where there was none.</summary>
    public ConcurrentQueue<string> Authorizations { get; } = new();

    public int Count(string route) => Urls.Count(url => url == "/api/v1/" + route);

    /// <param name="certificate">What it answers TLS with.</param>
    /// <param name="answer">Answers every request.</param>
    /// <param name="port">The old port of a server this one restarts, or null for one nobody holds.</param>
    public static async Task<FakeApi> StartAsync(X509Certificate2 certificate, RequestDelegate answer, int? port = null)
    {
        // Bound here and handed to Kestrel still bound, so nothing can take the port between choosing and listening.
        var sockets = port is null ? BindBothLoopbacks() : [];
        var chosen = port ?? ((IPEndPoint)sockets[0].LocalEndPoint!).Port;
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddRoutingCore();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            void Configure(ListenOptions listen)
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificate = certificate });
            }

            if (port is { } old) kestrel.ListenLocalhost(old, Configure);
            foreach (var socket in sockets) kestrel.ListenHandle((ulong)socket.Handle, Configure);
        });

        var app = builder.Build();
        var fake = new FakeApi(app, chosen, sockets);
        app.Run(context =>
        {
            fake.Urls.Enqueue(context.Request.Path + context.Request.QueryString);
            fake.Authorizations.Enqueue(context.Request.Headers.Authorization.ToString());
            return answer(context);
        });
        try
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
        }
        catch
        {
            foreach (var socket in sockets) socket.Dispose();
            throw;
        }

        return fake;
    }

    // The same port on both loopback addresses, so the server can be reached by name as well.
    private static Socket[] BindBothLoopbacks()
    {
        var v4 = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        v4.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var v6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            v6.Bind(new IPEndPoint(IPAddress.IPv6Loopback, ((IPEndPoint)v4.LocalEndPoint!).Port));
            return [v4, v6];
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            // Taken on ::1 only. The IPv4 port stays held while another pair is chosen, so that pair gets another port.
            v6.Dispose();
            using (v4) return BindBothLoopbacks();
        }
    }

    /// <summary>A server of this API version: ping answers, and anything else is left to <paramref name="events"/>.</summary>
    public static Task<FakeApi> ForEventsAsync(X509Certificate2 certificate, Func<HttpContext, Task> events, int version = ApiVersion.Current, int? port = null) =>
        StartAsync(
            certificate,
            context => context.Request.Path.Value!.EndsWith("/ping", StringComparison.Ordinal)
                ? Results.Json(new PingReply(version), ApiJson.Options).ExecuteAsync(context)
                : events(context),
            port);

    /// <summary>Sends the headers now, as the real events route does.</summary>
    public static Task OpenEventsAsync(HttpContext context)
    {
        context.Response.StatusCode = (int)HttpStatusCode.OK;
        context.Response.ContentType = "text/event-stream";
        return context.Response.Body.FlushAsync(context.RequestAborted);
    }

    public static async Task SendAsync(HttpContext context, string frames)
    {
        await context.Response.WriteAsync(frames, context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    /// <summary>Holds a request open until the client leaves. A held request is cut when the fake stops.</summary>
    public static async Task HangAsync(HttpContext context)
    {
        var stopping = context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        using var either = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
        try
        {
            await Task.Delay(Timeout.Infinite, either.Token);
        }
        catch (OperationCanceledException)
        {
            // The client left or the server is stopping, the two ends there are.
        }

        // A stop waits for open requests, so one held here would wait out the stop limit before disposing cut it. A
        // client can keep a connection open after it has stopped reading, so its leaving cannot be waited for.
        if (stopping.IsCancellationRequested) context.Abort();
    }

    /// <summary>Can be called early, to take a server down in the middle of a test.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;

        _disposed = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await _app.StopAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // A request a test left hanging. Disposing cuts it.
        }

        await _app.DisposeAsync();

        // Kestrel stops listening on a handed-over socket but leaves closing it to its owner.
        foreach (var socket in _sockets) socket.Dispose();
    }
}
