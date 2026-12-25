using System.Diagnostics.CodeAnalysis;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Sends the requests to one service one at a time, at most <paramref name="perSecond"/> per second. When the service
/// asks to wait a moment, the request waits and is sent again, and the callers behind it wait too. When it asks for
/// longer than <see cref="LongestWait"/> in all, the request fails and so does every other one until that time
/// (<see cref="ServiceGate"/>). Each time a request is sent counts against the allowance.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
internal sealed class RequestQueue(ServiceGate gate, int perSecond, TimeProvider? timeProvider = null)
{
    public const int MaxRetries = 3;

    /// <summary>The longest one request waits before it is given up on: someone may be looking at a search.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(10);

    public ServiceGate Gate { get; } = gate;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _line = new(1, 1);
    private readonly Queue<DateTimeOffset> _sent = new();

    /// <summary>
    /// Sends the request built by <paramref name="createRequest"/> (called again for every attempt).
    /// The caller disposes the returned response.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">The service, or the app's own allowance, takes no request now.</exception>
    public async Task<HttpResponseMessage> SendAsync(HttpClient http, Func<HttpRequestMessage> createRequest,
        CancellationToken ct)
    {
        Gate.ThrowIfPaused(); // not behind the line: this request is not going anywhere
        await _line.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var waited = TimeSpan.Zero;
            for (var attempt = 0; ; attempt++)
            {
                await WaitForSlotAsync(ct).ConfigureAwait(false);
                Gate.Take();
                using var request = createRequest();
                var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                    .ConfigureAwait(false);

                if (Gate.Asked(response) is not { } wait) return response;

                response.Dispose();
                waited += wait;
                if (attempt >= MaxRetries || waited > LongestWait) throw Gate.Pause(wait);

                await Task.Delay(wait, _time, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _line.Release();
        }
    }

    private async Task WaitForSlotAsync(CancellationToken ct)
    {
        var window = TimeSpan.FromSeconds(1);
        var now = _time.GetUtcNow();
        while (_sent.Count > 0 && now - _sent.Peek() >= window) _sent.Dequeue();

        if (_sent.Count >= perSecond)
        {
            await Task.Delay(window - (now - _sent.Peek()), _time, ct).ConfigureAwait(false);
            now = _time.GetUtcNow();
            while (_sent.Count > 0 && now - _sent.Peek() >= window) _sent.Dequeue();
        }

        _sent.Enqueue(now);
    }
}
