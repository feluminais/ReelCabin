using System.Buffers.Binary;
using System.Net.Sockets;
using ReelCabin.Core.Remote;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>
/// A connect for <see cref="ApiClient.Connect"/> that is refused at once. Windows answers a refused SYN by
/// sending it twice more, so a connect to a port where nothing listens fails only after about 2 s. This one turns those
/// resends off for its socket and is otherwise the handler's own connect, so the refusal is the same real one.
/// </summary>
internal static class FastRefusal
{
    // SIO_TCP_INITIAL_RTO, with TCP_INITIAL_RTO_PARAMETERS { Rtt = unspecified, MaxSynRetransmissions = none }.
    private const int SioTcpInitialRto = unchecked((int)0x98000011);
    private const ushort UnspecifiedRtt = 0xFFFF;
    private const byte NoSynRetransmissions = 0xFE;

    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var parameters = new byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(parameters, UnspecifiedRtt);
            parameters[2] = NoSynRetransmissions;
            socket.IOControl(SioTcpInitialRto, parameters, null);
            await socket.ConnectAsync(context.DnsEndPoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
