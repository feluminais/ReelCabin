using System.Collections.Concurrent;
using System.Net;
using ReelCabin.Addons;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Remote;
using ReelCabin.Tests;
using Microsoft.AspNetCore.Http;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>
/// A joined PC playing at a lower quality: the real client, proxy and server, with a module that converts nothing and a
/// player that only opens what it is given.
/// </summary>
public sealed class QualityPlaybackTests
{
    private static readonly QualityOffer Offer =
        new(2160, 18_400_000, [new("1080p", 1080, 8_000_000), new("720p", 720, 4_000_000), new("480p", 480, 1_500_000)]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- What a playlist may say ----

    [Fact]
    public void Playlist_OfAServerOfOurs_GoesThrough()
    {
        const string playlist = """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:4
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-PLAYLIST-TYPE:VOD
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-MAP:URI="init.mp4"
            #EXTINF:4.000,
            0.m4s
            #EXTINF:2.5,
            1.m4s
            #EXT-X-ENDLIST

            """;

        Assert.Equal(playlist.ReplaceLineEndings("\n"), QualityPlaylist.Check(playlist));
        Assert.Equal(playlist.ReplaceLineEndings("\n"), QualityPlaylist.Check(playlist.ReplaceLineEndings("\r\n")));
    }

    [Theory]
    [InlineData("http://example.com/0.m4s")]
    [InlineData("//example.com/0.m4s")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData(@"\\host\share\0.m4s")]
    [InlineData("../0.m4s")]
    [InlineData("/0.m4s")]
    [InlineData("a/0.m4s")]
    [InlineData("0.m4s?x=1")]
    [InlineData("0.m4s ")]
    [InlineData("0.srt")]
    [InlineData("index.m3u8")]
    [InlineData("#EXT-X-MAP:URI=\"http://example.com/init.mp4\"")]
    [InlineData("#EXT-X-MAP:URI=\"init.mp4\",BYTERANGE=\"1@0\"")]
    [InlineData("#EXT-X-KEY:METHOD=AES-128,URI=\"http://example.com/key\"")]
    [InlineData("#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",NAME=\"a\",URI=\"http://example.com/a.m3u8\"")]
    [InlineData("#EXT-X-STREAM-INF:BANDWIDTH=1")]
    [InlineData("#EXTINF:4,Heat")]
    [InlineData("#EXTINF:,")]
    [InlineData("#EXTINF:")]
    [InlineData("#EXT-X-VERSION:")]
    [InlineData("#EXT-X-VERSION:7\",URI=\"x")]
    [InlineData("# a comment")]
    public void Playlist_WithAnythingElse_IsRefused(string line) => Assert.Null(QualityPlaylist.Check($"#EXTM3U\n{line}\n#EXT-X-ENDLIST\n"));

    [Theory]
    [InlineData("")]
    [InlineData("0.m4s\n")]
    [InlineData("<html>")]
    public void Playlist_ThatIsNone_IsRefused(string text) => Assert.Null(QualityPlaylist.Check(text));

    // ---- The proxy ----

    [Fact]
    public async Task Proxy_AServerThatNamesAnotherHost_GetsNoPlayerToFollowIt()
    {
        await using var world = await Fake.StartAsync(context => context.Response.WriteAsync("#EXTM3U\n#EXTINF:4,\nhttp://example.com/0.m4s\n", Ct));

        using var response = await world.Player.GetAsync(world.Folder + "index.m3u8", Ct);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal((Fake.FileId, world.Url), await world.Failed);
    }

    [Theory]
    [InlineData("0.vtt")]
    [InlineData("00.m4s")]
    [InlineData("../../../me")]
    [InlineData("..%2F..%2Fme")]
    [InlineData("%2e%2e/me")]
    [InlineData("0.m4s/me")]
    [InlineData("")]
    public async Task Proxy_ANameItDoesNotKnow_IsNotAskedFor(string name)
    {
        await using var world = await Fake.StartAsync(context => context.Response.WriteAsync("secret", Ct));

        using var response = await world.Player.GetAsync(world.Folder + name, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(world.Asked);
    }

    [Fact]
    public async Task Proxy_NamesTheTypeItself()
    {
        await using var world = await Fake.StartAsync(context =>
        {
            context.Response.ContentType = "application/vnd.apple.mpegurl";
            return context.Response.WriteAsync("part", Ct);
        });

        using var part = await world.Player.GetAsync(world.Folder + "3.m4s", Ct);
        using var subtitle = await world.Player.GetAsync(world.Folder + "0.ass", Ct);

        Assert.Equal(("video/mp4", "application/octet-stream"), (part.Content.Headers.ContentType!.MediaType, subtitle.Content.Headers.ContentType!.MediaType));
        Assert.Equal("nosniff", Assert.Single(part.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal([$"/api/v1/quality/{Fake.Session}/3.m4s", $"/api/v1/quality/{Fake.Session}/0.ass"], world.Asked);
    }

    [Fact]
    public async Task Proxy_APartThatIsCut_ComesOutWhole()
    {
        byte[] part = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251))];
        await using var world = await Fake.StartAsync(async (context, count) =>
        {
            context.Response.ContentLength = part.Length;
            await context.Response.Body.WriteAsync(part.AsMemory(0, count == 1 ? 90_000 : part.Length), Ct);
            if (count > 1) return;

            await context.Response.Body.FlushAsync(Ct);
            await Task.Delay(100, Ct);
            context.Abort();
        });

        Assert.Equal(part, await world.Player.GetByteArrayAsync(world.Folder + "3.m4s", Ct));
        Assert.Equal(2, world.Asked.Count);
    }

    [Fact]
    public async Task Proxy_WaitsForAPlace()
    {
        await using var world = await Fake.StartAsync((context, count) =>
            count == 1 ? RefuseAsync(context, ApiErrorCode.QualityBusy) : context.Response.WriteAsync("part", Ct));

        Assert.Equal("part", await world.Player.GetStringAsync(world.Folder + "3.m4s", Ct));
    }

    [Fact]
    public async Task Proxy_ASubtitleThatFails_LeavesTheFilmAlone()
    {
        await using var world = await Fake.StartAsync(context => RefuseAsync(context, ApiErrorCode.NotFound));

        using (var subtitle = await world.Player.GetAsync(world.Folder + "0.ass", Ct)) Assert.Equal(HttpStatusCode.BadGateway, subtitle.StatusCode);
        Assert.Empty(world.Failures);

        using (var part = await world.Player.GetAsync(world.Folder + "0.m4s", Ct)) Assert.Equal(HttpStatusCode.BadGateway, part.StatusCode);
        Assert.Equal((Fake.FileId, world.Url), await world.Failed);
    }

    [Fact]
    public async Task Proxy_AReleasedPlayback_IsClosedOnTheServer_AndAnswersNoMore()
    {
        await using var world = await Fake.StartAsync(context => context.Response.WriteAsync("part", Ct));

        await world.Proxy.ReleaseQualityAsync(world.Folder);
        await world.Proxy.ReleaseQualityAsync(world.Folder);

        Assert.Equal([$"/api/v1/quality/{Fake.Session}"], world.Asked);
        using var response = await world.Player.GetAsync(world.Folder + "0.m4s", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Proxy_APlaybackTheServerLost_IsOpenedAgainOnce_BehindTheSameAddress()
    {
        const string next = "fedcba9876543210fedcba9876543210";
        await using var world = await Fake.StartAsync(async context =>
        {
            var path = context.Request.Path.Value!;
            if (HttpMethods.IsPost(context.Request.Method))
            {
                await Task.Delay(100, Ct);
                await Results.Json(new OpenQualityReply(next, $"quality/{next}/index.m3u8", []), ApiJson.Options).ExecuteAsync(context);
            }
            else if (path.Contains(Fake.Session, StringComparison.Ordinal)) await RefuseAsync(context, ApiErrorCode.NotFound);
            else await context.Response.WriteAsync(path[(path.LastIndexOf('/') + 1)..], Ct);
        });

        Assert.Equal(["0.m4s", "1.m4s"], await Task.WhenAll(
            world.Player.GetStringAsync(world.Folder + "0.m4s", Ct), world.Player.GetStringAsync(world.Folder + "1.m4s", Ct)));

        Assert.Single(world.Asked, $"/api/v1/files/{Fake.FileId}/quality");
        Assert.Empty(world.Failures);
        await world.Proxy.ReleaseQualityAsync(world.Folder);
        Assert.Equal($"/api/v1/quality/{next}", world.Asked.Last());
    }

    [Theory]
    [InlineData("../../me")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task Proxy_ASessionNameThatIsNone_IsRefused(string session)
    {
        await using var world = await Fake.StartAsync(context => context.Response.WriteAsync("part", Ct));

        Assert.Throws<StreamUnavailableException>(() => world.Proxy.QualityUrlFor(world.Url, session, Fake.Request));
    }

    // ---- Changing it ----

    [Fact]
    public async Task Pick_OpensTheFilmWhereItWas_WithItsSubtitles()
    {
        await using var world = await World.StartAsync();
        world.Player.Position = TimeSpan.FromSeconds(600.5);
        world.Player.AudioTrack = 1;

        await world.Quality.PickAsync("720p", Ct);

        var request = Assert.Single(world.Module.Playbacks).Request;
        Assert.Equal(("720p", 600.5, 1), (request.Choice, request.StartS, request.AudioTrack));
        var source = Assert.Single(world.Player.Opened);
        Assert.False(source.IsOriginal);
        Assert.Equal(1, source.AudioTrack);
        Assert.Equal([("eng", "Signs", true), ("ukr", null, false)], source.Subtitles.Select(s => (s.Language, s.Title, s.Default)));

        Assert.Equal(world.Module.Playbacks[0].Playlist, await world.GetAsync(source.Url));
        var part = await world.Http.GetByteArrayAsync(source.Url.Replace("index.m3u8", "3.m4s", StringComparison.Ordinal), Ct);
        Assert.Equal(Enumerable.Repeat((byte)3, FakeQuality.PartBytes), part);
        Assert.Equal([9, 1], await world.Http.GetByteArrayAsync(source.Subtitles[1].Url, Ct));
        Assert.Equal(("720p", "720p", false), (world.Quality.Menu.Picked, world.Quality.Menu.Playing, world.Quality.Menu.Changing));
    }

    [Fact]
    public async Task Pick_AgainAndBack_LeavesNothingOnTheServer()
    {
        await using var world = await World.StartAsync();

        await world.Quality.PickAsync("720p", Ct);
        await world.Quality.PickAsync("1080p", Ct);
        await Wait.UntilAsync(() => world.Module.Playbacks[0].Disposed);
        Assert.False(world.Module.Playbacks[1].Disposed);

        await world.Quality.PickAsync(QualityPick.Original, Ct);
        await Wait.UntilAsync(() => world.Module.Playbacks[1].Disposed);

        Assert.Equal((world.Url, true), (world.Player.Opened[^1].Url, world.Player.Opened[^1].IsOriginal));
        Assert.Equal(QualityPick.Original, world.Quality.Menu.Playing);
    }

    [Fact]
    public async Task Pick_ThatTheServerRefuses_ChangesNothing()
    {
        await using var world = await World.StartAsync();
        await world.Quality.PickAsync("720p", Ct);
        world.Module.Problem = new AddonException(AddonError.Busy);

        var e = await Assert.ThrowsAsync<ApiException>(() => world.Quality.PickAsync("1080p", Ct));

        Assert.Equal(ApiErrorCode.QualityBusy, e.Code);
        Assert.Equal(("720p", "720p", false), (world.Quality.Menu.Picked, world.Quality.Menu.Playing, world.Quality.Menu.Changing));
        Assert.NotEmpty(await world.GetAsync(world.Player.Opened[^1].Url));
        Assert.NotEmpty(await world.Http.GetByteArrayAsync(world.Player.Opened[^1].Url.Replace("index.m3u8", "2.m4s", StringComparison.Ordinal), Ct));
    }

    [Fact]
    public async Task Pick_ThatThePlayerCannotOpen_GoesOnWithTheOldOne()
    {
        await using var world = await World.StartAsync();
        await world.Quality.PickAsync("720p", Ct);
        world.Player.Problem = new InvalidOperationException("No.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Quality.PickAsync("1080p", Ct));

        Assert.True(world.Module.Playbacks[1].Disposed);
        Assert.False(world.Module.Playbacks[0].Disposed);
        Assert.NotEmpty(await world.Http.GetByteArrayAsync(world.Player.Opened[0].Url.Replace("index.m3u8", "2.m4s", StringComparison.Ordinal), Ct));
    }

    [Fact]
    public async Task Pick_ALaterOneOvertakes()
    {
        await using var world = await World.StartAsync();
        world.Player.Holds = new TaskCompletionSource();
        var first = world.Quality.PickAsync("720p", Ct);
        await Wait.UntilAsync(() => world.Player.Opened.Count == 1);

        var second = world.Quality.PickAsync("1080p", Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Wait.UntilAsync(() => world.Player.Opened.Count == 2);
        world.Player.Holds.SetResult();
        await second;

        Assert.Equal(("1080p", "1080p"), (world.Quality.Menu.Picked, world.Quality.Menu.Playing));
        Assert.Equal([true, false], world.Module.Playbacks.Select(playback => playback.Disposed));
    }

    [Fact]
    public async Task PickAudio_AsksForAnotherStream_AndTheOriginalKeepsThatTrack()
    {
        await using var world = await World.StartAsync();
        await world.Quality.PickAudioAsync(2, Ct);
        Assert.Empty(world.Player.Opened);

        await world.Quality.PickAsync("720p", Ct);
        await world.Quality.PickAudioAsync(2, Ct);
        await world.Quality.PickAsync(QualityPick.Original, Ct);

        Assert.Equal([null, 2], world.Module.Playbacks.Select(playback => playback.Request.AudioTrack));
        Assert.Equal(2, world.Player.Opened[^1].AudioTrack);
    }

    [Fact]
    public async Task AfterTheServerRestarted_ThePlaybackIsOpenedAgainAsItWas()
    {
        await using var world = await World.StartAsync();
        world.Player.AudioTrack = 1;
        await world.Quality.PickAsync("720p", Ct);
        await world.RestartAsync();

        Assert.NotEmpty(await world.GetAsync(world.Player.Opened[^1].Url));
        Assert.NotEmpty(await world.Http.GetByteArrayAsync(world.Player.Opened[^1].Url.Replace("index.m3u8", "2.m4s", StringComparison.Ordinal), Ct));

        Assert.Equal(2, world.Module.Playbacks.Count);
        Assert.Equal(world.Module.Playbacks[0].Request, world.Module.Playbacks[1].Request);
        await world.Quality.PickAsync(QualityPick.Original, Ct);
        await Wait.UntilAsync(() => world.Module.Playbacks[1].Disposed);
    }

    [Fact]
    public async Task ReleasingTheFile_ClosesItsPlayback()
    {
        await using var world = await World.StartAsync();
        await world.Quality.PickAsync("720p", Ct);

        world.Proxy.Release(world.Url);

        await Wait.UntilAsync(() => world.Module.Playbacks[0].Disposed);
    }

    [Fact]
    public async Task AnOfferThatCameTooLateForPlay_IsAskedForAgain()
    {
        await using var world = await World.StartAsync(source: null);
        Assert.Null(await world.Source.QualityOfAsync(world.Url, world.Player, Ct));
        Assert.Null(await world.Source.QualityOfAsync("http://127.0.0.1:1/other", world.Player, Ct));

        world.Module.Source = FakeQuality.Film;
        await File.WriteAllBytesAsync(world.FilePath, new byte[4096], Ct);

        Assert.NotNull(await world.Source.QualityOfAsync(world.Url, world.Player, Ct));
    }

    // ---- What the connection carries ----

    [Theory]
    [InlineData(30_000_000, QualityPick.Original)]
    [InlineData(20_000_000, "1080p")]
    [InlineData(10_000_000, "720p")]
    [InlineData(2_100_000, "480p")]
    // Below every one of them the smallest is still the best there is.
    [InlineData(500_000, "480p")]
    public void BestFor_LeavesAThirdToSpare(long speed, string best) => Assert.Equal(best, PlaybackQuality.BestFor(Offer, speed));

    [Fact]
    public async Task Auto_OnTheSameNetwork_IsTheFileItself_AndMeasuresNothing()
    {
        await using var world = await World.StartAsync();
        await world.Quality.PickAsync("720p", Ct);

        await world.Quality.PickAsync(QualityPick.Auto, Ct);

        Assert.Equal((QualityPick.Auto, QualityPick.Original), (world.Quality.Menu.Picked, world.Quality.Menu.Playing));
        Assert.Equal(QualityPick.Original, world.Quality.Menu.Recommended);
        Assert.Null(world.Quality.Menu.Speed);
    }

    [Fact]
    public async Task Test_ShowsTheSpeed_AndChangesNoStream()
    {
        await using var world = await World.StartAsync();
        var changes = 0;
        world.Quality.Changed += () => changes++;

        await world.Quality.TestAsync(Ct);

        var menu = world.Quality.Menu;
        Assert.True(menu.Speed!.BitsPerSecond > 1_000_000, $"{menu.Speed}");
        Assert.NotNull(menu.Recommended);
        Assert.True(changes > 0);
        Assert.Empty(world.Player.Opened);
    }

    [Fact]
    public async Task Test_OfASlowConnection_StopsInTime_AndLeavesTheStartOut()
    {
        // 300 KB at once, as from a buffer on the way, then 50 KB every 100 ms: 4 Mbps.
        await using var world = await Fake.StartAsync(async context =>
        {
            context.Response.ContentLength = 8 * 1024 * 1024;
            await context.Response.Body.WriteAsync(new byte[300_000], context.RequestAborted);
            while (true)
            {
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(100, context.RequestAborted);
                await context.Response.Body.WriteAsync(new byte[50_000], context.RequestAborted);
            }
        });

        var speed = await new ConnectionSpeedTest(world.Client).MeasureAsync(Ct);

        // A busy PC makes the server slower than it means to be, so only the upper end is close.
        Assert.InRange(speed!.BitsPerSecond, 500_000, 6_000_000);
    }

    [Fact]
    public async Task Test_OnAServerWithoutOne_IsNull()
    {
        await using var world = await Fake.StartAsync(context => RefuseAsync(context, ApiErrorCode.NotFound));

        Assert.Null(await new ConnectionSpeedTest(world.Client).MeasureAsync(Ct));
    }

    private static Task RefuseAsync(HttpContext context, ApiErrorCode code) => Results.Json(
        new ApiErrorBody(code), ApiJson.Options,
        statusCode: code == ApiErrorCode.QualityBusy ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status404NotFound).ExecuteAsync(context);

    /// <summary>The proxy in front of a server that answers as a test says, with one playback open.</summary>
    private sealed class Fake : IAsyncDisposable
    {
        public const int FileId = 7;
        public const string Session = "0123456789abcdef0123456789abcdef";
        public static readonly OpenQualityRequest Request = new("720p", 600, 1);

        private readonly ServerFixture _fixture;
        private readonly FakeApi _api;
        private readonly TaskCompletionSource<(int, string)> _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private Fake(ServerFixture fixture, FakeApi api)
        {
            _fixture = fixture;
            _api = api;
            Client = new ApiClient(new ServerEndpoint("Library", [api.Address], CertificateStore.Fingerprint(fixture.NewCertificate())), () => "token", _ => { });
            Proxy = new StreamProxy(Client);
            Proxy.StreamFailed += (fileId, url, code) =>
            {
                Failures.Enqueue(code);
                _failed.TrySetResult((fileId, url));
            };
            Url = Proxy.UrlFor(FileId, "Heat.mkv");
            Folder = Proxy.QualityUrlFor(Url, Session, Request);
        }

        public ApiClient Client { get; }

        public StreamProxy Proxy { get; }

        public HttpClient Player { get; } = new();

        public string Url { get; }

        public string Folder { get; }

        public ConcurrentQueue<ApiErrorCode> Failures { get; } = new();

        public ConcurrentQueue<string> Asked => _api.Urls;

        public Task<(int FileId, string Url)> Failed => _failed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        public static Task<Fake> StartAsync(Func<HttpContext, Task> answer) => StartAsync((context, _) => answer(context));

        /// <param name="answer">Takes the context and which request this is, from 1.</param>
        public static async Task<Fake> StartAsync(Func<HttpContext, int, Task> answer)
        {
            var fixture = new ServerFixture();
            var count = 0;
            return new Fake(fixture, await FakeApi.StartAsync(fixture.NewCertificate(), context => answer(context, Interlocked.Increment(ref count))));
        }

        public async ValueTask DisposeAsync()
        {
            Player.Dispose();
            await Proxy.DisposeAsync();
            await _api.DisposeAsync();
            Client.Dispose();
            await _fixture.DisposeAsync();
        }
    }

    /// <summary>The real server, and a film just started on a joined PC.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-quality-" + Guid.NewGuid().ToString("N"));
        private readonly LiveServer _live;
        private readonly ApiClient _client;
        private readonly ProgressOutbox _outbox;

        private World(LiveServer live)
        {
            Directory.CreateDirectory(_dir);
            _live = live;
            _client = live.NewClient();
            Proxy = new StreamProxy(_client);
            _outbox = new ProgressOutbox(_client, Path.Combine(_dir, "pending-progress.json"), TimeProvider.System);
            Source = new RemotePlaybackSource(_client, Proxy, _outbox);
        }

        public FakeQuality Module { get; } = new();

        public StreamProxy Proxy { get; }

        public RemotePlaybackSource Source { get; }

        public FakeOwnPlayer Player { get; } = new();

        public HttpClient Http { get; } = new();

        public string Url { get; private set; } = "";

        public string FilePath { get; private set; } = "";

        public IPlaybackQuality Quality { get; private set; } = null!;

        public static Task<World> StartAsync() => StartAsync(FakeQuality.Film);

        public static async Task<World> StartAsync(QualitySource? source)
        {
            var world = new World(await LiveServer.StartAsync(Ct));
            world._live.Fixture.Quality = world.Module;
            world.Module.Source = source;
            (var file, world.FilePath) = await world._live.AddFilmAsync("Heat (1995).mkv", 1000);
            world.Url = (await world.Source.ResolveAsync(file, Ct))!.Locator;
            if (source is not null) world.Quality = (await world.Source.QualityOfAsync(world.Url, world.Player, Ct))!;
            return world;
        }

        public Task RestartAsync() => _live.RestartAsync(Ct);

        public Task<string> GetAsync(string url) => Http.GetStringAsync(url, Ct);

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Proxy.DisposeAsync();
            await _outbox.DisposeAsync();
            _client.Dispose();
            await _live.DisposeAsync();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed class FakeOwnPlayer : IQualityPlayer
    {
        private readonly List<PlayerSource> _opened = [];

        public TimeSpan Position { get; set; }

        public int? AudioTrack { get; set; }

        public Exception? Problem { get; set; }

        /// <summary>Holds every opening up until it is set.</summary>
        public TaskCompletionSource? Holds { get; set; }

        public IReadOnlyList<PlayerSource> Opened
        {
            get
            {
                lock (_opened) return [.. _opened];
            }
        }

        public async Task ReopenAsync(PlayerSource source, CancellationToken ct)
        {
            if (Problem is { } problem) throw problem;

            lock (_opened) _opened.Add(source);
            if (Holds is { } holds) await holds.Task.WaitAsync(ct);
        }
    }
}
