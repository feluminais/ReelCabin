using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server.Tests;

/// <summary>The collection routes: each account has its own, and two devices of one account never undo each other unseen.</summary>
public sealed class CollectionEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        private World(ServerFixture fixture) => Fixture = fixture;

        public ServerFixture Fixture { get; }

        public int Heat { get; private set; }

        public int Up { get; private set; }

        /// <summary>In a folder Sam may not reach.</summary>
        public int Ronin { get; private set; }

        public string Phone { get; private set; } = null!;

        public string Tablet { get; private set; } = null!;

        public string OwnerPhone { get; private set; } = null!;

        public static async Task<World> CreateAsync()
        {
            var fixture = await ServerFixture.StartTestHostAsync();
            var open = fixture.AddFolder("open");
            var closed = fixture.AddFolder("closed");
            var world = new World(fixture)
            {
                Heat = fixture.Movie("Heat", 101),
                Up = fixture.Movie("Up", 102),
                Ronin = fixture.Movie("Ronin", 301),
            };
            await fixture.AddFileAsync(open, "Heat (1995).mkv", world.Heat);
            await fixture.AddFileAsync(open, "Up (2009).mkv", world.Up);
            await fixture.AddFileAsync(closed, "Ronin (1998).mkv", world.Ronin);
            var sam = fixture.NewPerson("Sam", [open.Id]);
            world.Phone = fixture.Devices.Issue(sam.Id, "Phone", "198.51.100.1").Token;
            world.Tablet = fixture.Devices.Issue(sam.Id, "Tablet", "198.51.100.1").Token;
            world.OwnerPhone = fixture.Devices.Issue(LibraryDatabase.OwnerId, "Phone", "198.51.100.1").Token;
            return world;
        }

        public ValueTask DisposeAsync() => Fixture.DisposeAsync();

        public async Task<(HttpStatusCode Status, string Body)> SendAsync(string token, HttpMethod method, string route, object? body = null)
        {
            using var request = Fixture.Request(method.Method, "/api/v1/" + route, token);
            if (body is not null) request.Content = JsonContent.Create(body, options: ApiJson.Options);
            var response = await Fixture.Client.SendAsync(request, Ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        public async Task<CollectionView> EditAsync(string token, HttpMethod method, string route, object? body = null)
        {
            var (status, json) = await SendAsync(token, method, route, body);
            Assert.Equal(HttpStatusCode.OK, status);
            return JsonSerializer.Deserialize<CollectionView>(json, ApiJson.Options)!;
        }

        public async Task<List<CollectionView>> ListAsync(string token) =>
            JsonSerializer.Deserialize<List<CollectionView>>((await SendAsync(token, HttpMethod.Get, "collections")).Body, ApiJson.Options)!;

        public async Task AssertRefusedAsync(HttpStatusCode status, ApiErrorCode code, string token, HttpMethod method, string route, object? body = null)
        {
            var refused = await SendAsync(token, method, route, body);
            Assert.Equal(status, refused.Status);
            Assert.Equal(code, JsonSerializer.Deserialize<ApiErrorBody>(refused.Body, ApiJson.Options)!.Code);
        }

        public Task AssertChangedElsewhereAsync(string token, HttpMethod method, string route, object? body = null) =>
            AssertRefusedAsync(HttpStatusCode.Conflict, ApiErrorCode.CollectionChanged, token, method, route, body);
    }

    [Fact]
    public async Task ACollection_IsMadeFilledRenamedAndDeleted_WithItsRevisionInEachAnswer()
    {
        await using var world = await World.CreateAsync();

        var made = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest(" Crime ", [world.Heat]));
        Assert.Equal(("Crime", 1, "Heat"), (made.Name, made.Revision, Assert.Single(made.Titles).Name));

        var added = await world.EditAsync(world.Phone, HttpMethod.Post, $"collections/{made.Id}/titles", new CollectionTitlesRequest([world.Up], made.Revision));
        Assert.Equal([world.Heat, world.Up], added.Titles.Select(t => t.TitleId));

        var ordered = await world.EditAsync(world.Phone, HttpMethod.Put, $"collections/{made.Id}/order", new CollectionOrderRequest([world.Up, world.Heat]));
        Assert.Equal([world.Up, world.Heat], ordered.Titles.Select(t => t.TitleId));

        var removed = await world.EditAsync(
            world.Phone, HttpMethod.Post, $"collections/{made.Id}/titles/remove", new CollectionTitlesRequest([world.Heat], added.Revision));
        var renamed = await world.EditAsync(world.Phone, HttpMethod.Put, $"collections/{made.Id}", new RenameCollectionRequest("Balloons", removed.Revision));
        Assert.Equal(("Balloons", world.Up), (renamed.Name, Assert.Single(renamed.Titles).TitleId));

        Assert.Equal(HttpStatusCode.NoContent, (await world.SendAsync(world.Phone, HttpMethod.Delete, $"collections/{made.Id}?revision={renamed.Revision}")).Status);
        Assert.Empty(await world.ListAsync(world.Phone));
    }

    [Fact]
    public async Task AccountsNeverSeeOrChangeEachOthersCollections()
    {
        await using var world = await World.CreateAsync();
        var owners = world.Fixture.Owner.CreateCollection("Mine", [world.Heat, world.Ronin]);
        var sams = (await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Sam's"))).Id;

        Assert.Equal([owners], (await world.ListAsync(world.OwnerPhone)).Select(c => c.Id));
        Assert.Equal([sams], (await world.ListAsync(world.Tablet)).Select(c => c.Id));

        foreach (var (token, id) in new[] { (world.Phone, owners), (world.OwnerPhone, sams) })
        {
            const HttpStatusCode Gone = HttpStatusCode.NotFound;
            await world.AssertRefusedAsync(Gone, ApiErrorCode.NotFound, token, HttpMethod.Put, $"collections/{id}", new RenameCollectionRequest("Taken", 1));
            await world.AssertRefusedAsync(Gone, ApiErrorCode.NotFound, token, HttpMethod.Post, $"collections/{id}/titles", new CollectionTitlesRequest([world.Up], 1));
            await world.AssertRefusedAsync(Gone, ApiErrorCode.NotFound, token, HttpMethod.Post, $"collections/{id}/titles/remove", new CollectionTitlesRequest([world.Heat], 1));
            await world.AssertRefusedAsync(Gone, ApiErrorCode.NotFound, token, HttpMethod.Put, $"collections/{id}/order", new CollectionOrderRequest([world.Heat]));
            await world.AssertRefusedAsync(Gone, ApiErrorCode.NotFound, token, HttpMethod.Put, $"collections/{id}/look", new CollectionLookRequest("#C9483F"));
            await world.AssertRefusedAsync(
                Gone, ApiErrorCode.NotFound, token, HttpMethod.Put, $"collections/{id}/filter", new CollectionFilterRequest(new TitleFilter(Text: "u")));

            // Answers as for one that is gone already, and leaves it.
            Assert.Equal(HttpStatusCode.NoContent, (await world.SendAsync(token, HttpMethod.Delete, $"collections/{id}?revision=1")).Status);
        }

        Assert.Equal(("Mine", 2, (string?)null), Assert.Single((await world.ListAsync(world.OwnerPhone)).Select(c => (c.Name, c.Titles.Count, c.Look.Color))));
        Assert.Equal(("Sam's", 0, (string?)null), Assert.Single((await world.ListAsync(world.Phone)).Select(c => (c.Name, c.Titles.Count, c.Look.Color))));
    }

    [Fact]
    public async Task AFoldersColor_IsSetAndTakenBack_AndLeavesTheRevision()
    {
        await using var world = await World.CreateAsync();
        var made = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Crime", [world.Heat]));

        async Task<string?> SetAsync(string? color)
        {
            var now = await world.EditAsync(world.Phone, HttpMethod.Put, $"collections/{made.Id}/look", new CollectionLookRequest(color));
            Assert.Equal((made.Name, made.Revision, 1), (now.Name, now.Revision, now.Titles.Count));
            Assert.Equal(now.Look, Assert.Single(await world.ListAsync(world.Tablet)).Look);
            return now.Look.Color;
        }

        Assert.Equal("#C9483F", await SetAsync("#C9483F"));
        Assert.Equal(CollectionLook.ThemeColor, await SetAsync(CollectionLook.ThemeColor));
        Assert.Null(await SetAsync(null));
        await world.AssertRefusedAsync(
            HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, world.Phone, HttpMethod.Put, $"collections/{made.Id}/look", new CollectionLookRequest("red"));
    }

    [Fact]
    public async Task AFilter_HoldsWhatTheAccountCanReach_AndWhatIsTakenOutStaysOut()
    {
        await using var world = await World.CreateAsync();
        var movies = new TitleFilter(Kind: TitleKind.Movie);

        var made = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("All", Filter: movies));
        Assert.Equal(new[] { world.Heat, world.Up }.Order(), made.Titles.Select(t => t.TitleId).Order()); // not Ronin
        Assert.Equal(movies.ToJson(), made.Filter!.ToJson());

        var without = await world.EditAsync(
            world.Phone, HttpMethod.Post, $"collections/{made.Id}/titles/remove", new CollectionTitlesRequest([world.Up], made.Revision));
        Assert.Equal(world.Heat, Assert.Single(without.Titles).TitleId);

        var named = await world.EditAsync(world.Tablet, HttpMethod.Put, $"collections/{made.Id}/filter", new CollectionFilterRequest(new TitleFilter(Text: "u")));
        Assert.Empty(named.Titles);
        var off = await world.EditAsync(world.Tablet, HttpMethod.Put, $"collections/{made.Id}/filter", new CollectionFilterRequest(null));
        Assert.Null(off.Filter);
        Assert.Empty(off.Titles);
    }

    [Fact]
    public async Task AFilterNoTitleCanBeAskedAbout_IsRefused()
    {
        await using var world = await World.CreateAsync();
        var id = (await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Crime"))).Id;
        TitleFilter[] wrong = [new() { Tags = [new TitleTag(TitleFields.Tagline, "heist")] }, new(Seen: (WatchState)9)];

        foreach (var filter in wrong)
        {
            await world.AssertRefusedAsync(
                HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, world.Phone, HttpMethod.Put, $"collections/{id}/filter", new CollectionFilterRequest(filter));
            await world.AssertRefusedAsync(
                HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("New", Filter: filter));
        }

        Assert.Null(Assert.Single(await world.ListAsync(world.Phone)).Filter);
    }

    [Fact]
    public async Task ATitleOutOfReach_IsNeitherAddedNorShown()
    {
        await using var world = await World.CreateAsync();

        var made = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Crime", [world.Ronin, world.Heat]));
        var added = await world.EditAsync(world.Phone, HttpMethod.Post, $"collections/{made.Id}/titles", new CollectionTitlesRequest([world.Ronin], 1));

        Assert.Equal((world.Heat, 1), (Assert.Single(added.Titles).TitleId, added.Revision));
    }

    // Both devices loaded the same state, then each changed it.
    [Fact]
    public async Task TwoDevices_OneRenames_TheOthersOlderEditsAreRefused_AndAFreshTryLands()
    {
        await using var world = await World.CreateAsync();
        var seen = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Comedies"));
        await world.EditAsync(world.Phone, HttpMethod.Put, $"collections/{seen.Id}", new RenameCollectionRequest("Crime", seen.Revision));

        await world.AssertChangedElsewhereAsync(world.Tablet, HttpMethod.Put, $"collections/{seen.Id}", new RenameCollectionRequest("Funny", seen.Revision));
        await world.AssertChangedElsewhereAsync(
            world.Tablet, HttpMethod.Post, $"collections/{seen.Id}/titles", new CollectionTitlesRequest([world.Up], seen.Revision));
        await world.AssertChangedElsewhereAsync(
            world.Tablet, HttpMethod.Post, $"collections/{seen.Id}/titles/remove", new CollectionTitlesRequest([world.Up], seen.Revision));
        await world.AssertChangedElsewhereAsync(world.Tablet, HttpMethod.Delete, $"collections/{seen.Id}?revision={seen.Revision}");

        var now = Assert.Single(await world.ListAsync(world.Tablet));
        Assert.Equal(("Crime", 0), (now.Name, now.Titles.Count));
        await world.EditAsync(world.Tablet, HttpMethod.Post, $"collections/{seen.Id}/titles", new CollectionTitlesRequest([world.Heat], now.Revision));
    }

    [Fact]
    public async Task TwoDevices_RacingToRename_OneIsTold()
    {
        await using var world = await World.CreateAsync();
        for (var round = 0; round < 5; round++)
        {
            var seen = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest($"Round {round}"));

            var answers = await Task.WhenAll(
                world.SendAsync(world.Phone, HttpMethod.Put, $"collections/{seen.Id}", new RenameCollectionRequest("From the phone", seen.Revision)),
                world.SendAsync(world.Tablet, HttpMethod.Put, $"collections/{seen.Id}", new RenameCollectionRequest("From the tablet", seen.Revision)));

            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.Status).Order());
            var won = answers[0].Status == HttpStatusCode.OK ? "From the phone" : "From the tablet";
            Assert.Equal(won, (await world.ListAsync(world.Phone)).Single(c => c.Id == seen.Id).Name);
        }
    }

    [Fact]
    public async Task TwoDevices_AddingDifferentTitlesAtOnce_BothLand()
    {
        await using var world = await World.CreateAsync();
        var seen = await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Both"));

        var answers = await Task.WhenAll(
            world.SendAsync(world.Phone, HttpMethod.Post, $"collections/{seen.Id}/titles", new CollectionTitlesRequest([world.Heat], seen.Revision)),
            world.SendAsync(world.Tablet, HttpMethod.Post, $"collections/{seen.Id}/titles", new CollectionTitlesRequest([world.Up], seen.Revision)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
        Assert.Equal(new[] { world.Heat, world.Up }.Order(), Assert.Single(await world.ListAsync(world.Phone)).Titles.Select(t => t.TitleId).Order());
    }

    [Fact]
    public async Task AnEditWithoutARevision_OrAName_IsRefused()
    {
        await using var world = await World.CreateAsync();
        var id = (await world.EditAsync(world.Phone, HttpMethod.Post, "collections", new CreateCollectionRequest("Crime"))).Id;
        var tooLong = new string('x', CollectionStore.MaxNameLength + 1);

        async Task Refused(HttpMethod method, string route, object? body = null) =>
            await world.AssertRefusedAsync(HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, world.Phone, method, route, body);

        await Refused(HttpMethod.Post, "collections", new CreateCollectionRequest(" "));
        await Refused(HttpMethod.Post, "collections", new CreateCollectionRequest(tooLong));
        await Refused(HttpMethod.Put, $"collections/{id}", new RenameCollectionRequest(tooLong, 1));
        await Refused(HttpMethod.Put, $"collections/{id}", new RenameCollectionRequest("Heists", null));
        await Refused(HttpMethod.Post, $"collections/{id}/titles", new CollectionTitlesRequest([world.Heat], null));
        await Refused(HttpMethod.Post, $"collections/{id}/titles/remove", new CollectionTitlesRequest(null, 1));
        await Refused(HttpMethod.Put, $"collections/{id}/order", new CollectionOrderRequest(null));
        await Refused(HttpMethod.Put, "collections/order", new CollectionOrderRequest(null));
        await Refused(HttpMethod.Delete, $"collections/{id}");
    }
}
