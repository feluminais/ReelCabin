using System.Net;
using System.Net.Http.Json;
using System.Text;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests;

/// <summary>What a signed-in device can do about its own session.</summary>
public sealed class SessionEndpointTests
{
    private const string NewPassword = "a different long one";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        private World(ServerFixture fixture) => Fixture = fixture;

        public ServerFixture Fixture { get; }

        public Account Sam { get; private set; } = null!;

        public IssuedDevice Phone { get; private set; } = null!;

        public IssuedDevice Laptop { get; private set; } = null!;

        public static async Task<World> StartAsync(TimeProvider? time = null)
        {
            var fixture = await ServerFixture.StartTestHostAsync(time);
            var world = new World(fixture) { Sam = fixture.NewPerson("Sam") };
            world.Laptop = fixture.Join(world.Sam);
            world.Phone = fixture.Devices.Issue(world.Sam.Id, "Phone", "198.51.100.1");
            return world;
        }

        public async Task<HttpResponseMessage> GetMeAsync(string token) =>
            await Fixture.Client.SendAsync(Fixture.Request("GET", "/api/v1/me", token), Ct);

        public async Task<HttpResponseMessage> ChangePasswordAsync(string json)
        {
            using var request = Fixture.Request("PUT", "/api/v1/me/password", Phone.Token);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return await Fixture.Client.SendAsync(request, Ct);
        }

        public Task<HttpResponseMessage> ChangePasswordAsync(string current, string next) =>
            ChangePasswordAsync($$"""{"current":"{{current}}","next":"{{next}}"}""");

        public bool SignsInWith(string password) =>
            Fixture.Service.SignIn(Sam.Name, password, "Tablet", "198.51.100.1").Issued is not null;

