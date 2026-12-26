using System.Net;
using System.Net.Http.Json;
using System.Text;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Party;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests;

/// <summary>
/// Two accounts watching together. Sam reaches both folders, Anna only the open one. The clock stands still, so no
/// one goes silent while a test runs.
/// </summary>
public sealed class PartyEndpointTests
{
    private const string UnknownId = "0123456789abcdef0123456789abcdef";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        private World(ServerFixture fixture) => Fixture = fixture;

        public ServerFixture Fixture { get; }

        public LibraryFolder Open { get; private set; } = null!;

        public LibraryFolder Closed { get; private set; } = null!;

        public int Film { get; private set; }

        public int PrivateFilm { get; private set; }

        public Account Anna { get; private set; } = null!;

        public IssuedDevice Sams { get; private set; } = null!;

        public IssuedDevice Annas { get; private set; } = null!;

        public static async Task<World> StartAsync()
        {
            var fixture = await ServerFixture.StartTestHostAsync(new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero)));
            var world = new World(fixture) { Open = fixture.AddFolder("open"), Closed = fixture.AddFolder("closed") };
            world.Film = await fixture.AddFileAsync(world.Open, "Heat (1995).mkv", fixture.Movie("Heat", 101));
            world.PrivateFilm = await fixture.AddFileAsync(world.Closed, "Ronin (1998).mkv", fixture.Movie("Ronin", 102));
            world.Sams = fixture.Devices.Issue(fixture.NewPerson("Sam").Id, "Laptop", "198.51.100.1");
            world.Anna = fixture.NewPerson("Anna", [world.Open.Id]);
            world.Annas = fixture.Devices.Issue(world.Anna.Id, "Phone", "198.51.100.2");
            return world;
        }

        public async Task<HttpResponseMessage> SendAsync(string method, string route, IssuedDevice who, object? body = null)
        {
            using var request = Fixture.Request(method, "/api/v1/" + route, who.Token);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: ApiJson.Options);
            return await Fixture.Client.SendAsync(request, Ct);
        }

        public async Task<PartyState> StateAsync(string method, string route, IssuedDevice who, object? body = null)
        {
            var response = await SendAsync(method, route, who, body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<PartyState>(ApiJson.Options, Ct))!;
        }

        public Task<PartyState> CreateAsync(IssuedDevice who, int fileId) => StateAsync("POST", "parties", who, new CreatePartyRequest(fileId));

        public Task<PartyState> CommandAsync(IssuedDevice who, string id, PartyCommandKind kind, long? seq, double? positionS = null) =>
            StateAsync("POST", $"parties/{id}/command", who, new PartyCommand(kind, positionS, seq));

        /// <summary>Sam's room on the open film, with Anna in it, started.</summary>
        public async Task<PartyState> StartedAsync()
        {
            var room = await CreateAsync(Sams, Film);
            await StateAsync("POST", $"parties/{room.Id}/join", Annas);
            return await CommandAsync(Sams, room.Id, PartyCommandKind.Start, null);
        }

        public ValueTask DisposeAsync() => Fixture.DisposeAsync();
    }

    [Fact]
    public async Task HostCanRestrictAndBlockAnAccountAcrossItsDevices()
    {
        await using var world = await World.StartAsync();
        var room = await world.StartedAsync();
        var phone = world.Annas.Device.Id;
        var laptop = world.Fixture.Devices.Issue(world.Anna.Id, "Laptop", "198.51.100.3");
        var memberRoute = $"parties/{room.Id}/members/{phone}";
        await world.StateAsync("POST", $"parties/{room.Id}/join", laptop);

        var denied = await world.SendAsync("PUT", $"parties/{room.Id}/members/{world.Sams.Device.Id}", world.Annas,
            new PartyModerationRequest(PartyModeration.Block));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        var restricted = await world.StateAsync("PUT", memberRoute, world.Sams,
            new PartyModerationRequest(PartyModeration.RestrictPlayback));
        Assert.All(restricted.Members.Where(m => !m.IsHost), m => Assert.True(m.PlaybackRestricted));
        Assert.True((await world.CommandAsync(laptop, room.Id, PartyCommandKind.Pause, restricted.Seq)).Playing);
        Assert.False((await world.CommandAsync(world.Sams, room.Id, PartyCommandKind.Pause, restricted.Seq)).Playing);

        var blocked = await world.StateAsync("PUT", memberRoute, world.Sams, new PartyModerationRequest(PartyModeration.Block));
        Assert.Equal("Sam", Assert.Single(blocked.Members).Name);
        var detailsReply = await world.SendAsync("GET", $"parties/{room.Id}/details", world.Sams);
        var details = Assert.IsType<PartyDetails>(await detailsReply.Content.ReadFromJsonAsync<PartyDetails>(ApiJson.Options, Ct));
        Assert.Equal("Anna", Assert.Single(details.BlockedMembers!).Name);
        Assert.Contains(details.Activity!, entry => entry.Text == "Sam blocked Anna");
        var unchanged = await world.SendAsync("GET", $"parties/{room.Id}/details?activityVersion={details.ActivityVersion}", world.Sams);
        Assert.Null((await unchanged.Content.ReadFromJsonAsync<PartyDetails>(ApiJson.Options, Ct))!.Activity);
        Assert.True((await world.StateAsync("GET", $"parties/{room.Id}", world.Annas)).Blocked);
        var rejected = await world.StateAsync("POST", $"parties/{room.Id}/join", laptop);
        Assert.True(rejected.Blocked);
        Assert.Equal(-1, rejected.You);
        Assert.Empty(rejected.Members);
        var visible = await world.SendAsync("GET", "parties", laptop);
        Assert.Empty((await visible.Content.ReadFromJsonAsync<PartySummary[]>(ApiJson.Options, Ct))!);

        await world.StateAsync("PUT", memberRoute, world.Sams, new PartyModerationRequest(PartyModeration.Unblock));
        var joined = await world.StateAsync("POST", $"parties/{room.Id}/join", laptop);
        Assert.True(joined.Members.Single(m => m.Id == laptop.Device.Id).PlaybackRestricted);
        var guestDetails = await world.SendAsync("GET", $"parties/{room.Id}/details", laptop);
        Assert.Null((await guestDetails.Content.ReadFromJsonAsync<PartyDetails>(ApiJson.Options, Ct))!.BlockedMembers);
        var allowed = await world.StateAsync("PUT", $"parties/{room.Id}/members/{laptop.Device.Id}", world.Sams,
            new PartyModerationRequest(PartyModeration.AllowPlayback));
        Assert.False(allowed.Members.Single(m => m.Id == laptop.Device.Id).PlaybackRestricted);
        Assert.True((await world.CommandAsync(laptop, room.Id, PartyCommandKind.Play, allowed.Seq)).Playing);
    }

    [Fact]
    public async Task CreateJoinStartPauseSeek_BothSeeTheSameSeq()
    {
        await using var world = await World.StartAsync();

        var created = await world.CreateAsync(world.Sams, world.Film);
        Assert.Equal(world.Sams.Device.Id, created.You);
        Assert.Equal("Sam", Assert.Single(created.Members).Name);

        var listed = Assert.Single((await (await world.SendAsync("GET", "parties", world.Annas))
            .Content.ReadFromJsonAsync<PartySummary[]>(ApiJson.Options, Ct))!);
        Assert.Equal(new PartySummary(created.Id, world.Film, created.TitleId, "Heat", "Sam", 1), listed);

        var joined = await world.StateAsync("POST", $"parties/{created.Id}/join", world.Annas);
        Assert.Equal(world.Annas.Device.Id, joined.You);
        Assert.Equal(["Sam", "Anna"], joined.Members.Select(m => m.Name));

        var ready = await world.StateAsync("PUT", $"parties/{created.Id}/status", world.Annas, new PartyStatus(MemberState.Ready, 0));
        Assert.Equal(MemberState.Ready, ready.Members[1].State);

        var started = await world.CommandAsync(world.Sams, created.Id, PartyCommandKind.Start, null);
        Assert.True(started.Started && started.Playing);

        var paused = await world.CommandAsync(world.Annas, created.Id, PartyCommandKind.Pause, started.Seq);
        Assert.False(paused.Playing);

        var sought = await world.CommandAsync(world.Sams, created.Id, PartyCommandKind.Seek, paused.Seq, 1200);
        Assert.Equal(1200, sought.PositionS);

        var sams = await world.StateAsync("GET", $"parties/{created.Id}", world.Sams);
        var annas = await world.StateAsync("GET", $"parties/{created.Id}", world.Annas);
        Assert.Equal(sought.Seq, sams.Seq);
        Assert.Equal(sams.Seq, annas.Seq);
        Assert.Equal((1200d, false), (annas.PositionS, annas.Playing));

        Assert.Equal(HttpStatusCode.NoContent, (await world.SendAsync("POST", $"parties/{created.Id}/leave", world.Annas)).StatusCode);
        Assert.Equal(["Sam"], (await world.StateAsync("GET", $"parties/{created.Id}", world.Sams)).Members.Select(m => m.Name));
    }

    [Fact]
    public async Task Next_MovesEveryoneToTheFollowingEpisode()
    {
        await using var world = await World.StartAsync();
        var fixture = world.Fixture;
        var show = fixture.Show("Skippy", 201, 3);
        var e1 = await fixture.AddFileAsync(world.Open, "Skippy.S01E01.mkv", show, (1, 1));
        var e2 = await fixture.AddFileAsync(world.Open, "Skippy.S01E02.mkv", show, (1, 2));
        var e3 = await fixture.AddFileAsync(world.Open, "Skippy.S01E03.mkv", show, (1, 3));
        // Sam's own progress points elsewhere in the show, and the next episode is already watched.
        var sam = world.Sams.Device.UserId;
        fixture.Progress.Save(sam, e3, 600, 2700);
        fixture.Progress.SetWatched(sam, e2, true);
        var room = await world.CreateAsync(world.Sams, e1);
        var joined = await world.StateAsync("POST", $"parties/{room.Id}/join", world.Annas);

        var moved = await world.CommandAsync(world.Sams, room.Id, PartyCommandKind.Next, joined.Seq);

        Assert.Equal((e2, false, 0d), (moved.FileId, moved.Started, moved.PositionS));
        Assert.Equal(["Sam", "Anna"], moved.Members.Select(m => m.Name));
        Assert.Equal(e2, (await world.StateAsync("GET", $"parties/{room.Id}", world.Annas)).FileId);
    }

    [Fact]
    public async Task StaleCommand_AnswersTheCurrentState()
    {
        await using var world = await World.StartAsync();
        var started = await world.StartedAsync();

        var answer = await world.CommandAsync(world.Annas, started.Id, PartyCommandKind.Pause, started.Seq - 1);

        Assert.True(answer.Playing);
        Assert.Equal(started.Seq, answer.Seq);
    }

    [Fact]
    public async Task GuestUnderHostOnly_ChangesNothing()
    {
        await using var world = await World.StartAsync();
        var started = await world.StartedAsync();
        var hostOnly = await world.StateAsync("PUT", $"parties/{started.Id}/control", world.Sams, new PartyControlRequest(PartyControl.HostOnly));
        Assert.Equal(PartyControl.HostOnly, hostOnly.Control);

        var paused = await world.CommandAsync(world.Annas, started.Id, PartyCommandKind.Pause, hostOnly.Seq);
        var control = await world.StateAsync("PUT", $"parties/{started.Id}/control", world.Annas, new PartyControlRequest(PartyControl.Anyone));

        Assert.Equal((true, hostOnly.Seq), (paused.Playing, paused.Seq));
        Assert.Equal((PartyControl.HostOnly, hostOnly.Seq), (control.Control, control.Seq));
    }

    [Theory]
    [InlineData(UnknownId)]
    [InlineData("not-a-room")]
    public async Task UnknownId_404(string id)
    {
        await using var world = await World.StartAsync();
        await world.CreateAsync(world.Sams, world.Film);

        await AssertEveryRoomRouteIs404(world, id, world.Sams);
        Assert.Equal(HttpStatusCode.NotFound, (await world.SendAsync("POST", "parties", world.Sams, new CreatePartyRequest(99999))).StatusCode);
    }

    [Fact]
    public async Task RoomForAFileInAFolderTheyLack_404()
    {
        await using var world = await World.StartAsync();
        var room = await world.CreateAsync(world.Sams, world.PrivateFilm);

        await AssertEveryRoomRouteIs404(world, room.Id, world.Annas);
        Assert.Empty((await (await world.SendAsync("GET", "parties", world.Annas)).Content.ReadFromJsonAsync<PartySummary[]>(ApiJson.Options, Ct))!);
        var create = await world.SendAsync("POST", "parties", world.Annas, new CreatePartyRequest(world.PrivateFilm));
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);

        // Leaving answers as it always does, and leaves Sam's room alone.
        Assert.Equal(HttpStatusCode.NoContent, (await world.SendAsync("POST", $"parties/{room.Id}/leave", world.Annas)).StatusCode);
        Assert.Equal(["Sam"], (await world.StateAsync("GET", $"parties/{room.Id}", world.Sams)).Members.Select(m => m.Name));
    }

    // A leave that comes late, after the device joined another room, leaves that other room alone.
    [Fact]
    public async Task Leave_ForAnotherRoom_LeavesNothing()
    {
        await using var world = await World.StartAsync();
        var first = await world.CreateAsync(world.Sams, world.Film);
        var second = await world.CreateAsync(world.Fixture.Devices.Issue(world.Anna.Id, "Tablet", "198.51.100.3"), world.Film);
        await world.StateAsync("POST", $"parties/{first.Id}/join", world.Annas);
        await world.StateAsync("POST", $"parties/{second.Id}/join", world.Annas);

        Assert.Equal(HttpStatusCode.NoContent, (await world.SendAsync("POST", $"parties/{first.Id}/leave", world.Annas)).StatusCode);

        Assert.Equal(world.Annas.Device.Id, (await world.StateAsync("GET", $"parties/{second.Id}", world.Annas)).You);
        Assert.Equal(["Sam"], (await world.StateAsync("GET", $"parties/{first.Id}", world.Sams)).Members.Select(m => m.Name));
    }

    [Fact]
    public async Task Chat_IsForThoseInTheRoom()
    {
        await using var world = await World.StartAsync();
        var room = await world.CreateAsync(world.Sams, world.Film);

        // Anna reaches the film, and isn't in the room.
        Assert.Equal(HttpStatusCode.NotFound, (await world.SendAsync("GET", $"parties/{room.Id}/messages", world.Annas)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SayAsync(world, room.Id, world.Annas, "Hi")).StatusCode);

        await world.StateAsync("POST", $"parties/{room.Id}/join", world.Annas);
        var said = await SayAsync(world, room.Id, world.Annas, "Hi");
        Assert.Equal(HttpStatusCode.OK, said.StatusCode);
        var line = (await said.Content.ReadFromJsonAsync<PartyMessage>(ApiJson.Options, Ct))!;
        Assert.Equal(("Hi", "Anna", world.Annas.Device.Id), (line.Text, line.Name, line.From));
        Assert.Equal(["Sam opened the room", "Anna joined", "Hi"], (await ReadAsync(world, room.Id, world.Sams)).Select(m => m.Text));
        Assert.Equal([line], await ReadAsync(world, room.Id, world.Sams, after: line.Id - 1));

        await world.StateAsync(
            "PUT", $"parties/{room.Id}/members/{world.Annas.Device.Id}", world.Sams, new PartyModerationRequest(PartyModeration.Block));
        Assert.Equal(HttpStatusCode.NotFound, (await world.SendAsync("GET", $"parties/{room.Id}/messages", world.Annas)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SayAsync(world, room.Id, world.Annas, "Hi")).StatusCode);
    }

    [Fact]
    public async Task Chat_RefusesTooLongAndTooMuch()
    {
        await using var world = await World.StartAsync();
        var room = await world.CreateAsync(world.Sams, world.Film);

        var tooLong = await SayAsync(world, room.Id, world.Sams, new string('a', PartyText.LongestMessage + 1));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.OK, (await SayAsync(world, room.Id, world.Sams, "Hi")).StatusCode);
        Assert.Equal(ApiErrorCode.Busy, await ServerFixture.CodeOf(await SayAsync(world, room.Id, world.Sams, "Hi")));
    }

    private static Task<HttpResponseMessage> SayAsync(World world, string id, IssuedDevice who, string text) =>
        world.SendAsync("POST", $"parties/{id}/messages", who, new PartyMessageRequest(text));

    private static async Task<List<PartyMessage>> ReadAsync(World world, string id, IssuedDevice who, long after = 0)
    {
        var response = await world.SendAsync("GET", $"parties/{id}/messages?after={after}", who);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<PartyMessage>>(ApiJson.Options, Ct))!;
    }

    private static async Task AssertEveryRoomRouteIs404(World world, string id, IssuedDevice who)
    {
        (string Method, string Route, object? Body)[] routes =
        [
            ("GET", $"parties/{id}", null),
            ("GET", $"parties/{id}/details", null),
            ("POST", $"parties/{id}/join", null),
            ("POST", $"parties/{id}/command", new PartyCommand(PartyCommandKind.Pause, null, 1)),
            ("PUT", $"parties/{id}/control", new PartyControlRequest(PartyControl.HostOnly)),
            ("PUT", $"parties/{id}/members/1", new PartyModerationRequest(PartyModeration.Block)),
            ("PUT", $"parties/{id}/status", new PartyStatus(MemberState.Ready, 0)),
            ("GET", $"parties/{id}/messages", null),
            ("POST", $"parties/{id}/messages", new PartyMessageRequest("Hi")),
        ];
        foreach (var (method, route, body) in routes)
        {
            var response = await world.SendAsync(method, route, who, body);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {route} answered {response.StatusCode}.");
            Assert.Equal(ApiErrorCode.NotFound, await ServerFixture.CodeOf(response));
        }
    }

    [Theory]
    [InlineData("POST", "parties", "not json")]
    [InlineData("POST", "parties", "{}")]
    [InlineData("POST", "parties", "{\"fileId\":null}")]
    [InlineData("POST", "parties", "null")]
    [InlineData("POST", "parties/{id}/command", "{}")]
    [InlineData("POST", "parties/{id}/command", "{\"kind\":\"Dance\",\"seq\":1}")]
    [InlineData("POST", "parties/{id}/command", "{\"kind\":\"Pause\"}")]
    [InlineData("POST", "parties/{id}/command", "{\"kind\":\"Seek\",\"seq\":1}")]
    [InlineData("PUT", "parties/{id}/control", "{}")]
    [InlineData("PUT", "parties/{id}/control", "{\"control\":\"Sideways\"}")]
    [InlineData("PUT", "parties/{id}/status", "{}")]
    [InlineData("PUT", "parties/{id}/status", "{\"state\":\"Dancing\",\"positionS\":3}")]
    [InlineData("PUT", "parties/{id}/status", "[]")]
    [InlineData("POST", "parties/{id}/messages", "{}")]
    [InlineData("POST", "parties/{id}/messages", "{\"text\":7}")]
    [InlineData("POST", "parties/{id}/messages", "{\"text\":\" \\n\"}")]
    public async Task BadBodies_400(string method, string route, string body)
    {
        await using var world = await World.StartAsync();
        var room = await world.CreateAsync(world.Sams, world.Film);
        using var request = world.Fixture.Request(method, "/api/v1/" + route.Replace("{id}", room.Id, StringComparison.Ordinal), world.Sams.Token);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        var response = await world.Fixture.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiErrorCode.BadRequest, await ServerFixture.CodeOf(response));
        Assert.Equal(room.Seq, (await world.StateAsync("GET", $"parties/{room.Id}", world.Sams)).Seq);
    }

    [Fact]
    public async Task SignedOutMidSession_NextRequest401()
    {
        await using var world = await World.StartAsync();
        var started = await world.StartedAsync();

        world.Fixture.Service.SignOutDevice(world.Annas.Device.Id);

        Assert.Equal(["Sam"], (await world.StateAsync("GET", $"parties/{started.Id}", world.Sams)).Members.Select(m => m.Name));
        var status = await world.SendAsync("PUT", $"parties/{started.Id}/status", world.Annas, new PartyStatus(MemberState.Playing, 3));
        Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
    }

    [Fact]
    public async Task AccessTakenAwayMidSession_NextRequest404()
    {
        await using var world = await World.StartAsync();
        var started = await world.StartedAsync();

        world.Fixture.Service.SetFolders(world.Anna.Id, [world.Closed.Id]);

        Assert.Equal(["Sam"], (await world.StateAsync("GET", $"parties/{started.Id}", world.Sams)).Members.Select(m => m.Name));
        var status = await world.SendAsync("PUT", $"parties/{started.Id}/status", world.Annas, new PartyStatus(MemberState.Playing, 3));
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
    }

    [Fact]
    public async Task FileHiddenMidSession_EveryoneOverTheNetworkLeaves()
    {
        await using var world = await World.StartAsync();
        var started = await world.StartedAsync();

        world.Fixture.Owner.SetHidden(TargetKind.File, world.Film, true);

        // The recheck runs on the pool: a library edit can come from the UI thread.
        await Wait.UntilAsync(() => world.Fixture.Parties.List(Viewer.Owner).Count == 0, TimeSpan.FromSeconds(10));
        Assert.Empty(world.Fixture.Parties.List(Viewer.Owner));
        Assert.Equal(HttpStatusCode.NotFound, (await world.SendAsync("GET", $"parties/{started.Id}", world.Sams)).StatusCode);
    }

    [Fact]
    public async Task StoppingTheServer_EndsEverySession()
    {
        await using var world = await World.StartAsync();
        await world.StartedAsync();
        await world.CreateAsync(world.Fixture.Devices.Issue(world.Anna.Id, "Tablet", "198.51.100.3"), world.Film);
        Assert.Equal(2, world.Fixture.Parties.List(Viewer.Owner).Count);

        await world.Fixture.App.StopAsync(Ct);

        Assert.Empty(world.Fixture.Parties.List(Viewer.Owner));
    }
}
