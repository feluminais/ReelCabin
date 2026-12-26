using System.Collections.Concurrent;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Http;

namespace ReelCabin.Server;

/// <summary>Sends the same few bytes over and over, for a client to time. A device runs one test at a time.</summary>
/// <param name="running">The devices in a test now.</param>
/// <param name="data">What is repeated. Not empty.</param>
/// <param name="length">How much is sent.</param>
internal sealed class SpeedTestResult(ConcurrentDictionary<int, bool> running, int deviceId, ReadOnlyMemory<byte> data, int length) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        if (!running.TryAdd(deviceId, true))
        {
            await ApiResults.Error(ApiErrorCode.Busy).ExecuteAsync(context);
            return;
        }

        try
        {
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = length;
            context.Response.Headers.CacheControl = "no-store";
            for (var left = length; left > 0;)
            {
                var chunk = data[..Math.Min(data.Length, left)];
                await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                left -= chunk.Length;
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client has its answer: it stops reading after a second or two.
        }
        finally
        {
            running.TryRemove(deviceId, out _);
        }
    }
}
