using ReelCabin.Addons;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Net.Http.Headers;

namespace ReelCabin.Server;

/// <summary>
/// Sends a finished smaller copy with range support, as <see cref="FileStreamResult"/> sends a file: a download that broke
/// off goes on where it was, and <c>stop</c> cuts the connection.
/// </summary>
/// <param name="length">The copy's length.</param>
/// <param name="lease">The request's place in its stream. This takes it over.</param>
/// <param name="stop">Ends the response.</param>
internal sealed class SmallerCopyResult(
    SmallerCopies copies, DeviceCopy copy, long length, StreamRegistry streams, StreamLease lease, CancellationToken stop) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        using (lease)
        await using (stop.Register(context.Abort))
        {
            copies.Enter(copy);
            try
            {
                if (context.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;

                await using var body = new Body(copy.Copy!, length, streams, lease.Session, stop);
                await Results.Stream(body, entityTag: new EntityTagHeaderValue($"\"{copy.Id}\""), enableRangeProcessing: true).ExecuteAsync(context);
            }
            finally
            {
                copies.Leave(copy);
            }
        }
    }

    /// <summary>Only what the framework's range copy calls is implemented. A failure comes out as cancellation, which that copy answers with a cut.</summary>
    private sealed class Body(ISmallerCopy copy, long length, StreamRegistry streams, Guid session, CancellationToken stop) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var left = length - Position;
            if (left <= 0) return 0;

            int read;
            try
            {
                read = await copy.ReadAsync(Position, buffer[..(int)Math.Min(buffer.Length, left)], stop);
            }
            catch (AddonException)
            {
                throw new OperationCanceledException(stop);
            }

            if (read <= 0) throw new OperationCanceledException(stop);

            Position += read;
            streams.AddBytes(session, read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => length + offset,
        };

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
