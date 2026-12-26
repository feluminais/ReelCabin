using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace ReelCabin.Core.Remote;

/// <param name="BitsPerSecond">What the connection carries now, beside anything else that uses it.</param>
/// <param name="Delay">How long the server took to begin its answer.</param>
/// <param name="At">When it was measured, in UTC.</param>
public sealed record ConnectionSpeed(long BitsPerSecond, TimeSpan Delay, DateTimeOffset At);

/// <summary>
/// Measures the connection to the server when someone asks, and never by itself. A slow connection costs about 1.5 s of its
/// data, and a fast one 8 MB.
/// </summary>
/// <param name="time">The clock, or null for the real one.</param>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
public sealed class ConnectionSpeedTest(ApiClient api, TimeProvider? time = null)
{
    private const int MostBytes = 8 * 1024 * 1024;

    // A connection starts slowly whatever it can carry.
    private const int WarmUpBytes = 256 * 1024;

    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _one = new(1);
    private volatile ConnectionSpeed? _latest;

    /// <summary>The last measurement, or null when there is none or it is over five minutes old.</summary>
    public ConnectionSpeed? Latest => _latest is { } latest && _time.GetUtcNow() - latest.At < Fresh ? latest : null;

    /// <summary>Whether the server is on this PC's own network, which carries any film.</summary>
    public Task<bool> IsNearbyAsync() => Task.Run(() => api.ServerAddress is { } address
        && (IPAddress.IsLoopback(address) || LocalNetwork.IsOnSubnet(address, LocalNetwork.Adapters())));

    /// <returns>Null when the server has no test: it is older, or has no addon for it.</returns>
    /// <exception cref="ApiException">The server refused: too many tests in a minute.</exception>
    /// <exception cref="ServerUnreachableException">No answer.</exception>
    /// <exception cref="IdentityChangedException">The server's certificate changed.</exception>
    public async Task<ConnectionSpeed?> MeasureAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var asked = _time.GetTimestamp();
            using var response = await api.OpenAsync(FormattableString.Invariant($"speedtest?bytes={MostBytes}"), ct).ConfigureAwait(false);
            var delay = _time.GetElapsedTime(asked);
            var speed = new ConnectionSpeed(await ReadAsync(response, ct).ConfigureAwait(false), delay, _time.GetUtcNow());
            _latest = speed;
            return speed;
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            return null;
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<long> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(Longest, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var buffer = new byte[64 * 1024];
        var started = _time.GetTimestamp();
        var (total, warm) = (0L, 0L);
        var warmAt = started;
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(either.Token).ConfigureAwait(false);
            while (total < MostBytes && await body.ReadAsync(buffer, either.Token).ConfigureAwait(false) is var read and > 0)
            {
                total += read;
                if (warm > 0 || total < WarmUpBytes) continue;

                (warm, warmAt) = (total, _time.GetTimestamp());
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Long enough.
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            throw new ServerUnreachableException(e);
        }

        // One too slow to warm up is counted whole.
        var (bytes, since) = total > warm && warm > 0 ? (total - warm, warmAt) : (total, started);
        var took = _time.GetElapsedTime(since);
        return (long)(bytes * 8 / (took < Shortest ? Shortest : took).TotalSeconds);
    }
}
