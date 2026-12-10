using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace ReelCabin.Tests;

/// <summary>
/// A connect that is refused at once. Windows answers a refused SYN by sending it twice more, so a connect to a port
/// where nothing listens fails only after about 2 s. This one turns those resends off for its socket and is otherwise
/// the HTTP handler's own connect, so the refusal is the same real one.
/// </summary>
internal static class FastRefusal
{
    // SIO_TCP_INITIAL_RTO, with TCP_INITIAL_RTO_PARAMETERS { Rtt = unspecified, MaxSynRetransmissions = none }.
    private const int SioTcpInitialRto = unchecked((int)0x98000011);
    private const ushort UnspecifiedRtt = 0xFFFF;
    private const byte NoSynRetransmissions = 0xFE;

    /// <summary>For a handler's <see cref="SocketsHttpHandler.ConnectCallback"/>.</summary>
    public static ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct) =>
        ConnectAsync(context.DnsEndPoint, ct);

    /// <exception cref="SocketException">Nothing listens there, among other causes.</exception>
    public static async ValueTask<Stream> ConnectAsync(EndPoint endpoint, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var parameters = new byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(parameters, UnspecifiedRtt);
            parameters[2] = NoSynRetransmissions;
            socket.IOControl(SioTcpInitialRto, parameters, null);
            await socket.ConnectAsync(endpoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
