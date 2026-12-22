using System.Net;
using System.Net.Sockets;
using System.Text;
using ReelCabin.Core.Remote;

namespace ReelCabin.Core.Tests.Remote;

public sealed class DiscoveryTests
{
    private static readonly string Print = new('a', 64);
    private static readonly string OtherPrint = new('b', 64);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LocalAdapter Adapter(string address, string mask = "255.255.255.0", bool gateway = true, bool physical = true) =>
        new("{id}", IPAddress.Parse(address), IPAddress.Parse(mask), gateway, physical);

    [Theory]
    [InlineData("192.168.1.20", "255.255.255.0", "192.168.1.255")]
    [InlineData("10.1.2.3", "255.255.0.0", "10.1.255.255")]
    public void Broadcast_FromAddressAndMask(string address, string mask, string expected) =>
        Assert.Equal(IPAddress.Parse(expected), LocalNetwork.Broadcast(Adapter(address, mask)));

    [Theory]
    [InlineData("192.168.1.77", true)]
    [InlineData("::ffff:192.168.1.77", true)]
    [InlineData("172.20.9.9", true)]
    [InlineData("192.168.2.77", false)]
    [InlineData("93.178.212.2", false)]
    [InlineData("fe80::1", false)]
    public void IsOnSubnet_OnlyMatchingAdapters(string remote, bool expected) =>
        Assert.Equal(expected, LocalNetwork.IsOnSubnet(IPAddress.Parse(remote), [Adapter("192.168.1.20"), Adapter("172.20.0.1", "255.255.240.0")]));

