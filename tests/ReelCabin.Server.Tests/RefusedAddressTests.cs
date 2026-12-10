using System.Net;
using ReelCabin.Core.Remote;

namespace ReelCabin.Server.Tests;

public sealed class RefusedAddressTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConnection_IsTurnedAway_ByTheAddressItArrivedOn(bool refused)
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var asked = new List<IPAddress>();
        var certificate = fixture.NewCertificate();
        var port = (await fixture.StartOnFreePortAsync(free => new SharingOptions(free, certificate)
        {
            LoopbackOnly = true,
            Refuses = local =>
            {
                lock (asked) asked.Add(local);
                return refused;
            },
        }, Ct)).Port;
#pragma warning disable MA0039, CA5359 // The certificate is self-signed.
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
#pragma warning restore MA0039, CA5359
        using var client = new HttpClient(handler);
        var ping = new Uri($"https://127.0.0.1:{port}/api/v1/ping");

        if (refused) await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync(ping, Ct));
        else Assert.Contains($"{ApiVersion.Current}", await client.GetStringAsync(ping, Ct), StringComparison.Ordinal);

        lock (asked) Assert.All(asked, address => Assert.Equal(IPAddress.Loopback, address));
        await fixture.Server.StopAsync();
    }

    private static LocalAdapter Adapter(string address) =>
        new("{x}", IPAddress.Parse(address), IPAddress.Parse("255.255.255.0"), true, true);

    [Theory]
    [InlineData("192.168.1.50", true)] // the home network
    [InlineData("10.0.0.50", false)] // the refused one
    [InlineData("172.16.0.50", false)] // no network of this PC's
    public void Discovery_AnswersOnlyThroughAnAdapterThatIsNotRefused(string sender, bool answered)
    {
        IReadOnlyList<LocalAdapter> adapters = [Adapter("192.168.1.2"), Adapter("10.0.0.2")];
        var asked = new List<IPAddress>();

        var answers = DiscoveryResponder.Answers(IPAddress.Parse(sender), adapters, local =>
        {
            asked.Add(local);
            return local.Equals(IPAddress.Parse("10.0.0.2"));
        });

        Assert.Equal(answered, answers);
        Assert.True(asked.Count <= 1); // only the adapter the sender is on is judged
    }
}
