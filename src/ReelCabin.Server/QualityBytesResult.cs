using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace ReelCabin.Server;

/// <summary>
/// Sends one piece of a playback at a lower quality from memory, and cuts the connection the moment <c>stop</c> fires.
/// </summary>
/// <param name="streams">Told of every byte sent.</param>
/// <param name="lease">The request's place in its stream. This takes it over.</param>
/// <param name="stop">Ends the response.</param>
internal sealed class QualityBytesResult(
    ReadOnlyMemory<byte> bytes, string type, StreamRegistry streams, StreamLease lease, CancellationToken stop) : IResult
{
    private const int ChunkBytes = 64 * 1024;

    public async Task ExecuteAsync(HttpContext context)
    {
        using (lease)
        await using (stop.Register(context.Abort))
        {
            // A player that has enough stops reading, and that is no reason to drop it. The stream's quiet limit ends a dead one.
            if (context.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;

            var response = context.Response;
            response.ContentType = type;
            response.ContentLength = bytes.Length;
            response.Headers.CacheControl = "no-store";
            try
            {
                for (var sent = 0; sent < bytes.Length; sent += ChunkBytes)
                {
                    var chunk = bytes.Slice(sent, Math.Min(ChunkBytes, bytes.Length - sent));
                    await response.Body.WriteAsync(chunk, stop);
                    streams.AddBytes(lease.Session, chunk.Length);
                }
            }
            catch (OperationCanceledException)
            {
                context.Abort();
            }
        }
    }
}
