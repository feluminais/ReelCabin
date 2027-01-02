using System.Text.Json;
using Dapper;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>The viewer's library, search and images against the real server on a real TLS socket, over a seeded library.</summary>
public sealed class RemoteLibraryTests
{
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        private readonly string _imagesDir = Path.Combine(Path.GetTempPath(), "reelcabin-remote-images-" + Guid.NewGuid().ToString("N"));
        private readonly List<IDisposable> _disposables = [];

        private World(ServerFixture fixture, int port)
        {
            Fixture = fixture;
            Port = port;
        }

        public ServerFixture Fixture { get; }

        public int Port { get; }

        public FakeTimeProvider Clock { get; private init; } = null!;

        public Account Sam { get; private set; } = null!;

        public IssuedDevice Phone { get; private set; } = null!;

        public int Heat { get; private set; }

        public int HeatFile { get; private set; }

        public int Up { get; private set; }

        public int UpFile { get; private set; }

        public ConnectionMonitor Monitor { get; private set; } = null!;

        public ApiClient Client { get; private set; } = null!;

        public RemoteLibrary Library { get; private set; } = null!;

        public string ImagesDir => _imagesDir;

        public Viewer SamViewer => new(Sam.Id, null);

        /// <param name="monitorTime">A clock only the monitor uses, or null for the real one.</param>
        public static async Task<World> StartAsync(TimeProvider? monitorTime = null)
        {
            var clock = new FakeTimeProvider();
            var fixture = new ServerFixture(time: clock);
            var port = (await fixture.StartOnFreePortAsync(
                free => new SharingOptions(free, fixture.NewCertificate()) { LoopbackOnly = true }, Ct)).Port;
            var world = new World(fixture, port) { Clock = clock };
            var folder = fixture.AddFolder("films");
            world.Heat = fixture.Movie("Heat", 101);
            world.Up = fixture.Movie("Up", 102);
            world.HeatFile = await fixture.AddFileAsync(folder, @"Sub\Heat (1995).mkv", world.Heat);
            world.UpFile = await fixture.AddFileAsync(folder, "Up (2009).mkv", world.Up);
            world.Sam = fixture.NewPerson("Sam");
            world.Phone = fixture.Join(world.Sam);

            var endpoint = new ServerEndpoint("Library", [$"127.0.0.1:{port}"], CertificateStore.Fingerprint(fixture.NewCertificate()));
            ConnectionMonitor monitor = null!;
            var client = new ApiClient(endpoint, () => world.Phone.Token, happened => monitor.Report(happened));
            monitor = new ConnectionMonitor(client, monitorTime);
            world.Client = client;
            world.Monitor = monitor;
            world.Library = new RemoteLibrary(client, monitor);
            world._disposables.Add(client);
            world._disposables.Add(world.Library);
            return world;
        }

        public RemoteImages NewImages(TimeProvider? time = null) => new(Client, _imagesDir, time);

        public Task StartAgainAsync() =>
            Fixture.Server.StartAsync(new SharingOptions(Port, Fixture.NewCertificate()) { LoopbackOnly = true }, Ct);

        /// <summary>A client for a port nothing listens on.</summary>
        public ApiClient DeadClient()
        {
            var gone = new ClosedPort();
            _disposables.Add(gone);
            var endpoint = new ServerEndpoint(
                "Gone", [gone.Address], CertificateStore.Fingerprint(Fixture.NewCertificate()));
            var client = new ApiClient(endpoint, () => Phone.Token, _ => { }, connect: FastRefusal.ConnectAsync);
            _disposables.Add(client);
            return client;
        }

        public async Task<IAsyncDisposable> RunMonitorAsync()
        {
            var running = new Running(Monitor);
            await ReachAsync(ConnectionState.Connected);
            return running;
        }

        public async Task ReachAsync(ConnectionState state)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check()
            {
                if (Monitor.State == state) reached.TrySetResult();
            }

