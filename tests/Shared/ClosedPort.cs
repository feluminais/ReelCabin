using System.Net;
using System.Net.Sockets;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>
/// An address where nothing listens, for a server that is gone. The port stays bound without listening until disposed,
/// so a connect there is refused, and no other socket can take 127.0.0.1 on that port and answer in its place.
/// </summary>
internal sealed class ClosedPort : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
    {
        ExclusiveAddressUse = true,
    };

    public ClosedPort() => _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    public string Address => $"127.0.0.1:{Port}";

    public void Dispose() => _socket.Dispose();
}
