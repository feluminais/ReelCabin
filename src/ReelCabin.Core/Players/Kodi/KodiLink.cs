using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ReelCabin.Core.Players.Kodi;

/// <summary>One connection to a running Kodi's JSON-RPC.</summary>
public interface IKodiLink : IAsyncDisposable
{
    /// <summary>
    /// The result of one call. Null when Kodi answers with an error, does not answer in time, or has gone.
    /// <paramref name="parameters"/> is a JSON object, or null for none.
    /// </summary>
    Task<JsonElement?> CallAsync(string method, string? parameters, CancellationToken ct);

    /// <summary>
    /// A notification from Kodi: its method and its <c>data</c>. Raised in the order Kodi sent them, and before a later
    /// answer completes its call. Handlers must return quickly and must not throw.
    /// </summary>
    event Action<string, JsonElement>? Notified;

    /// <summary>Completes when the connection ends: Kodi closed, or the link was disposed.</summary>
    Task Closed { get; }
}

/// <summary>A TCP connection to Kodi on this machine.</summary>
public sealed class KodiLink : IKodiLink
{
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(3);

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement?>> _waiting = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _reading;
    private long _lastId;
    private int _disposed;

    private KodiLink(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
        _reading = Task.Run(ReadAsync);
    }

    public event Action<string, JsonElement>? Notified;

    public Task Closed => _closed.Task;

    /// <summary>Whether anything on this machine listens on <paramref name="port"/>.</summary>
    public static bool IsListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port);
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    /// <summary>A link to the Kodi that listens on <paramref name="port"/>. Null when nothing listens there or it is no Kodi.</summary>
    public static async Task<IKodiLink?> ConnectAsync(int port, CancellationToken ct)
    {
        // Windows takes two seconds to refuse a connection to a local port nothing listens on.
        if (!IsListening(port)) return null;

        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            client.Dispose();
            if (e is SocketException) return null;
            throw;
        }

        var link = new KodiLink(client);
        try
        {
            if (await link.CallAsync(KodiRpc.Ping, null, ct).ConfigureAwait(false) is { ValueKind: JsonValueKind.String } pong
                && pong.GetString() == "pong")
            {
                return link;
            }
        }
        catch
        {
            await link.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await link.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    public async Task<JsonElement?> CallAsync(string method, string? parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        try
        {
            if (_closed.Task.IsCompleted) return null;

            var request = Encoding.UTF8.GetBytes(KodiRpc.Request(id, method, parameters));
            await _writing.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(request, ct).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }

            return await answer.Task.WaitAsync(AnswerTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or TimeoutException)
        {
            return null;
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        await _stop.CancelAsync().ConfigureAwait(false);
        _client.Dispose();
        await _reading.ConfigureAwait(false); // ReadAsync catches everything
        _stop.Dispose();
    }

    private async Task ReadAsync()
    {
        var framer = new JsonFramer();
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var read = await _stream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                if (read == 0) break;

                foreach (var message in framer.Push(buffer.AsSpan(0, read))) Handle(message);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // Kodi closed, or the link was disposed.
        }
        catch (Exception e)
        {
            Trace.TraceError($"Kodi link: reading failed: {e}");
        }
        finally
        {
            _closed.TrySetResult();
            foreach (var answer in _waiting.Values) answer.TrySetResult(null);
        }
    }

    private void Handle(byte[] message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;

            if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number))
            {
                if (_waiting.TryGetValue(number, out var answer))
                {
                    answer.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : null);
                }
            }
            else if (root.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String)
            {
                var data = root.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object
                    && parameters.TryGetProperty("data", out var found)
                        ? found.Clone()
                        : default;
                Notified?.Invoke(method.GetString()!, data);
            }
        }
        catch (JsonException e)
        {
            Trace.TraceWarning($"Kodi link: a message could not be read: {e.Message}");
        }
    }
}