            Monitor.Changed += Check;
            try
            {
                Check();
                await reached.Task.WaitAsync(Within, Ct);
            }
            finally
            {
                Monitor.Changed -= Check;
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var disposable in _disposables) disposable.Dispose();
            await Fixture.DisposeAsync();
            if (Directory.Exists(_imagesDir)) Directory.Delete(_imagesDir, recursive: true);
        }
    }

    private sealed class Running : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        private readonly Task _run;

        public Running(ConnectionMonitor monitor) => _run = monitor.RunAsync(_stop.Token);

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _run.WaitAsync(Within, Ct);
            _stop.Dispose();
        }
    }

    [Fact]
    public async Task Collections_AreEditedThroughTheServer_WithTheLocalLibrarysRefusals()
    {
        await using var world = await World.StartAsync();
        var changes = 0;
        world.Library.Changed += () => changes++;

        var id = world.Library.CreateCollection("Crime", [world.Heat]);
        world.Library.AddToCollection(id, [world.Up], revision: 1);
        world.Library.ReorderCollection(id, [world.Up, world.Heat]);
        world.Library.RemoveFromCollection(id, [world.Heat], revision: 2);
        world.Library.RenameCollection(id, "Balloons", revision: 3);
        var other = world.Library.CreateCollection("Empty", []);
        world.Library.ReorderCollections([other, id]);

        var collections = world.Library.Collections(includeHidden: false);
        Assert.Equal(["Empty", "Balloons"], collections.Select(c => c.Name));
        Assert.Equal((4, world.Up), (collections[1].Revision, Assert.Single(collections[1].Titles).TitleId));
        Assert.Equal(7, changes);

        Assert.Throws<CollectionChangedException>(() => world.Library.RenameCollection(id, "Films", revision: 1));
        Assert.Throws<CollectionChangedException>(() => world.Library.DeleteCollection(id, revision: 1));
        world.Library.DeleteCollection(id, revision: 4);
        Assert.Throws<ArgumentException>(() => world.Library.RenameCollection(id, "Films", revision: 4));
        Assert.Equal(other, Assert.Single(world.Library.Collections(includeHidden: false)).Id);
        Assert.Empty(world.Fixture.Owner.Collections(includeHidden: true));
    }

    [Fact]
    public async Task AFilter_IsSetThroughTheServer()
    {
        await using var world = await World.StartAsync();
        var filter = new TitleFilter(Text: "heat");

        var id = world.Library.CreateCollection("Crime", [], filter);
        var made = Assert.Single(world.Library.Collections(includeHidden: false));
        Assert.Equal((world.Heat, filter.ToJson()), (Assert.Single(made.Titles).TitleId, made.Filter!.ToJson()));

        world.Library.SetCollectionFilter(id, new TitleFilter(Text: "up"));
        Assert.Equal(world.Up, Assert.Single(Assert.Single(world.Library.Collections(includeHidden: false)).Titles).TitleId);
        Assert.Throws<ArgumentException>(() => world.Library.SetCollectionFilter(id + 1, filter));
    }

    [Fact]
    public async Task AFilter_OnAServerFromBeforeThem_IsRefused_AndLeavesNoCollection()
    {
        await using var fixture = await ServerFixture.StartTestHostAsync();
        var asked = new List<string>();
        await using var api = await FakeApi.StartAsync(fixture.NewCertificate(), context =>
        {
            asked.Add($"{context.Request.Method} {context.Request.Path}");
            var route = context.Request.Path.Value!;
            return (context.Request.Method switch
            {
                "GET" => Results.Json(new List<CollectionView> { new(3, "Crime", []) }, ApiJson.Options),
                "POST" => Results.Json(new CollectionView(4, "New", []), ApiJson.Options),
                "DELETE" => Results.NoContent(),
                _ => Results.Json(ApiErrorBody.For(ApiErrorCode.NotFound), ApiJson.Options, statusCode: 404),
            }).ExecuteAsync(context);
        });
        using var client = ClientOf(api, fixture);
        using var library = new RemoteLibrary(client, new ConnectionMonitor(client));

        Assert.Throws<NotSupportedException>(() => library.SetCollectionFilter(3, new TitleFilter(Text: "u")));
        Assert.Throws<ArgumentException>(() => library.SetCollectionFilter(8, new TitleFilter(Text: "u")));
        Assert.Throws<NotSupportedException>(() => library.CreateCollection("New", [], new TitleFilter(Text: "u")));
        Assert.Equal("DELETE /api/v1/collections/4", asked[^1]);
    }

    private static ApiClient ClientOf(FakeApi api, ServerFixture fixture, TimeProvider? time = null)
    {
        var endpoint = new ServerEndpoint("Fake", [api.Address], CertificateStore.Fingerprint(fixture.NewCertificate()));
        return new ApiClient(endpoint, () => "token", _ => { }, time);
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, ApiJson.Options);

    [Fact]
    public async Task Home_Lists_MatchServer()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Progress.Save(world.Sam.Id, world.HeatFile, 600, 6000);
        var server = world.Fixture.Owner.ForViewer(world.SamViewer);

        var playing = world.Library.ContinueWatching(10);
        var recent = world.Library.RecentlyAdded(10);

        Assert.Equal(Json(server.ContinueWatching(10)), Json(playing));
        Assert.Equal(Json(server.RecentlyAdded(10)), Json(recent));
        Assert.Equal(Json(server.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true)), Json(world.Library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true)));
        Assert.Single(playing);
        Assert.Equal(2, recent.Count);
    }

    [Fact]
    public async Task AListThatDidNotChange_IsTheOneReadBefore()
    {
        await using var world = await World.StartAsync();
        IReadOnlyList<TitleCard> Movies() => world.Library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false);
        var first = Movies();

        Assert.Same(first, Movies());
        Assert.NotSame(first, world.Library.Titles(TitleKind.Movie, TitleSort.Year, includeHidden: false));

        world.Fixture.Owner.SetHidden(TargetKind.Title, world.Up, hidden: true);
        Assert.Equal(["Heat"], Movies().Select(t => t.Name));
    }

    // Servers up to 0.9 send no tag and compress nothing.
    [Fact]
    public async Task AServerWithoutTags_IsReadEachTime()
    {
        await using var fixture = new ServerFixture();
        var asked = new List<string>();
        await using var api = await FakeApi.StartAsync(fixture.NewCertificate(), context =>
        {
            asked.Add($"{context.Request.Headers.IfNoneMatch}|{context.Request.Headers.AcceptEncoding}");
            return Results.Json(new List<CollectionView>(), ApiJson.Options).ExecuteAsync(context);
        });
        using var client = ClientOf(api, fixture);
        using var library = new RemoteLibrary(client, new ConnectionMonitor(client));

        Assert.Empty(library.Collections(includeHidden: false));
        Assert.Empty(library.Collections(includeHidden: false));

        Assert.Equal(["|gzip", "|gzip"], asked);
    }

    [Fact]
    public async Task Home_Lists_PassTheLimit()
    {
        await using var world = await World.StartAsync();

        world.Fixture.Progress.Save(world.Sam.Id, world.HeatFile, 600, 6000);
        world.Fixture.Progress.Save(world.Sam.Id, world.UpFile, 600, 6000);

        Assert.Single(world.Library.RecentlyAdded(1));
        Assert.Equal(2, world.Library.RecentlyAdded(int.MaxValue).Count);
        Assert.Single(world.Library.ContinueWatching(1));
        Assert.Equal(2, world.Library.ContinueWatching(int.MaxValue).Count);
        Assert.Empty(world.Library.RecentlyAdded(1, TitleKind.Show));
        Assert.Empty(world.Library.ContinueWatching(1, TitleKind.Show));
        Assert.Single(world.Library.RecentlyAdded(1, TitleKind.Movie));
        Assert.Single(world.Library.ContinueWatching(1, TitleKind.Movie));
    }

    [Fact]
    public async Task Upcoming_RoundTrips()
    {
        await using var world = await World.StartAsync();
        var show = world.Fixture.Show("Weekly", 201, episodes: 1);
        world.Fixture.Titles.UpsertEpisodes(show, new SeasonDetails(2,
            [.. Enumerable.Range(1, 2).Select(n => new EpisodeDetails(2, n, "New", 45, new DateOnly(2027, 1, 3)))]));
        await world.Fixture.AddFileAsync(world.Fixture.Folders.All().Single(), "Weekly.S01E01.mkv", show, (1, 1));

        var item = Assert.Single(world.Library.Upcoming(new DateOnly(2027, 1, 2), 20));

        Assert.Equal((show, "S02E01-E02", new DateOnly(2027, 1, 3)), (item.Show.TitleId, item.EpisodeLabel, item.AirDate));
        Assert.Empty(world.Library.Upcoming(new DateOnly(2027, 1, 4), 20));
    }

    [Fact]
    public async Task Upcoming_OfAnOlderServer_IsEmpty()
    {
        await using var fixture = new ServerFixture();
        await using var api = await FakeApi.StartAsync(fixture.NewCertificate(),
            context => Results.Json(new ApiErrorBody(ApiErrorCode.NotFound), ApiJson.Options, statusCode: 404).ExecuteAsync(context));
        using var client = ClientOf(api, fixture);
        using var library = new RemoteLibrary(client, new ConnectionMonitor(client));

        Assert.Empty(library.Upcoming(new DateOnly(2027, 1, 2), 20));
    }

    [Fact]
    public async Task Title_RoundTrips_AllFields()
    {
        await using var world = await World.StartAsync();
        var server = world.Fixture.Owner.ForViewer(world.SamViewer).Title(world.Heat)!;

        var title = world.Library.Title(world.Heat)!;

        // The server leaves the folders above a file out of RelPath, so it is the one thing that differs.
        var expected = server with { Files = [.. server.Files.Select(f => f with { RelPath = Path.GetFileName(f.RelPath) })] };
        Assert.Equal(Json(expected), Json(title));
        Assert.Equal("Heat", title.Name);
        Assert.Equal("Heat (1995).mkv", Assert.Single(title.Files).RelPath);
        Assert.Equal(world.HeatFile, world.Library.NextEpisodeFileId(world.Heat));
    }

    [Fact]
    public async Task Title_Unknown_IsNull_LikeTheLocalLibrary()
    {
        await using var world = await World.StartAsync();

        Assert.Null(world.Fixture.Owner.ForViewer(world.SamViewer).Title(9999));
        Assert.Null(world.Library.Title(9999));
        Assert.Null(world.Library.NextEpisodeFileId(9999));
    }

    [Fact]
    public async Task SimilarTo_MatchesTheServer_AndIsEmptyForATitleThatIsGone()
    {
        await using var world = await World.StartAsync();
        var docter = new TitleFacts([], [], [new PersonRef(1, "Pete Docter")]);
        world.Fixture.Movie("Up", 102, docter);
        var soul = world.Fixture.Movie("Soul", 103, docter);
        var insideOut = world.Fixture.Movie("Inside Out", 104, docter);
        await world.Fixture.AddFileAsync(world.Fixture.Folders.All().Single(), "Soul (2020).mkv", soul);
        await world.Fixture.AddFileAsync(world.Fixture.Folders.All().Single(), "Inside Out (2015).mkv", insideOut);

        var similar = world.Library.SimilarTo(world.Up, 20);

        Assert.Equal([soul, insideOut], similar.Select(c => c.TitleId));
        Assert.Equal(Json(world.Fixture.Owner.ForViewer(world.SamViewer).SimilarTo(world.Up, 20)), Json(similar));
        Assert.Equal([soul], world.Library.SimilarTo(world.Up, 1).Select(c => c.TitleId));
        Assert.Empty(world.Library.SimilarTo(9999, 20));
    }

    // Servers up to 0.9 have no such route, and answer as they do for any other.
    [Fact]
    public async Task SimilarTo_AServerWithoutIt_IsEmpty()
    {
        await using var fixture = new ServerFixture();
        await using var api = await FakeApi.StartAsync(
            fixture.NewCertificate(), context => Results.Json(ApiErrorBody.For(ApiErrorCode.NotFound), ApiJson.Options, statusCode: 404).ExecuteAsync(context));
        using var client = ClientOf(api, fixture);
        using var library = new RemoteLibrary(client, new ConnectionMonitor(client));

        Assert.Empty(library.SimilarTo(1, 20));
        Assert.Equal(["/api/v1/titles/1/similar?limit=20"], api.Urls);
    }

    [Fact]
    public async Task SetTitleWatched_ReachesTheServer()
    {
        await using var world = await World.StartAsync();
        var title = world.Heat;

        world.Library.SetTitleWatched(title, [world.HeatFile], true);

        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
    }

    [Fact]
    public async Task SetWatched_ReachesServer()
    {
        await using var world = await World.StartAsync();
        var changed = 0;
        world.Library.Changed += () => changed++;

        world.Library.SetWatched(world.HeatFile, true);

        // The page that made the edit refreshes itself.
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
        Assert.Equal(0, changed);
        world.Library.SetWatched(world.HeatFile, false);
        Assert.False(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
    }

    [Fact]
    public async Task ResetProgress_ReachesTheServer_WhereUnwatchedAloneKeepsThePlace()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Progress.SaveIfNewer(world.Sam.Id, world.HeatFile, new ProgressEntry(600, 6000, true, world.Clock.GetUtcNow()));

        world.Library.SetWatched(world.HeatFile, false);
        Assert.Equal((false, 600.0), (Saved(world).Watched, Saved(world).PositionS));

        world.Library.ResetProgress(world.HeatFile);
        Assert.Equal((false, 0.0), (Saved(world).Watched, Saved(world).PositionS));

        Assert.Throws<ApiException>(() => world.Library.ResetProgress(9999));
    }

    private static Progress Saved(World world) => world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!;

    // A show of two episodes, the first left half-way by Sam.
    private static async Task<(int Show, int First, int Second)> AddShowAsync(World world)
    {
        var folder = world.Fixture.Folders.All().Single();
        var show = world.Fixture.Show("Severance", 201, 2);
        var first = await world.Fixture.AddFileAsync(folder, "s1e1.mkv", show, (1, 1));
        var second = await world.Fixture.AddFileAsync(folder, "s1e2.mkv", show, (1, 2));
        world.Fixture.Progress.SaveIfNewer(world.Sam.Id, first, new ProgressEntry(600, 3000, false, world.Clock.GetUtcNow().AddMinutes(-5)));
        return (show, first, second);
    }

    [Fact]
    public async Task SetShowWatched_MarksTheShowOnTheServer_AndTheViewerSeesItOnTheCardAndThePage()
    {
        await using var world = await World.StartAsync();
        var (show, first, second) = await AddShowAsync(world);
        var before = world.Fixture.Progress.Get(world.Sam.Id, first);

        world.Library.SetShowWatched(show, true);

        Assert.True(world.Library.Title(show)!.ShowMarkedWatched);
        var card = Assert.Single(world.Library.Titles(TitleKind.Show, TitleSort.Name, false));
        Assert.Equal((true, true), (card.Watched, card.State!.ShowMarkedWatched));
        Assert.Empty(world.Library.ContinueWatching(10));
        Assert.Equal(before, world.Fixture.Progress.Get(world.Sam.Id, first));
        Assert.Null(world.Fixture.Progress.Get(world.Sam.Id, second));
        Assert.False(world.Fixture.Owner.Title(show)!.ShowMarkedWatched); // the owner's own mark is another

        world.Library.SetShowWatched(show, false);

        Assert.False(world.Library.Title(show)!.ShowMarkedWatched);
        Assert.Equal(first, Assert.Single(world.Library.ContinueWatching(10)).FileId);
        Assert.Equal(before, world.Fixture.Progress.Get(world.Sam.Id, first));
        Assert.Throws<ApiException>(() => world.Library.SetShowWatched(world.Heat, true)); // a movie has no such mark
    }

    [Fact]
    public async Task SetShowEpisodesWatched_MarksEveryEpisodeOnTheServer()
    {
        await using var world = await World.StartAsync();
        var (show, first, second) = await AddShowAsync(world);

        world.Library.SetShowEpisodesWatched(show, true);

        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, first)!.Watched);
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, second)!.Watched);
        Assert.False(world.Library.Title(show)!.ShowMarkedWatched);

        world.Library.SetShowEpisodesWatched(show, false);

        Assert.Equal((false, 600.0), (world.Fixture.Progress.Get(world.Sam.Id, first)!.Watched, world.Fixture.Progress.Get(world.Sam.Id, first)!.PositionS));
        Assert.False(world.Fixture.Progress.Get(world.Sam.Id, second)!.Watched);
    }

    [Fact]
    public async Task MarkWatched_OnAShow_SetsItsOwnMark_AsTheLocalLibraryDoes()
    {
        await using var world = await World.StartAsync();
        var (show, first, second) = await AddShowAsync(world);
        var before = world.Fixture.Progress.Get(world.Sam.Id, first);

        world.Library.MarkWatched([show, world.Heat], [world.UpFile], watched: true);

        Assert.True(world.Library.Title(show)!.ShowMarkedWatched);
        Assert.Equal(before, world.Fixture.Progress.Get(world.Sam.Id, first));
        Assert.Null(world.Fixture.Progress.Get(world.Sam.Id, second));
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, world.UpFile)!.Watched);

        world.Library.MarkWatched([show, world.Heat], [], watched: false);

        Assert.False(world.Library.Title(show)!.ShowMarkedWatched);
        Assert.Equal(before, world.Fixture.Progress.Get(world.Sam.Id, first));
        Assert.False(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, world.UpFile)!.Watched);
    }

    [Fact]
    public async Task DismissRecent_ReachesServer()
    {
        await using var world = await World.StartAsync();
        var server = world.Fixture.Owner.ForViewer(world.SamViewer);
        Assert.Contains(server.RecentlyAdded(10), c => c.TitleId == world.Heat);
        var changed = 0;
        world.Library.Changed += () => changed++;

        world.Library.DismissRecent(world.Heat);
        world.Library.DismissRecent(9999);

        Assert.DoesNotContain(server.RecentlyAdded(10), c => c.TitleId == world.Heat);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task DismissContinue_ReachesServer_AndSaysWhenItCannot()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Progress.Save(world.Sam.Id, world.HeatFile, 600, 6000);
        var server = world.Fixture.Owner.ForViewer(world.SamViewer);
        var changed = 0;
        world.Library.Changed += () => changed++;

        world.Library.DismissContinue(world.Heat);

        Assert.Empty(server.ContinueWatching(10));
        Assert.Equal(1, changed);

        world.Library.RestoreContinue(world.Heat);

        Assert.Single(server.ContinueWatching(10));
        Assert.Equal(2, changed);
        Assert.Throws<ApiException>(() => world.Library.DismissContinue(9999));
        Assert.Equal(2, changed);
    }

    [Fact]
    public async Task ResetTitles_ReachesServer()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Progress.Save(world.Sam.Id, world.HeatFile, 600, 6000);
        var server = world.Fixture.Owner.ForViewer(world.SamViewer);
        Assert.Single(server.ContinueWatching(10));
        var changed = 0;
        world.Library.Changed += () => changed++;

        world.Library.ResetTitles([world.Heat]);

        Assert.Empty(server.ContinueWatching(10));
        Assert.Equal(1, changed);
        Assert.Equal(0, world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.PositionS);
    }

    [Fact]
    public async Task AChosenPoster_AndTheCardState_ReachAViewer_WithoutCollections()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Owner.CreateCollection("Mine", [world.Heat]);
        byte[] picture = [9, 8, 7, 6];
        world.Fixture.Owner.SetPosterImage(world.Heat, picture);
        var poster = world.Fixture.Owner.Poster(world.Heat)!.Path!;

        var cards = world.Library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false);
        var heat = cards.Single(c => c.TitleId == world.Heat);

        Assert.Equal(poster, heat.PosterPath);
        Assert.Equal(poster, world.Library.Title(world.Heat)!.PosterPath);
        Assert.True(heat.State!.CanPlay);
        Assert.Empty(world.Library.Collections(includeHidden: false));
        var images = new RemoteImages(world.Client, world.ImagesDir);
        var local = await images.GetAsync(poster, 342, Ct);
        Assert.Equal(picture, await File.ReadAllBytesAsync(local!, Ct));
        Assert.Equal(0, world.Fixture.ImageRequests); // the picture is the owner's own file: nothing went to TMDB
    }

    [Fact]
    public async Task Images_AFolderPastItsCap_LosesItsOldestFiles_WhenANewOneArrives()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Owner.SetPosterImage(world.Heat, [9, 8, 7, 6]);
        var poster = world.Fixture.Owner.Poster(world.Heat)!.Path!;
        var folder = Path.Combine(world.ImagesDir, "remote");
        Directory.CreateDirectory(folder);
        for (var i = 0; i < 10; i++)
        {
            var old = Path.Combine(folder, $"w342old{i}.jpg");
            await File.WriteAllBytesAsync(old, new byte[1000], Ct);
            File.SetLastWriteTimeUtc(old, new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
        }

        var images = new RemoteImages(world.Client, world.ImagesDir, maxFolderBytes: 5_000);

        var local = await images.GetAsync(poster, 342, Ct);

        // 10,004 bytes against a cap of 5,000: the oldest files go until four fifths of the cap is left.
        Assert.True(File.Exists(local));
        var left = Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(4, left.Count);
        Assert.Equal(["w342old7.jpg", "w342old8.jpg", "w342old9.jpg"], left.Where(n => n!.StartsWith("w342old", StringComparison.Ordinal)));
    }

    // A viewer's poster folder that refuses writes fails every card the same way: one entry, and no fetch that can't be kept.
    [Fact]
    public async Task Images_AFolderThatRefusesWrites_IsOneEntry_PausesTheFetching_AndLeavesWhenAWriteWorks()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Owner.SetPosterImage(world.Heat, [9, 8, 7, 6]);
        var poster = world.Fixture.Owner.Poster(world.Heat)!.Path!;
        var dir = Path.Combine(Path.GetTempPath(), "reelcabin-remote-images-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var folder = Path.Combine(dir, "remote");
        await File.WriteAllTextAsync(folder, "a file where the folder should be", Ct);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var hub = new ActivityHub();
        var images = new RemoteImages(world.Client, dir, clock, hub);
        try
        {
            Assert.Null(await images.GetAsync(poster, 342, Ct));
            Assert.Null(await images.GetAsync(poster, 780, Ct));

            var entry = Assert.Single(hub.Recent);
            Assert.StartsWith("Couldn't save posters: ", entry.Message);
            Assert.Equal($"Check that you can write to {folder} and that its disk has free space. The next try is in a minute.", entry.Hint);

            File.Delete(folder);
            Assert.Null(await images.GetAsync(poster, 780, Ct)); // still inside the pause

            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.NotNull(await images.GetAsync(poster, 780, Ct));

            Assert.Empty(hub.Recent);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MarkWatched_OnAMovieWatchedOnARemovedCopy_TakesItsMarkBack()
    {
        await using var world = await World.StartAsync();
        await world.Fixture.AddFileAsync(world.Fixture.Folders.All().Single(), "Heat (1995) 1080p.mkv", world.Heat);
        world.Library.SetWatched(world.HeatFile, true);
        using (var connection = world.Fixture.Db.Open())
            connection.Execute("DELETE FROM files WHERE id = @id", new { id = world.HeatFile });
        world.Fixture.Owner.NotifyChanged();
        Assert.True(world.Library.Title(world.Heat)!.Watched);

        world.Library.MarkWatched([world.Heat], [], watched: false);

        Assert.False(world.Library.Title(world.Heat)!.Watched);
    }

    [Fact]
    public async Task MarkWatched_OnATitle_MarksTheViewersOwnProgress()
    {
        await using var world = await World.StartAsync();
        var changes = 0;
        world.Library.Changed += () => changes++;

        world.Library.MarkWatched([world.Heat], [], watched: true);

        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
        Assert.Null(world.Fixture.Progress.Get(LibraryDatabase.OwnerId, world.HeatFile));
        Assert.True(changes >= 1);

        world.Library.MarkWatched([], [world.HeatFile], watched: false);
        Assert.False(world.Fixture.Progress.Get(world.Sam.Id, world.HeatFile)!.Watched);
    }

    [Fact]
    public async Task NeedsReview_And_Folders_AreFixed()
    {
        await using var world = await World.StartAsync();

        Assert.Empty(world.Library.NeedsReview());
        Assert.Equal(0, world.Library.NeedsReviewCount());
        var folder = Assert.Single(world.Library.Folders());
        Assert.Equal(string.Empty, folder.Path);
        Assert.False(folder.Unavailable);
    }

    [Fact]
    public async Task Changed_FiresOnEvent()
    {
        await using var world = await World.StartAsync();
        await using var running = await world.RunMonitorAsync();
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Library.Changed += () => heard.TrySetResult();

        // The server sends one 5 s after the first change.
        world.Fixture.Owner.NotifyChanged();
        world.Clock.Advance(TimeSpan.FromSeconds(5));

        await heard.Task.WaitAsync(Within, Ct);
    }

    [Fact]
    public async Task Changed_FiresOnReconnect()
    {
        var monitorClock = new SteppedClock();
        await using var world = await World.StartAsync(monitorClock);
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Library.Changed += () => heard.TrySetResult();

        await using var running = await world.RunMonitorAsync();
        await heard.Task.WaitAsync(Within, Ct);

        // The link drops and comes back: what changed meanwhile was never heard.
        heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await world.Fixture.Server.StopAsync();
        await world.ReachAsync(ConnectionState.Unreachable);
        Assert.False(heard.Task.IsCompleted);
        await world.StartAgainAsync();
        await Wait.UntilAsync(() => monitorClock.Armed.Count == 1, Within, "the monitor waits to try again");
        monitorClock.Advance(monitorClock.Armed[0]);

        await heard.Task.WaitAsync(Within, Ct);
    }

    [Fact]
    public async Task Search_ReturnsBothGroups()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Provider.Hits.Add(new SearchCandidate(101, TitleKind.Movie, "Heat", null, 1995, 50, 8.2, "/heat.jpg", "A thief.", 10));
        var search = new RemoteSearchService(world.Client);

        var results = await search.SearchAsync(" heat ", Ct);

        Assert.Equal(OnlineState.Ok, results.State);
        Assert.Equal(["Heat"], results.Library.Select(c => c.Name));
        var hit = Assert.Single(results.Online);
        Assert.Equal(101, hit.Candidate.TmdbId);
        Assert.Equal(world.Heat, hit.LibraryTitleId);
    }

    [Fact]
    public async Task Search_DiscoveryAndPersonCreditsRoundTripThroughTheServer()
    {
        await using var world = await World.StartAsync();
        var movie = new SearchCandidate(101, TitleKind.Movie, "Heat", null, 1995, 50, 8.2, null, null);
        world.Fixture.Provider.Hits.Add(movie);
        var part = new SearchCandidate(102, TitleKind.Show, "Saul", null, 2015, 50, 8.2, null, null, Role: "Saul") { Episodes = 63, ShowEpisodes = 63 };
        world.Fixture.Provider.Credits = new PersonCredits([movie with { Role = "Neil", Billing = 1 }, part], []);
        var search = new RemoteSearchService(world.Client);
        var filter = new TitleFilter(Text: "Heat", Genre: "Crime", Director: "Michael Mann", YearFrom: 1990, YearTo: 1999);

        var query = new DiscoverQuery(filter, 42, Directing: true);

        var found = await search.DiscoverAsync(query, Ct);
        var credits = await search.GetPersonCreditsAsync(42, Ct);

        Assert.Equal(movie, Assert.Single(found.Value!));
        Assert.Equal([movie with { Role = "Neil", Billing = 1 }, part], credits.Value!.Acting);
        Assert.All(credits.Value.Acting, c => Assert.Equal(PartSize.Main, c.PartSize)); // a viewer filters by it too
        Assert.Equal(2, world.Fixture.Provider.Discoveries.Count);
        Assert.All(world.Fixture.Provider.Discoveries, request => Assert.True(query.Asks(request.Query)));
    }

    [Fact]
    public async Task Search_DiscoveryCarriesEveryPartOfTheFilter()
    {
        await using var world = await World.StartAsync();
        var filter = new TitleFilter(Kind: TitleKind.Movie, MinRating: 6.5, Runtime: RuntimeBand.UpTo90, Language: "fr")
        {
            Tags = [new(TitleFields.Keywords, "heist: the big one"), new(TitleFields.Countries, "United States")],
        };
        var query = new DiscoverQuery(filter, Order: DiscoverOrder.Newest);

        await new RemoteSearchService(world.Client).DiscoverAsync(query, Ct);

        Assert.All(world.Fixture.Provider.Discoveries, request => Assert.True(query.Asks(request.Query)));
        Assert.NotEmpty(world.Fixture.Provider.Discoveries);
    }

    [Fact]
    public async Task APersonsDetails_RoundTripThroughTheServer()
    {
        await using var world = await World.StartAsync();
        var ann = new PersonDetails(42, "Ann", "Acting") { ProfilePath = "/ann.jpg", Birthday = new DateOnly(1970, 1, 2), Birthplace = "Rome" };
        world.Fixture.Provider.Person = ann;

        var answer = await new RemoteSearchService(world.Client).GetPersonAsync(42, Ct);

        Assert.Equal(ann, answer.Value);
    }

    [Fact]
    public async Task ViewerFacets_IncludeOnlyReachableCollectionFacts()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Movie("Heat", 101, new TitleFacts(["Crime"], [new PersonRef(1, "Al Pacino")], []));
        world.Fixture.Movie("Up", 102, new TitleFacts(["Secret genre"], [new PersonRef(2, "Secret Actor")], []));
        world.Fixture.Owner.SetHidden(TargetKind.Title, world.Up, true);
        var facets = new LocalFacetSearch(world.Library, null);

        Assert.Equal("Crime", Assert.Single(facets.Find("crime", 20)).Value);
        Assert.Equal("Al Pacino", Assert.Single(facets.Find("pacino", 20)).Value);
        Assert.Empty(facets.Find("secret", 20));
    }

    [Fact]
    public async Task Search_ShortOrEmptyQuery_SkipsTheOnlineGroup_AndCancelThrows()
    {
        await using var world = await World.StartAsync();
        var search = new RemoteSearchService(world.Client);

        var one = await search.SearchAsync("h", Ct);
        Assert.Equal(OnlineState.TooShort, one.State);
        Assert.Equal(["Heat"], one.Library.Select(c => c.Name));

        Assert.Empty((await search.SearchAsync("", Ct)).Library);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.SearchAsync("heat", new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task Search_OneRequestAnswersBothGroups()
    {
        await using var fixture = new ServerFixture();
        var heat = new TitleCard(1, TitleKind.Movie, "Heat", 1995, null, null, null, false, false, false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await using var api = await FakeApi.StartAsync(
            fixture.NewCertificate(), context => Results.Json(new SearchResults([heat], [], OnlineState.Ok), ApiJson.Options).ExecuteAsync(context));
        using var client = ClientOf(api, fixture);

        var results = await new RemoteSearchService(client).SearchAsync("heat", Ct);

        Assert.Equal(["Heat"], results.Library.Select(c => c.Name));
        Assert.Equal(["/api/v1/search?q=heat"], api.Urls);
    }

    [Fact]
    public async Task Search_OnlineLegFails_KeepsTheLibraryHits_AndSaysOffline()
    {
        await using var fixture = new ServerFixture();
        var heat = new TitleCard(1, TitleKind.Movie, "Heat", 1995, null, null, null, false, false, false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await using var api = await FakeApi.StartAsync(fixture.NewCertificate(), context =>
        {
            if (context.Request.Path.Value!.EndsWith("/search/local", StringComparison.Ordinal)) return Results.Json(new[] { heat }, ApiJson.Options).ExecuteAsync(context);

            context.Response.StatusCode = 500;
            return Task.CompletedTask;
        });
        using var client = ClientOf(api, fixture);

        var results = await new RemoteSearchService(client).SearchAsync("heat", Ct);

        Assert.Equal(OnlineState.Offline, results.State);
        Assert.Empty(results.Online);
        Assert.Equal(["Heat"], results.Library.Select(c => c.Name));
    }

    [Fact]
    public async Task Search_WhenTheOwnersSourceCannotAnswer_TheViewerLearnsWhy_AndWhenItEnds()
    {
        await using var world = await World.StartAsync();
        var free = new DateTimeOffset(2026, 12, 1, 14, 32, 0, TimeSpan.Zero);
        var problem = new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb, free);
        world.Fixture.Provider.Failure = new MetadataUnavailableException(problem.Reason, retryAt: free, service: ApiService.Omdb);
        var search = new RemoteSearchService(world.Client);

        var details = await search.GetOnlineDetailsAsync(101, TitleKind.Movie, Ct);
        var season = await search.GetOnlineSeasonAsync(7, 1, Ct);
        var results = await search.SearchAsync("heat", Ct);

        Assert.Equal((null, problem), (details.Value, details.Problem));
        Assert.Equal((null, problem), (season.Value, season.Problem));
        Assert.Equal((OnlineState.Limited, problem), (results.State, results.Problem));
    }

    [Fact]
    public async Task Search_OnlineDetails_AreNullWhenTheServerHasNone()
    {
        await using var world = await World.StartAsync();
        var details = new TitleDetails(101, TitleKind.Movie, "Heat", 1995, null, "A thief.", 8.2, "/heat.jpg", 170, []);
        world.Fixture.Provider.Titles[(101, TitleKind.Movie)] = details;
        world.Fixture.Provider.Seasons[(7, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 45, null)]);
        var search = new RemoteSearchService(world.Client);

        Assert.Equal(Json(details), Json((await search.GetOnlineDetailsAsync(101, TitleKind.Movie, Ct)).Value));
        Assert.Equal("Pilot", (await search.GetOnlineSeasonAsync(7, 1, Ct)).Value!.Episodes.Single().Name);

        // A miss makes the server think TMDB is offline, so these come last.
        Assert.Null((await search.GetOnlineDetailsAsync(555, TitleKind.Movie, Ct)).Value);
        Assert.Null((await search.GetOnlineSeasonAsync(7, 2, Ct)).Value);
    }

    [Fact]
    public async Task Search_DetailsWithCast_CarryEveryActor()
    {
        await using var world = await World.StartAsync();
        IReadOnlyList<CastMember> cast = [new CastMember(1, "Al Pacino", "Vincent Hanna", null, "/al.jpg")];
        world.Fixture.Provider.Titles[(101, TitleKind.Movie)] =
            new TitleDetails(101, TitleKind.Movie, "Heat", 1995, null, "A thief.", 8.2, "/heat.jpg", 170, [], Cast: cast);

        var details = await new RemoteSearchService(world.Client).GetDetailsWithCastAsync(101, TitleKind.Movie, Ct);

        Assert.Equal(cast, details.Value!.Cast);
    }

    [Fact]
    public async Task Search_ASeasonWithOmdbScores_AsksTheOwnersProviderForThem()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Provider.Seasons[(7, 1)] = new SeasonDetails(1,
            [new EpisodeDetails(1, 1, "Pilot", 45, null, ImdbRating: 8.4, ImdbFrom: ImdbOrigin.File) { OmdbRating = 8.5, OmdbVotes = 90 }]);
        var search = new RemoteSearchService(world.Client);

        Assert.NotNull((await search.GetOnlineSeasonAsync(7, 1, Ct)).Value);
        Assert.Empty(world.Fixture.Provider.OmdbScoreFetches);

        var season = (await search.GetOnlineSeasonAsync(7, 1, omdbScores: true, Ct)).Value; // the one kept without them does not answer
        Assert.Equal([(7, 1)], world.Fixture.Provider.OmdbScoreFetches);
        Assert.Equal(new ImdbRating(8.5, 90), season!.Episodes.Single().OmdbScore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Search_ASeasonIsKeptForTheRun_UnlessItCameWithoutSomeOfItsRatings(bool incomplete)
    {
        var world = await World.StartAsync();
        RemoteSearchService search;
        try
        {
            world.Fixture.Provider.Seasons[(7, 1)] = new SeasonDetails(1, [new EpisodeDetails(1, 1, "Pilot", 45, null)])
            {
                RatingsIssue = incomplete ? SeasonRatingsIssue.ImdbUnavailable : null,
            };
            search = new RemoteSearchService(world.Client);
            var first = (await search.GetOnlineSeasonAsync(7, 1, Ct)).Value;
            Assert.Equal(incomplete ? SeasonRatingsIssue.ImdbUnavailable : null, first!.RatingsIssue);
        }
        finally
        {
            await world.DisposeAsync();
        }

        // The server is gone: only a kept season can still be answered.
        SeasonDetails? again = null;
        var error = await Record.ExceptionAsync(async () => again = (await search.GetOnlineSeasonAsync(7, 1, Ct)).Value);
        Assert.Equal(incomplete, again is null);
        if (!incomplete) Assert.Null(error);
    }

    [Fact]
    public async Task Commands_LeaveOutAdminOnes()
    {
        await using var world = await World.StartAsync();
        var search = new RemoteSearchService(world.Client);

        Assert.Equal(["settings"], search.Commands("").Select(c => c.Id));
        Assert.Equal(["settings"], search.Commands("set").Select(c => c.Id));
        Assert.Empty(search.Commands("rescan"));
        Assert.Empty(search.Commands("hidden"));
    }

    [Fact]
    public async Task Images_CachedLocally_SecondCallSendsNothing()
    {
        await using var world = await World.StartAsync();
        Directory.CreateDirectory(world.Fixture.ImagesDir);
        await File.WriteAllBytesAsync(Path.Combine(world.Fixture.ImagesDir, "w342poster.jpg"), [1, 2, 3], Ct);
        var images = world.NewImages();

        var first = await images.GetAsync("/poster.jpg", 342, Ct);

        Assert.NotNull(first);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(first, Ct));
        Assert.StartsWith(Path.Combine(world.ImagesDir, "remote") + Path.DirectorySeparatorChar, first, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(first)!, "*.tmp"));

        // With the server gone, only the disk can answer.
        await world.Fixture.Server.StopAsync();
        Assert.Equal(first, await images.GetAsync("/poster.jpg", 342, Ct));
    }

    [Fact]
    public async Task Images_NotFound_IsAskedAgainAfterFiveMinutes()
    {
        await using var world = await World.StartAsync();
        var clock = new FakeTimeProvider();
        var images = world.NewImages(clock);

        Assert.Null(await images.GetAsync("/late.jpg", 342, Ct));

        // The server answers 404 for "TMDB is down" too, so the miss is not kept for good.
        Directory.CreateDirectory(world.Fixture.ImagesDir);
        await File.WriteAllBytesAsync(Path.Combine(world.Fixture.ImagesDir, "w342late.jpg"), [9], Ct);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Null(await images.GetAsync("/late.jpg", 342, Ct));
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.NotNull(await images.GetAsync("/late.jpg", 342, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Images_BodyOverTheLimit_IsNull_AndLeavesNoFile(bool declareLength)
    {
        await using var fixture = new ServerFixture();
        await using var api = await FakeApi.StartAsync(fixture.NewCertificate(), async context =>
        {
            const int chunks = 200;
            var chunk = new byte[64 * 1024];
            if (declareLength) context.Response.ContentLength = chunk.Length * chunks;
            try
            {
                for (var i = 0; i < chunks; i++) await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                // The client stopped reading, as it should.
            }
        });
        using var client = ClientOf(api, fixture);
        var dir = Path.Combine(Path.GetTempPath(), "reelcabin-remote-images-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Null(await new RemoteImages(client, dir).GetAsync("/huge.jpg", 342, Ct));
            Assert.Empty(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories));
            await Assert.ThrowsAsync<ServerUnreachableException>(() => client.GetBytesAsync("images/342/huge.jpg", 1024, Ct));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Images_BodyThatStalls_StopsAtTheDeadline()
    {
        await using var fixture = new ServerFixture();
        await using var api = await FakeApi.StartAsync(fixture.NewCertificate(), async context =>
        {
            await context.Response.Body.WriteAsync(new byte[10], context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await FakeApi.HangAsync(context);
        });
        var clock = new FakeTimeProvider();
        using var client = ClientOf(api, fixture, clock);

        var read = client.GetBytesAsync("images/342/slow.jpg", 1024 * 1024, Ct);
        while (api.Urls.IsEmpty) await Task.Delay(10, Ct);
        await Task.Delay(500, Ct);
        clock.Advance(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<ServerUnreachableException>(() => read.WaitAsync(Within, Ct));
    }

    [Theory]
    [InlineData("poster.jpg")]
    [InlineData("/")]
    [InlineData("/../poster.jpg")]
    [InlineData("/..\\poster.jpg")]
    [InlineData("/a/b.jpg")]
    [InlineData("//poster.jpg")]
    [InlineData("/a\\b.jpg")]
    [InlineData("/C:poster.jpg")]
    [InlineData("/poster.jpg\n")]
    [InlineData("/poster.gif")]
    [InlineData("/po..ster.jpg")]
    public async Task Images_UnsafePath_IsRefusedBeforeAnyFileIsMade(string posterPath)
    {
        await using var world = await World.StartAsync();
        var images = world.NewImages();

        Assert.Null(await images.GetAsync(posterPath, 342, Ct));
        Assert.False(Directory.Exists(world.ImagesDir));
    }

    [Fact]
    public async Task Images_WidthOutsideTheCache_Throws()
    {
        await using var world = await World.StartAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => world.NewImages().GetAsync("/poster.jpg", 500, Ct));
    }

    [Fact]
    public async Task Failures_Throw_ForBackgroundQuery()
    {
        await using var world = await World.StartAsync();
        var gone = new RemoteLibrary(world.DeadClient(), world.Monitor);

        Assert.Throws<ServerUnreachableException>(() => gone.ContinueWatching(10));
        Assert.Throws<ServerUnreachableException>(() => gone.RecentlyAdded(10));
        Assert.Throws<ServerUnreachableException>(() => gone.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false));
        Assert.Throws<ServerUnreachableException>(() => gone.Title(1));
        Assert.Throws<ServerUnreachableException>(() => gone.DismissRecent(1));
        Assert.Throws<ServerUnreachableException>(() => gone.ResetTitles([1]));
        Assert.Throws<ServerUnreachableException>(() => gone.SetWatched(1, true));
        Assert.Throws<ApiException>(() => world.Library.SetWatched(9999, true));
        await Assert.ThrowsAsync<ServerUnreachableException>(() => new RemoteSearchService(world.DeadClient()).SearchAsync("heat", Ct));
    }

    // On the handler's own connect, so a request to a server that stopped meets the real refusal, 2 s and all.
    public sealed class RealConnect
    {
        [Fact]
        public async Task Images_ServerHasNone_IsNull_AndServerGone_IsNull()
        {
            await using var world = await World.StartAsync();
            var images = world.NewImages();

            Assert.Null(await images.GetAsync("/missing.jpg", 342, Ct));
            await world.Fixture.Server.StopAsync();
            Assert.Null(await images.GetAsync("/other.jpg", 342, Ct));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => images.GetAsync("/third.jpg", 342, new CancellationToken(canceled: true)));
            Assert.False(Directory.Exists(Path.Combine(world.ImagesDir, "remote")) && Directory.GetFiles(Path.Combine(world.ImagesDir, "remote")).Length > 0);
        }
    }
}
