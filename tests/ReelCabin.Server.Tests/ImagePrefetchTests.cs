using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server.Tests;

/// <summary>The posters and stills fetched ahead of time, so viewers have them with no internet.</summary>
public sealed class ImagePrefetchTests
{
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fetches_Posters_AndTheStillsOfStoredSeasons()
    {
        await using var world = await World.OpenAsync();

        await world.Prefetch().RunAsync(Ct);

        Assert.Equal(["w300/still1.jpg", "w342/movie.jpg", "w342/show.jpg"], world.Asked);
    }

    [Fact]
    public async Task Skips_WhatIsOnDisk_AndWhatIsHidden()
    {
        await using var world = await World.OpenAsync();
        var prefetch = world.Prefetch();
        await prefetch.RunAsync(Ct);
        world.Fixture.Owner.SetHidden(TargetKind.Title, world.ShowId, true);
        File.Delete(Path.Combine(world.Fixture.ImagesDir, "w300still1.jpg"));
        world.Clear();

        await prefetch.RunAsync(Ct);

        Assert.Empty(world.Asked);
    }

    [Fact]
    public async Task Offline_FetchesNothing()
    {
        await using var world = await World.OpenAsync();
        world.Fixture.Connectivity.ReportOffline();

        await world.Prefetch().RunAsync(Ct);

        Assert.Empty(world.Asked);
    }

    [Fact]
    public async Task AFullCache_FetchesNothing()
    {
        await using var world = await World.OpenAsync();

        await world.Prefetch(maxBytes: 0).RunAsync(Ct);

        Assert.Empty(world.Asked);
    }

    [Fact]
    public async Task Kept_RunsAfterAStart_AndAgainAfterTheLibraryChanges()
    {
        await using var world = await World.OpenAsync();
        var time = new SteppedClock();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var keeping = world.Prefetch(time: time).KeepAsync(stop.Token);
        Assert.Empty(world.Asked);

        await SettleWaitsOutAsync(time);
        await Wait.UntilAsync(() => world.Asked.Count == 3, Within);

        File.Delete(Path.Combine(world.Fixture.ImagesDir, "w342movie.jpg"));
        world.Clear();
        world.Fixture.Owner.Rename(TargetKind.Title, world.MovieId, "Renamed");

        await SettleWaitsOutAsync(time);
        await Wait.UntilAsync(() => world.Asked.Contains("w342/movie.jpg"), Within);

        await stop.CancelAsync();
        await keeping.WaitAsync(Within, Ct);
    }

    [Fact]
    public async Task AHostThatAsksToWait_EndsThePass()
    {
        await using var world = await World.OpenAsync();
        world.AskToWait = TimeSpan.FromHours(1);

        await world.Prefetch().RunAsync(Ct);

        Assert.Single(world.Asked);
    }

    [Fact]
    public async Task Kept_GoesOnOnceTheHostTakesRequestsAgain()
    {
        await using var world = await World.OpenAsync();
        var time = new SteppedClock();
        world.AskToWait = TimeSpan.FromHours(1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var keeping = world.Prefetch(time: time).KeepAsync(stop.Token);
        await SettleWaitsOutAsync(time);
        await Wait.UntilAsync(() => world.Asked.Count == 1, Within);

        world.AskToWait = null;
        world.Clear();
        await SettleWaitsOutAsync(time); // the hour
        await SettleWaitsOutAsync(time);
        await Wait.UntilAsync(() => world.Asked.Count == 3, Within);

        await stop.CancelAsync();
        await keeping.WaitAsync(Within, Ct);
    }

    /// <summary>
    /// Waits until the prefetch waits for the library to settle, the one timer on its clock, then moves the clock by
    /// exactly that wait.
    /// </summary>
    private static async Task SettleWaitsOutAsync(SteppedClock time)
    {
        await Wait.UntilAsync(() => time.Armed.Count == 1, Within, "the prefetch waits for the library to settle");
        time.Advance(time.Armed[0]);
    }

    /// <summary>A movie and a show with files, one season of the show stored, and a TMDB that serves every image.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly Images _handler = new();
        private readonly HttpClient _http;

        private World(ServerFixture fixture)
        {
            Fixture = fixture;
            _http = new HttpClient(_handler);
        }

        public ServerFixture Fixture { get; }

        public int MovieId { get; private set; }

        public int ShowId { get; private set; }

        public List<string> Asked => [.. _handler.Asked.Order(StringComparer.Ordinal)];

        public static async Task<World> OpenAsync()
        {
            var fixture = new ServerFixture();
            var world = new World(fixture);
            var folder = fixture.AddFolder("films");
            world.MovieId = fixture.Titles.Upsert(
                new TitleDetails(11, TitleKind.Movie, "Heat", 1995, null, "About.", 8.0, "/movie.jpg", 100, []));
            world.ShowId = fixture.Titles.Upsert(
                new TitleDetails(22, TitleKind.Show, "Brassic", 2019, null, "About.", 8.0, "/show.jpg", 45, [1]));
            var season = new SeasonDetails(1, [
                new EpisodeDetails(1, 1, "One", 45, null, StillPath: "/still1.jpg"),
                new EpisodeDetails(1, 2, "Two", 45, null),
            ]);
            fixture.Titles.UpsertEpisodes(world.ShowId, season);
            new MetadataCacheStore(fixture.Db).PutSeason(CacheScope.Library, 22, season, DateTimeOffset.UtcNow, null);
            await fixture.AddFileAsync(folder, "Heat (1995).mkv", world.MovieId);
            await fixture.AddFileAsync(folder, "Brassic S01E01.mkv", world.ShowId, (1, 1));
            return world;
        }

        public ImagePrefetch Prefetch(long maxBytes = long.MaxValue, TimeProvider? time = null) => new(
            Fixture.Owner,
            Fixture.Titles,
            new MetadataCacheStore(Fixture.Db),
            new ImageCache(_http, Fixture.Connectivity, Fixture.ImagesDir, time, maxBytes),
            Fixture.Connectivity,
            time);

        /// <summary>When set, the image host answers every request with 429 and this wait.</summary>
        public TimeSpan? AskToWait { set => _handler.AskToWait = value; }

        public void Clear() => _handler.Asked.Clear();

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await Fixture.DisposeAsync();
        }

        private sealed class Images : HttpMessageHandler
        {
            public ConcurrentQueue<string> Asked { get; } = new();

            public TimeSpan? AskToWait { get; set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var asked = AskToWait; // before the request can be seen, so a test that saw it can change this for the next one

                // "/t/p/w342/name.jpg" without the two leading segments.
                Asked.Enqueue(string.Concat(request.RequestUri!.Segments.Skip(3)));
                if (asked is { } wait)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Headers = { RetryAfter = new RetryConditionHeaderValue(wait) },
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
            }
        }
    }
}