    [Fact]
    public void IsOnSubnet_AnEmptyMask_MatchesNothing() =>
        Assert.False(LocalNetwork.IsOnSubnet(IPAddress.Parse("93.178.212.2"), [Adapter("192.168.1.20", "0.0.0.0")]));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.20.30.40", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("192.168.50.7", true)]
    [InlineData("169.254.9.9", true)]
    [InlineData("::ffff:192.168.1.5", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::7", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("172.15.0.1", false)]
    [InlineData("192.169.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("93.178.212.2", false)]
    [InlineData("::ffff:93.178.212.2", false)]
    [InlineData("2001:db8::1", false)]
    public void IsPrivate_OnlyAddressesThatStayOffTheInternet(string address, bool expected) =>
        Assert.Equal(expected, LocalNetwork.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public void Reachable_SkipsVirtualAndGatewayless() =>
        Assert.Equal(["192.168.1.20"], LocalNetwork.Reachable(
        [
            Adapter("192.168.1.20"),
            Adapter("172.20.0.1", gateway: false),
            Adapter("10.8.0.2", physical: false),
        ]));

    [Fact]
    public void Adapters_ReadsThisPc_WithoutLoopback() =>
        Assert.DoesNotContain(LocalNetwork.Adapters(), a => IPAddress.IsLoopback(a.Address));

    [Fact]
    public void Probe_RoundTrips()
    {
        var read = Discovery.ReadProbe(Discovery.Probe("abc", Print));

        Assert.Equal(("abc", Print), (read!.Nonce, read.Fingerprint));
        Assert.Null(Discovery.ReadProbe(Discovery.Probe("abc", null))!.Fingerprint);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"app\":\"other\",\"v\":1,\"nonce\":\"abc\"}")]
    [InlineData("{\"app\":\"reelcabin\",\"v\":2,\"nonce\":\"abc\"}")]
    [InlineData("{\"app\":\"reelcabin\",\"v\":1,\"nonce\":\"\"}")]
    [InlineData("{\"app\":\"reelcabin\",\"v\":1,\"nonce\":\"abc\",\"fingerprint\":\"zz\"}")]
    public void ReadProbe_RefusesAnythingElse(string text) => Assert.Null(Discovery.ReadProbe(Encoding.UTF8.GetBytes(text)));

    // Two servers on one network would otherwise answer each other's replies, back and forth.
    [Fact]
    public void ReadProbe_RefusesAReply() => Assert.Null(Discovery.ReadProbe(Discovery.Reply("abc", 5000, Print, null)));

    [Fact]
    public void ReadReply_RefusesOtherApp_BadFingerprint_BadPort_Oversize()
    {
        static DiscoveryReply? Read(string json) => Discovery.ReadReply(Encoding.UTF8.GetBytes(json));
        var good = $"{{\"app\":\"reelcabin\",\"v\":1,\"nonce\":\"abc\",\"port\":47880,\"fingerprint\":\"{Print}\",\"api\":1}}";

        Assert.NotNull(Read(good));
        Assert.Null(Read(good.Replace("reelcabin", "other", StringComparison.Ordinal)));
        Assert.Null(Read(good.Replace(Print, "short", StringComparison.Ordinal)));
        Assert.Null(Read(good.Replace("47880", "0", StringComparison.Ordinal)));
        Assert.Null(Read(good.Replace("47880", "70000", StringComparison.Ordinal)));
        Assert.Null(Read(good + new string(' ', Discovery.MaxBytes)));
    }

    [Theory]
    [InlineData('x')]
    [InlineData('Ж')]
    public void Reply_LongName_IsCutToFit(char letter)
    {
        var data = Discovery.Reply(new string('n', 32), 65535, Print, new string(letter, 500));

        Assert.True(data.Length <= Discovery.MaxBytes);
        Assert.Equal(new string(letter, 64), Discovery.ReadReply(data)!.Name);
    }

    [Fact]
    public void Reply_NameOfWidePairs_StillFits()
    {
        var data = Discovery.Reply(new string('n', 32), 65535, Print, string.Concat(Enumerable.Repeat("🎬", 64)));

        Assert.True(data.Length <= Discovery.MaxBytes);
        Assert.StartsWith("🎬", Discovery.ReadReply(data)!.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void Reply_NameLosesControlAndDirectionCharacters() =>
        Assert.Equal("Anna library", Discovery.ReadReply(Discovery.Reply("abc", 1, Print, "Anna‮ li\nbrary "))!.Name);

    [Fact]
    public async Task Find_TakesAddressFromSender_AndDedupesByFingerprint()
    {
        using var quiet = new Responder(nonce => Discovery.Reply(nonce, 5001, Print, null));
        using var named = new Responder(nonce => Discovery.Reply(nonce, 5002, Print, "Anna's library"));
        using var other = new Responder(nonce => Discovery.Reply(nonce, 5003, OtherPrint, "Other"));

        var found = await FindAsync(Finder(quiet, named, other), 2);

        Assert.Equal(2, found.Count);
        Assert.Equal(
            new FoundServer("127.0.0.1:5002", Print, "Anna's library", ApiVersion.Current),
            found.Single(f => f.Fingerprint == Print));
    }

    [Fact]
    public async Task Find_IgnoresWrongNonce_AndRubbish()
    {
        using var stale = new Responder(_ => Discovery.Reply("someone else's", 5001, Print, "Old"));
        using var rubbish = new Responder(_ => "hello"u8.ToArray());

        Assert.Empty(await Finder(stale, rubbish).FindAsync(null, Ct));
    }

    [Fact]
    public async Task Find_ByFingerprint_AsksForItAndTakesNoOther()
    {
        using var other = new Responder(nonce => Discovery.Reply(nonce, 5003, OtherPrint, null));

        Assert.Empty(await Finder(other).FindAsync(Print, Ct));
        Assert.Equal(Print, other.Asked!.Fingerprint);
    }

    [Fact]
    public async Task Find_NoNetwork_IsEmptyAtOnce() =>
        Assert.Empty(await new ServerFinder(() => [], TimeSpan.FromMinutes(5)).FindAsync(null, Ct));

    [Fact]
    public async Task Find_ATargetThatCannotBeSentTo_DoesNotStopTheOthers()
    {
        using var named = new Responder(nonce => Discovery.Reply(nonce, 5002, Print, "Here"));
        var finder = new ServerFinder(
            () => [new IPEndPoint(IPAddress.IPv6Loopback, 9), named.Target], TimeSpan.FromMilliseconds(600));

        Assert.Single(await FindAsync(finder, 1));
    }

    [Fact]
    public async Task Find_Cancelled_Throws()
    {
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await cancelled.CancelAsync();
        var finder = new ServerFinder(() => [new IPEndPoint(IPAddress.Loopback, 9)]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => finder.FindAsync(null, cancelled.Token));
    }

    // The window is real time, and a busy PC can miss it. A server that answers is found within a few.
    private static async Task<IReadOnlyList<FoundServer>> FindAsync(ServerFinder finder, int count)
    {
        for (var tries = 1; ; tries++)
        {
            var found = await finder.FindAsync(null, Ct);
            if (found.Count >= count || tries == 20) return found;
        }
    }

    private static ServerFinder Finder(params Responder[] responders) =>
        new(() => [.. responders.Select(r => r.Target)], TimeSpan.FromMilliseconds(600));

    /// <summary>A stand-in server on loopback that answers each probe with whatever it is told to.</summary>
    private sealed class Responder : IDisposable
    {
        private readonly UdpClient _socket = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly Func<string, byte[]> _answer;

        public Responder(Func<string, byte[]> answer)
        {
            _answer = answer;
            _ = RunAsync();
        }

        public IPEndPoint Target => (IPEndPoint)_socket.Client.LocalEndPoint!;

        public DiscoveryProbe? Asked { get; private set; }

        public void Dispose() => _socket.Dispose();

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    var received = await _socket.ReceiveAsync();
                    if (Discovery.ReadProbe(received.Buffer) is not { } probe) continue;

                    Asked = probe;
                    await _socket.SendAsync(_answer(probe.Nonce), received.RemoteEndPoint);
                }
            }
            catch (Exception e) when (e is ObjectDisposedException or SocketException)
            {
                // The test is over.
            }
        }
    }
}
