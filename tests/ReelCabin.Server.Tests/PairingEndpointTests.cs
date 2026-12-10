using System.Net;
using System.Net.Http.Json;
using System.Text;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Remote;
using Microsoft.Extensions.Time.Testing;


namespace ReelCabin.Server.Tests;

public sealed class PairingEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Over a real socket, with the app's own client ----

    [Fact]
    public async Task Pair_ReturnsRedeemableInvite()
    {
        await using var fixture = new ServerFixture();
        var (address, certificate) = await StartAsync(fixture);
        var person = fixture.NewPerson("Sam");
        var ticket = fixture.Pairing.Start(person.Id);

        var invite = await PairingClient.PairAsync(address, ticket.Code, Ct);

        Assert.Equal(("Den", certificate), (invite.ServerName, invite.Fingerprint));
        Assert.Equal(address, invite.Addresses[0]);
        Assert.Contains("192.168.1.20:47880", invite.Addresses);
        Assert.Equal(invite.Addresses.Count, invite.Addresses.Distinct().Count());
        Assert.Equal(PairingState.Paired, fixture.Pairing.StateOf(ticket));
        Assert.NotNull(fixture.Service.Redeem(invite.Code, ServerFixture.Password, "Laptop", "127.0.0.1").Issued);
    }

    [Fact]
    public async Task WrongCode_Counts_ThirdKills()
    {
        await using var fixture = new ServerFixture();
        var (address, _) = await StartAsync(fixture);
        var ticket = fixture.Pairing.Start(fixture.NewPerson("Sam").Id);
        var wrong = ticket.Code == "000000" ? "000001" : "000000";

        for (var i = 0; i < 3; i++)
        {
            var refused = await Assert.ThrowsAsync<ApiException>(() => PairingClient.PairAsync(address, wrong, Ct));
            Assert.Equal(ApiErrorCode.WrongCode, refused.Code);
        }

        var dead = await Assert.ThrowsAsync<ApiException>(() => PairingClient.PairAsync(address, ticket.Code, Ct));
        Assert.Equal(ApiErrorCode.NotFound, dead.Code);
        Assert.Equal(PairingState.TooManyTries, fixture.Pairing.StateOf(ticket));
        Assert.Equal(3, fixture.Log.Recent(20).Count(e => e.Kind == SharingEvent.WrongPairingCode && e.UserId == ticket.UserId));
        Assert.Empty(fixture.Invites.Pending(ticket.UserId));
    }

    [Fact]
    public async Task StoppingTheServer_EndsTheCode()
    {
        await using var fixture = new ServerFixture();
        await StartAsync(fixture);
        var ticket = fixture.Pairing.Start(fixture.NewPerson("Sam").Id);

        await fixture.Server.StopAsync();

        Assert.Equal(PairingState.Stopped, fixture.Pairing.StateOf(ticket));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    public async Task AnAddressThatCannotBe_IsUnreachable(string address) =>
        await Assert.ThrowsAsync<ServerUnreachableException>(() => PairingClient.PairAsync(address, "000000", Ct));

    // ---- The routes themselves ----

    [Theory]
    [InlineData("pair/round1")]
    [InlineData("pair/round2")]
    [InlineData("pair/confirm")]
    public async Task NoCode_404(string route)
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();

        foreach (var body in new[] { "{}", "not json" })
        {
            var response = await fixture.Client.PostAsync(
                new Uri($"/api/v1/{route}", UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ApiErrorCode.NotFound, await ServerFixture.CodeOf(response));
        }
    }

    // The port may be forwarded to the internet, and a code is for a device in the room.
    [Fact]
    public async Task ACallerFromFarAway_404_AndCostsTheCodeNothing()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var ticket = fixture.Pairing.Start(fixture.NewPerson().Id);
        fixture.Nearby = address => !address.Equals(IPAddress.Parse("198.51.100.77"));
        var near = Device.For(fixture, ticket.Code);
        await near.Round1Async();
        await near.Round2Async();

        fixture.RemoteAddress = IPAddress.Parse("198.51.100.77");
        var far = Device.For(fixture, ticket.Code);

        for (var i = 0; i < 40; i++) await AssertCode(ApiErrorCode.NotFound, await far.Round1Async());
        await AssertCode(ApiErrorCode.NotFound, await far.Round2Async());
        await AssertCode(ApiErrorCode.NotFound, await far.PostAsync("pair/confirm", new PairConfirmRequest("any", "tag")));
        await AssertCode(ApiErrorCode.NotFound, await near.ConfirmAsync());

        Assert.Same(ticket, fixture.Pairing.Active);
        fixture.RemoteAddress = IPAddress.Parse("203.0.113.5");
        Assert.Equal(HttpStatusCode.OK, (await near.ConfirmAsync()).StatusCode);
    }

    [Fact]
    public async Task Expired_404()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await ServerFixture.StartTestHostAsync(time);
        var device = Device.For(fixture, fixture.Pairing.Start(fixture.NewPerson().Id).Code);
        await device.Round1Async();
        await device.Round2Async();

        time.Advance(PairingCodes.Life);

        await AssertCode(ApiErrorCode.NotFound, await device.ConfirmAsync());
    }

    // A relay shows the device its own certificate, so the device's tag is over that one.
    [Fact]
    public async Task DifferentCertificate_Refused()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var ticket = fixture.Pairing.Start(fixture.NewPerson().Id);
        var device = Device.For(fixture, ticket.Code);
        await device.Round1Async();
        await device.Round2Async();

        await AssertCode(ApiErrorCode.WrongCode, await device.ConfirmAsync(new string('f', 64)));

        Assert.Empty(fixture.Invites.Pending(ticket.UserId));
        Assert.Same(ticket, fixture.Pairing.Active);
    }

    [Fact]
    public async Task Replay_OfConfirm_404()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var ticket = fixture.Pairing.Start(fixture.NewPerson().Id);
        var device = Device.For(fixture, ticket.Code);
        await device.Round1Async();
        await device.Round2Async();
        Assert.Equal(HttpStatusCode.OK, (await device.ConfirmAsync()).StatusCode);

        await AssertCode(ApiErrorCode.NotFound, await device.ConfirmAsync());

        Assert.Single(fixture.Invites.Pending(ticket.UserId));
    }

    // One exchange tests one guess, whatever order its requests come in.
    [Fact]
    public async Task AWrongTry_SpendsItsExchange()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var ticket = fixture.Pairing.Start(fixture.NewPerson().Id);
        var device = Device.For(fixture, ticket.Code);
        await device.Round1Async();
        await device.Round2Async();
        await AssertCode(ApiErrorCode.WrongCode, await device.ConfirmAsync(new string('f', 64)));

        await AssertCode(ApiErrorCode.NotFound, await device.ConfirmAsync());
    }

    [Fact]
    public async Task OutOfOrder_IsRefused_AndCountsNoTry()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var ticket = fixture.Pairing.Start(fixture.NewPerson().Id);
        var device = Device.For(fixture, ticket.Code);
        await device.Round1Async();

        await AssertCode(ApiErrorCode.BadRequest, await device.PostAsync(
            "pair/confirm", new PairConfirmRequest(device.Session, "tag")));
        Assert.Equal(HttpStatusCode.OK, (await device.Round2Async()).StatusCode);
        await AssertCode(ApiErrorCode.BadRequest, await device.PostAsync("pair/round2", device.LastRound2!));
        await AssertCode(ApiErrorCode.NotFound, await device.PostAsync("pair/confirm", new PairConfirmRequest("no-such", "tag")));
        Assert.Same(ticket, fixture.Pairing.Active);
    }

    [Fact]
    public async Task AnotherAddress_CannotContinueAnExchange()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var device = Device.For(fixture, fixture.Pairing.Start(fixture.NewPerson().Id).Code);
        await device.Round1Async();

        fixture.RemoteAddress = IPAddress.Parse("198.51.100.99");

        await AssertCode(ApiErrorCode.NotFound, await device.Round2Async());
    }

    [Fact]
    public async Task TooManyOpen_Busy()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var code = fixture.Pairing.Start(fixture.NewPerson().Id).Code;
        for (var i = 1; i <= 8; i++)
        {
            fixture.RemoteAddress = IPAddress.Parse($"198.51.100.{i}");
            Assert.Equal(HttpStatusCode.OK, (await Device.For(fixture, code).Round1Async()).StatusCode);
        }

        fixture.RemoteAddress = IPAddress.Parse("198.51.100.9");

        await AssertCode(ApiErrorCode.Busy, await Device.For(fixture, code).Round1Async());
    }

    // A device that gave up half way mustn't be locked out by what it left open.
    [Fact]
    public async Task AThirdFromOneAddress_TakesThePlaceOfItsOldest()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var code = fixture.Pairing.Start(fixture.NewPerson().Id).Code;
        var first = Device.For(fixture, code);
        var second = Device.For(fixture, code);
        var third = Device.For(fixture, code);
        await first.Round1Async();
        await second.Round1Async();
        Assert.Equal(HttpStatusCode.OK, (await third.Round1Async()).StatusCode);

        await AssertCode(ApiErrorCode.NotFound, await first.Round2Async());
        Assert.Equal(HttpStatusCode.OK, (await second.Round2Async()).StatusCode);
    }

    [Fact]
    public async Task ThirtyExchangesACode_ThenBusy()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var code = fixture.Pairing.Start(fixture.NewPerson().Id).Code;
        var device = Device.For(fixture, code);
        for (var i = 0; i < 30; i++) Assert.Equal(HttpStatusCode.OK, (await device.Round1Async()).StatusCode);

        await AssertCode(ApiErrorCode.Busy, await device.Round1Async());

        var next = Device.For(fixture, fixture.Pairing.Start(fixture.NewPerson("Ben").Id).Code);
        Assert.Equal(HttpStatusCode.OK, (await next.Round1Async()).StatusCode);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"round1\":{}}")]
    [InlineData("{\"round1\":{\"gx1\":\"AQ==\",\"gx2\":\"AQ==\",\"proof1\":[\"AQ==\",\"AQ==\"],\"proof2\":[\"AQ==\",\"AQ==\"]}}")]
    public async Task MalformedRound_400(string body)
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        fixture.Pairing.Start(fixture.NewPerson().Id);

        var response = await fixture.Client.PostAsync(
            new Uri("/api/v1/pair/round1", UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), Ct);

        await AssertCode(ApiErrorCode.BadRequest, response);
    }

    [Fact]
    public async Task StoppedMidExchange_404()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var ticket = fixture.Pairing.Start(fixture.NewPerson().Id);
        var device = Device.For(fixture, ticket.Code);
        await device.Round1Async();

        fixture.Pairing.Stop(ticket);

        await AssertCode(ApiErrorCode.NotFound, await device.Round2Async());
    }

    [Fact]
    public async Task ANewCode_DropsExchangesOfTheOldOne()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var person = fixture.NewPerson();
        var device = Device.For(fixture, fixture.Pairing.Start(person.Id).Code);
        await device.Round1Async();
        await device.Round2Async();

        fixture.Pairing.Start(person.Id);

        await AssertCode(ApiErrorCode.NotFound, await device.ConfirmAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AccountGoneOrDisabled_404(bool removed)
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var person = fixture.NewPerson();
        var device = Device.For(fixture, fixture.Pairing.Start(person.Id).Code);
        await device.Round1Async();
        await device.Round2Async();

        if (removed) fixture.Service.Remove(person.Id);
        else fixture.Service.Disable(person.Id, true);

        await AssertCode(ApiErrorCode.NotFound, await device.ConfirmAsync());
    }

    // A search listens for a whole real window: no event says a reply was read, and "nobody answers" takes all of it.
    [Collection(RealTime.Name)]
    public sealed class RealDiscoveryWindow
    {
        [Fact]
        public async Task Discovery_NamesTheLibrary_OnlyWhileACodeIsActive()
        {
            await using var fixture = new ServerFixture();
            await StartAsync(fixture);
            var finder = new ServerFinder(
                () => [new IPEndPoint(IPAddress.Loopback, fixture.Server.DiscoveryPort!.Value)], TimeSpan.FromMilliseconds(700));
            Assert.Null(Assert.Single(await finder.FindAsync(null, Ct)).Name);

            var ticket = fixture.Pairing.Start(fixture.NewPerson("Sam").Id);
            Assert.Equal("Den", Assert.Single(await finder.FindAsync(null, Ct)).Name);

            fixture.Pairing.Stop(ticket);
            Assert.Null(Assert.Single(await finder.FindAsync(null, Ct)).Name);
        }
    }

    // PairingClient makes its own handler, so its connect to a port nothing listens on is the real one, 2 s and all.
    [Collection(RealTime.Name)]
    public sealed class RealConnect
    {
        [Fact]
        public async Task NoServerThere_IsUnreachable() =>
            await Assert.ThrowsAsync<ServerUnreachableException>(
                () => PairingClient.PairAsync($"127.0.0.1:{ServerFixture.FreePort()}", "000000", Ct));
    }

    private static async Task AssertCode(ApiErrorCode expected, HttpResponseMessage response) =>
        Assert.Equal(expected, await ServerFixture.CodeOf(response));

    private static async Task<(string Address, string Fingerprint)> StartAsync(ServerFixture fixture)
    {
        var certificate = fixture.NewCertificate();
        var started = await fixture.StartOnFreePortAsync(
            free => new SharingOptions(free, certificate)
            {
                LoopbackOnly = true, ServerName = "Den", Addresses = () => ["192.168.1.20:47880"],
            }, Ct);
        return ($"127.0.0.1:{started.Port}", CertificateStore.Fingerprint(certificate));
    }

    /// <summary>The device's end of the exchange, one request at a time.</summary>
    private sealed class Device(ServerFixture fixture, string code)
    {
        private PairingExchange _exchange = new(PairingSide.Device, code);

        public string Session { get; private set; } = "";

        public PairRound2Request? LastRound2 { get; private set; }

        private PairRound2? Mine { get; set; }

        public static Device For(ServerFixture fixture, string code) => new(fixture, code);

        public Task<HttpResponseMessage> PostAsync<T>(string route, T body) =>
            fixture.Client.PostAsJsonAsync(new Uri($"/api/v1/{route}", UriKind.Relative), body, ApiJson.Options, Ct);

        public async Task<HttpResponseMessage> Round1Async()
        {
            _exchange = new PairingExchange(PairingSide.Device, code);
            var response = await PostAsync("pair/round1", new PairRound1Request(_exchange.Round1));
            if (!response.IsSuccessStatusCode) return response;

            var reply = await response.Content.ReadFromJsonAsync<PairRound1Reply>(ApiJson.Options, Ct);
            Session = reply!.Session;
            Mine = _exchange.Receive(reply.Round1);
            return response;
        }

        public async Task<HttpResponseMessage> Round2Async()
        {
            LastRound2 = new PairRound2Request(Session, Mine);
            var response = await PostAsync("pair/round2", LastRound2);
            if (response.IsSuccessStatusCode)
                _exchange.Receive((await response.Content.ReadFromJsonAsync<PairRound2Reply>(ApiJson.Options, Ct))!.Round2);
            return response;
        }

        public Task<HttpResponseMessage> ConfirmAsync(string? fingerprint = null) => PostAsync(
            "pair/confirm",
            new PairConfirmRequest(Session, _exchange.Tag(PairingSide.Device, Session, fingerprint ?? fixture.Identity.Fingerprint)));
    }
}