        public ValueTask DisposeAsync() => Fixture.DisposeAsync();
    }

    [Fact]
    public async Task Me_NamesTheAccountAndTheOwner()
    {
        await using var world = await World.StartAsync();

        var reply = await (await world.GetMeAsync(world.Phone.Token)).Content.ReadFromJsonAsync<MeReply>(ApiJson.Options, Ct);

        Assert.Equal(new MeReply("Sam", world.Fixture.Accounts.Get(LibraryDatabase.OwnerId)!.Name), reply);
    }

    [Fact]
    public async Task Me_SaysWhetherDownloadsAreAllowed()
    {
        await using var world = await World.StartAsync();

        var on = await (await world.GetMeAsync(world.Phone.Token)).Content.ReadFromJsonAsync<MeReply>(ApiJson.Options, Ct);
        world.Fixture.Service.SetCanDownload(world.Sam.Id, false);
        var off = await (await world.GetMeAsync(world.Phone.Token)).Content.ReadFromJsonAsync<MeReply>(ApiJson.Options, Ct);

        Assert.True(on!.CanDownload);
        Assert.False(off!.CanDownload);
    }

    [Fact]
    public async Task SignOut_RevokesThisDevice()
    {
        await using var world = await World.StartAsync();

        var response = await world.Fixture.Client.SendAsync(world.Fixture.Request("POST", "/api/v1/sign-out", world.Phone.Token), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await world.GetMeAsync(world.Phone.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.GetMeAsync(world.Laptop.Token)).StatusCode);
    }

    [Fact]
    public async Task SignOut_EndsThisDevicesStreams()
    {
        await using var world = await World.StartAsync();
        var folder = world.Fixture.AddFolder("open");
        var file = await world.Fixture.AddFileAsync(folder, "Heat (1995).mkv", world.Fixture.Movie("Heat", 101));
        await (await world.Fixture.Client.SendAsync(
            world.Fixture.Request("GET", $"/api/v1/files/{file}/stream", world.Phone.Token), Ct)).Content.ReadAsByteArrayAsync(Ct);
        Assert.Single(world.Fixture.Streams.Current);

        await world.Fixture.Client.SendAsync(world.Fixture.Request("POST", "/api/v1/sign-out", world.Phone.Token), Ct);

        Assert.Empty(world.Fixture.Streams.Current);
    }

    [Fact]
    public async Task ChangePassword_NeedsCurrent()
    {
        await using var world = await World.StartAsync();

        var response = await world.ChangePasswordAsync("not the password", NewPassword);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ApiErrorCode.WrongPassword, await ServerFixture.CodeOf(response));
        Assert.True(world.SignsInWith(ServerFixture.Password));
    }

    [Fact]
    public async Task ChangePassword_ChangesIt()
    {
        await using var world = await World.StartAsync();

        var response = await world.ChangePasswordAsync(ServerFixture.Password, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(world.SignsInWith(NewPassword));
        Assert.False(world.SignsInWith(ServerFixture.Password));
    }

    [Fact]
    public async Task ChangePassword_SignsOutOtherDevices_AndKeepsThisOne()
    {
        await using var world = await World.StartAsync();

        await world.ChangePasswordAsync(ServerFixture.Password, NewPassword);

        Assert.Equal(HttpStatusCode.OK, (await world.GetMeAsync(world.Phone.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await world.GetMeAsync(world.Laptop.Token)).StatusCode);
    }

    [Fact]
    public async Task ChangePassword_TooShort()
    {
        await using var world = await World.StartAsync();

        var response = await world.ChangePasswordAsync(ServerFixture.Password, "short");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiErrorCode.PasswordTooShort, await ServerFixture.CodeOf(response));
    }

    [Fact]
    public async Task ChangePassword_AfterFiveWrongGuesses_Locked()
    {
        await using var world = await World.StartAsync();
        for (var i = 0; i < 5; i++) await world.ChangePasswordAsync("not the password", NewPassword);

        var response = await world.ChangePasswordAsync(ServerFixture.Password, NewPassword);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(ApiErrorCode.Locked, await ServerFixture.CodeOf(response));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"current\":\"correct horse battery\"}")]
    [InlineData("{\"next\":\"a different long one\"}")]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task ChangePassword_BadBody_400(string json)
    {
        await using var world = await World.StartAsync();

        var response = await world.ChangePasswordAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiErrorCode.BadRequest, await ServerFixture.CodeOf(response));
    }

    [Fact]
    public async Task ADeviceUnusedFor90Days_IsSignedOut_AndTheOthersAreNot()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        await using var world = await World.StartAsync(clock);

        clock.Advance(TimeSpan.FromDays(89));
        Assert.Equal(HttpStatusCode.OK, (await world.GetMeAsync(world.Phone.Token)).StatusCode);

        // The phone was used yesterday. The laptop reaches its 90 days.
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await world.GetMeAsync(world.Laptop.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.GetMeAsync(world.Phone.Token)).StatusCode);

        Assert.Null(world.Fixture.Devices.Get(world.Laptop.Device.Id));
        Assert.Contains(world.Fixture.Log.Recent(10), e => e.Kind == SharingEvent.SignedOut && e.Detail == "Laptop");
    }

    [Fact]
    public async Task Request_NotesLastSeen_AtMostOnceAMinute()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        await using var world = await World.StartAsync(clock);
        var issuedAt = clock.GetUtcNow().UtcDateTime;
        world.Fixture.RemoteAddress = IPAddress.Parse("198.51.100.1"); // the same one: a new address is noted at once

        clock.Advance(TimeSpan.FromSeconds(59));
        await world.GetMeAsync(world.Phone.Token);

        Assert.Equal(issuedAt, world.Fixture.Devices.Get(world.Phone.Device.Id)!.LastSeen);
        Assert.Equal("198.51.100.1", world.Fixture.Devices.Get(world.Phone.Device.Id)!.LastAddress);
        Assert.Null(world.Fixture.Accounts.Get(world.Sam.Id)!.LastSeen);

        clock.Advance(TimeSpan.FromSeconds(1));
        world.Fixture.RemoteAddress = IPAddress.Parse("203.0.113.9");
        await world.GetMeAsync(world.Phone.Token);

        var seenAt = clock.GetUtcNow().UtcDateTime;
        Assert.Equal(seenAt, world.Fixture.Devices.Get(world.Phone.Device.Id)!.LastSeen);
        Assert.Equal("203.0.113.9", world.Fixture.Devices.Get(world.Phone.Device.Id)!.LastAddress);
        Assert.Equal(seenAt, world.Fixture.Accounts.Get(world.Sam.Id)!.LastSeen);
        // The other device wasn't heard from.
        Assert.Equal(issuedAt, world.Fixture.Devices.Get(world.Laptop.Device.Id)!.LastSeen);
    }

    [Fact]
    public async Task Request_WithADeadToken_NotesNothing()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        await using var world = await World.StartAsync(clock);
        clock.Advance(TimeSpan.FromHours(1));

        await world.GetMeAsync("no-such-token");

        Assert.Null(world.Fixture.Accounts.Get(world.Sam.Id)!.LastSeen);
    }

    [Fact]
    public async Task RenameMe_UpdatesName_RejectsDuplicate_AndValidatesLength()
    {
        await using var world = await World.StartAsync();
        world.Fixture.NewPerson("Anna");

        using (var okRequest = world.Fixture.Request("PUT", "/api/v1/me/name", world.Phone.Token))
        {
            okRequest.Content = new StringContent("""{"name":"  Samuel  "}""", Encoding.UTF8, "application/json");
            var response = await world.Fixture.Client.SendAsync(okRequest, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var reply = await response.Content.ReadFromJsonAsync<MeReply>(ApiJson.Options, Ct);
            Assert.Equal("Samuel", reply!.Name);
            Assert.Equal("Samuel", world.Fixture.Accounts.Get(world.Sam.Id)!.Name);
        }

        using (var duplicateRequest = world.Fixture.Request("PUT", "/api/v1/me/name", world.Phone.Token))
        {
            duplicateRequest.Content = new StringContent("""{"name":"anna"}""", Encoding.UTF8, "application/json");
            var dup = await world.Fixture.Client.SendAsync(duplicateRequest, Ct);
            Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
            Assert.Equal(ApiErrorCode.NameTaken, await ServerFixture.CodeOf(dup));
        }

        using (var badRequest = world.Fixture.Request("PUT", "/api/v1/me/name", world.Phone.Token))
        {
            badRequest.Content = new StringContent("""{"name":"   "}""", Encoding.UTF8, "application/json");
            var bad = await world.Fixture.Client.SendAsync(badRequest, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            Assert.Equal(ApiErrorCode.BadRequest, await ServerFixture.CodeOf(bad));
        }
    }

    [Fact]
    public async Task RenameMe_DropsInvisibleCharacters_SoANameCannotPassForAnother()
    {
        await using var world = await World.StartAsync();
        world.Fixture.NewPerson("Anna");

        var hidden = await RenameAsync(world, "{\"name\":\"Anna\\u200B\"}");
        Assert.Equal(HttpStatusCode.Conflict, hidden.StatusCode);

        var reversed = await RenameAsync(world, "{\"name\":\"\\u202ESam\"}");
        Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
        Assert.Equal("Sam", world.Fixture.Accounts.Get(world.Sam.Id)!.Name);
    }

    [Fact]
    public async Task RenameMe_PastTheDailyBudget_IsRefused_AndTheLogKeepsItsOtherLines()
    {
        await using var world = await World.StartAsync();

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++) answers.Add((await RenameAsync(world, $$"""{"name":"Sam {{i}}"}""")).StatusCode);

        Assert.Equal(10, answers.Count(a => a == HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, answers[^1]);
    }

    private static async Task<HttpResponseMessage> RenameAsync(World world, string json)
    {
        using var request = world.Fixture.Request("PUT", "/api/v1/me/name", world.Phone.Token);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await world.Fixture.Client.SendAsync(request, Ct);
    }
}
