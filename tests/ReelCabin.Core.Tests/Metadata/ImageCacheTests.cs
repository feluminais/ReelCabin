using System.Net;
using System.Net.Http.Headers;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class ImageCacheTests : IDisposable
{
    private static readonly byte[] Image = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-images-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly ActivityHub _hub;
    private volatile bool _networkUp = true;
    private readonly Connectivity _connectivity;
    private HttpClient? _http;

    public ImageCacheTests()
    {
        _hub = new ActivityHub(_clock);
        // The delay keeps the retry loop from spinning while the fake clock makes every wait instant.
        _connectivity = new Connectivity(
            async ct =>
            {
                await Task.Delay(5, ct);
                return _networkUp;
            },
            _clock,
            _hub);
    }

    public void Dispose()
    {
        _connectivity.Dispose();
        _http?.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ImageCache CacheWith(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler);
        return new ImageCache(_http, _connectivity, _dir, _clock);
    }

    private static StubHandler Serving(byte[] body) =>
        new((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });

    private async Task GoOfflineAsync()
    {
        _networkUp = false;
        await _connectivity.CheckAsync(Ct);
        Assert.False(_connectivity.IsOnline);
    }

    private string[] FilesInCacheDir() => Directory.Exists(_dir) ? Directory.GetFiles(_dir) : [];

    [Theory]
    [InlineData("/abc123.jpg", "https://image.tmdb.org/t/p/original/abc123.jpg")]
    [InlineData("/omdb1MV5Babc.jpg", "https://m.media-amazon.com/images/M/MV5Babc@._V1_SX2000.jpg")]
    public async Task TheOriginal_IsItsOwnFile(string poster, string address)
    {
        string? asked = null;
        var cache = CacheWith(new StubHandler((_, request) =>
        {
            asked = request.RequestUri!.AbsoluteUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) };
        }));

        var original = await cache.GetAsync(poster, ImageCache.OriginalWidth, Ct);

        Assert.Equal(address, asked);
        Assert.NotEqual(original, await cache.GetAsync(poster, 342, Ct));
    }

    [Fact]
    public async Task Cached_ReturnsWithoutHttp()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "w342abc123.jpg");
        await File.WriteAllBytesAsync(file, Image, Ct);
        var handler = Serving(Image);

        var path = await CacheWith(handler).GetAsync("/abc123.jpg", 342, Ct);

        Assert.Equal(file, path);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Cached_Offline_StillReturnsTheFile()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "w780abc123.jpg");
        await File.WriteAllBytesAsync(file, Image, Ct);
        var handler = Serving(Image);
        await GoOfflineAsync();

        var path = await CacheWith(handler).GetAsync("/abc123.jpg", 780, Ct);

        Assert.Equal(file, path);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("/abc123.jpg", 342, "w342abc123.jpg", "https://image.tmdb.org/t/p/w342/abc123.jpg")] // a poster
    [InlineData("/still.jpg", 300, "w300still.jpg", "https://image.tmdb.org/t/p/w300/still.jpg")] // an episode still
    [InlineData("/al.jpg", 185, "w185al.jpg", "https://image.tmdb.org/t/p/w185/al.jpg")] // a person's photo
    public async Task Missing_Online_Downloads(string posterPath, int width, string fileName, string url)
    {
        Uri? requested = null;
        var handler = new StubHandler((_, request) =>
        {
            requested = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) };
        });
        var cache = CacheWith(handler);

        var path = await cache.GetAsync(posterPath, width, Ct);

        Assert.Equal(Path.Combine(_dir, fileName), path);
        Assert.Equal(Image, await File.ReadAllBytesAsync(path!, Ct));
        Assert.Equal(new Uri(url), requested);
        Assert.Equal(1, handler.Calls);
        Assert.Equal([path!], FilesInCacheDir());

        // The second ask comes from disk.
        Assert.Equal(path, await cache.GetAsync(posterPath, width, Ct));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task EachWidth_IsItsOwnFile()
    {
        var handler = Serving(Image);
        var cache = CacheWith(handler);

        var small = await cache.GetAsync("/abc123.jpg", 342, Ct);
        var large = await cache.GetAsync("/abc123.jpg", 780, Ct);

        Assert.NotEqual(small, large);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Missing_Offline_ReturnsNull()
    {
        var handler = Serving(Image);
        await GoOfflineAsync();

        var path = await CacheWith(handler).GetAsync("/abc123.jpg", 342, Ct);

        Assert.Null(path);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task NetworkFailure_IsThatImagesFailure_AndTheAppStaysOnlineWhileTheServiceAnswers()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("no route"));
        var cache = CacheWith(handler);
        var changes = new List<bool>();
        _connectivity.Changed += changes.Add;

        Assert.Null(await cache.GetAsync("/abc123.jpg", 342, Ct));
        Assert.Null(await cache.GetAsync("/abc123.jpg", 342, Ct)); // remembered, like an answer that was no image

        // The image host failed. The probe of the metadata service still answers, so nothing went offline.
        await _connectivity.CheckAsync(Ct);
        Assert.Equal(1, handler.Calls);
        Assert.True(_connectivity.IsOnline);
        Assert.Empty(changes);
        Assert.Empty(FilesInCacheDir());
    }

    [Fact]
    public async Task NetworkFailure_WithTheServiceUnreachableToo_GoesOfflineThroughTheProbe()
    {
        _networkUp = false;
        var offline = new TaskCompletionSource();
        _connectivity.Changed += online =>
        {
            if (!online) offline.TrySetResult();
        };

        Assert.Null(await CacheWith(new StubHandler((_, _) => throw new HttpRequestException("no route"))).GetAsync("/abc123.jpg", 342, Ct));

        await offline.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(_connectivity.IsOnline);
    }

    [Fact]
    public async Task NotFound_ReturnsNullAndIsNotRetried()
    {
        var handler = StubHandler.Status(HttpStatusCode.NotFound);
        var cache = CacheWith(handler);

        Assert.Null(await cache.GetAsync("/gone.jpg", 342, Ct));
        Assert.Null(await cache.GetAsync("/gone.jpg", 342, Ct));

        Assert.Equal(1, handler.Calls);
        Assert.True(_connectivity.IsOnline);
        Assert.Empty(FilesInCacheDir());
    }

    [Fact]
    public async Task HasRoom_MeasuresTheFolder_AtMostOnceAMinute()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(Path.Combine(_dir, "w342a.jpg"), new byte[10], Ct);
        _http = new HttpClient(Serving(Image));
        var cache = new ImageCache(_http, _connectivity, _dir, _clock, maxBytes: 20);
        Assert.True(cache.HasRoom());

        await File.WriteAllBytesAsync(Path.Combine(_dir, "w342b.jpg"), new byte[10], Ct);
        Assert.True(cache.HasRoom());

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(cache.HasRoom());
    }

    [Fact]
    public async Task Has_SaysWhatIsOnDisk()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(Path.Combine(_dir, "w342abc123.jpg"), Image, Ct);
        var cache = CacheWith(Serving(Image));

        Assert.True(cache.Has("/abc123.jpg", 342));
        Assert.False(cache.Has("/abc123.jpg", 780));
        Assert.False(cache.Has("/other.jpg", 342));
    }

    [Fact]
    public async Task NotFound_IsAskedAgainAfterFiveMinutes()
    {
        var handler = StubHandler.Status(HttpStatusCode.NotFound);
        var cache = CacheWith(handler);

        await cache.GetAsync("/gone.jpg", 342, Ct);
        _clock.Advance(TimeSpan.FromMinutes(5));

        await WaitForAsync(async () =>
        {
            await cache.GetAsync("/gone.jpg", 342, Ct);
            return handler.Calls == 2;
        });
    }

    [Fact]
    public async Task Failures_AreRememberedUpToALimit()
    {
        var handler = StubHandler.Status(HttpStatusCode.NotFound);
        var cache = CacheWith(handler);

        for (var name = 0; name <= 1_000; name++) await cache.GetAsync($"/n{name}.jpg", 342, Ct);

        Assert.InRange(cache.RememberedFailures, 1, 1_000);
        Assert.Equal(1_001, handler.Calls); // a picture that is gone says nothing about the others
    }

    [Fact]
    public async Task AHostThatAsksToWait_IsLeftAloneUntilThen_AndTheOtherIsNot()
    {
        var refuse = true;
        var handler = new StubHandler((_, request) => refuse && request.RequestUri!.Host == "image.tmdb.org"
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1)) } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) });
        var cache = CacheWith(handler);

        Assert.Null(await cache.GetAsync("/one.jpg", 342, Ct));
        Assert.Null(await cache.GetAsync("/two.jpg", 342, Ct));

        Assert.Equal(1, handler.Calls);
        Assert.Equal(_clock.GetUtcNow().AddHours(1), cache.PausedUntil("/two.jpg"));
        Assert.Null(cache.PausedUntil("/omdb1MV5Babc.jpg"));
        Assert.NotNull(await cache.GetAsync("/omdb1MV5Babc.jpg", 342, Ct));

        // The refused picture was never looked at, so it is not one that failed.
        refuse = false;
        _clock.Advance(TimeSpan.FromHours(1));
        await WaitForAsync(async () => await cache.GetAsync("/one.jpg", 342, Ct) is not null);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)] // no answer at all
    public async Task ThreeErrorsInARow_LeaveTheHostAlone_ForLongerEachTime(HttpStatusCode? status)
    {
        var handler = new StubHandler((_, _) => status is { } code ? new HttpResponseMessage(code) : throw new HttpRequestException("no route"));
        var cache = CacheWith(handler);

        for (var name = 0; name < 10; name++) await cache.GetAsync($"/a{name}.jpg", 342, Ct);
        Assert.Equal(3, handler.Calls);
        var first = cache.PausedUntil("/any.jpg")!.Value - _clock.GetUtcNow();

        _clock.Advance(first);
        for (var name = 0; name < 10; name++) await cache.GetAsync($"/b{name}.jpg", 342, Ct);
        Assert.Equal(4, handler.Calls);
        Assert.Equal(first * 2, cache.PausedUntil("/any.jpg")!.Value - _clock.GetUtcNow());
    }

    // The posters of a page are asked for together, and one refusal is one refusal however many of them meet it.
    [Fact]
    public async Task RefusalsThatArriveTogether_CountAsOne()
    {
        var cache = CacheWith(StubHandler.Status(HttpStatusCode.TooManyRequests));

        await Task.WhenAll(Enumerable.Range(0, 30).Select(n => cache.GetAsync($"/n{n}.jpg", 342, Ct)));

        Assert.Equal(TimeSpan.FromSeconds(5), cache.PausedUntil("/any.jpg") - _clock.GetUtcNow());
    }

    // A finished download clears itself a moment after it answers, and until then it answers again.
    private static async Task WaitForAsync(Func<Task<bool>> done)
    {
        for (var tries = 0; tries < 200; tries++)
        {
            if (await done()) return;

            await Task.Delay(5, Ct);
        }

        Assert.Fail("It never happened.");
    }

    [Theory]
    [InlineData("abc123.jpg", true)]
    [InlineData("poster.png", true)]
    [InlineData("a.gif", false)]
    [InlineData("a/b.jpg", false)]
    public void TmdbImageName_KnowsAName(string name, bool valid) => Assert.Equal(valid, TmdbImageName.IsValid(name));

    [Fact]
    public void TmdbImageName_HasALimit()
    {
        Assert.True(TmdbImageName.IsValid(new string('a', 120) + ".jpg"));
        Assert.False(TmdbImageName.IsValid(new string('a', 121) + ".jpg"));
    }

    [Fact]
    public async Task ConcurrentRequests_DownloadOnce()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new GatedHandler(release.Task, Image);
        var cache = CacheWith(handler);

        var first = cache.GetAsync("/abc123.jpg", 342, Ct);
        var second = cache.GetAsync("/abc123.jpg", 342, Ct);
        release.SetResult();
        var paths = await Task.WhenAll(first, second);

        Assert.NotNull(paths[0]);
        Assert.Equal(paths[0], paths[1]);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public async Task OtherWidths_Throw(int width)
    {
        var cache = CacheWith(Serving(Image));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => cache.GetAsync("/abc123.jpg", width, Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc123.jpg")]
    [InlineData("/../abc123.jpg")]
    [InlineData("/a:b.jpg")]
    [InlineData("/")]
    public async Task UnsafePath_ReturnsNullWithoutHttp(string posterPath)
    {
        var handler = Serving(Image);

        var path = await CacheWith(handler).GetAsync(posterPath, 342, Ct);

        Assert.Null(path);
        Assert.Equal(0, handler.Calls);
    }

    private sealed class GatedHandler(Task gate, byte[] body) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await gate.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }
    }
    // A folder that can't be written fails every poster the same way, so one entry says it and the cards stop asking.
    [Fact]
    public async Task AFolderThatRefusesWrites_IsOneEntry_PausesTheFetching_AndLeavesWhenAWriteWorks()
    {
        await File.WriteAllTextAsync(_dir, "a file where the folder should be", Ct);
        var handler = Serving(Image);
        _http = new HttpClient(handler);
        var cache = new ImageCache(_http, _connectivity, _dir, _clock, hub: _hub);
        try
        {
            Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct));
            Assert.Null(await cache.GetAsync("/b.jpg", 342, Ct));
            Assert.Null(await cache.GetAsync("/c.jpg", 342, Ct));

            var entry = Assert.Single(_hub.Recent);
            Assert.Equal(ActivityLevel.Warning, entry.Level);
            Assert.StartsWith("Couldn't save posters: ", entry.Message);
            Assert.Equal($"Check that you can write to {_dir} and that its disk has free space. The next try is in a minute.", entry.Hint);
            Assert.Equal(0, handler.Calls); // nothing is fetched that can't be kept
        }
        finally
        {
            File.Delete(_dir);
        }

        Assert.Null(await cache.GetAsync("/d.jpg", 342, Ct)); // still inside the pause

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull(await cache.GetAsync("/d.jpg", 342, Ct));

        Assert.Empty(_hub.Recent);
    }

    // A download that breaks off is the network's failure, and must not read as a disk that refuses writes.
    [Fact]
    public async Task ADownloadThatBreaksOff_SaysNothingAboutTheFolder()
    {
        _http = new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) }));
        var cache = new ImageCache(_http, _connectivity, _dir, _clock, hub: _hub);

        Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct));

        Assert.Empty(_hub.Recent);
        Assert.Empty(FilesInCacheDir());
    }

    [Fact]
    public async Task ADownloadThatBreaksOff_IsNotAskedForAgainAtOnce()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) });
        var cache = CacheWith(handler);

        Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct));
        await Task.Delay(50, Ct); // the finished download is forgotten on another thread
        Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct));

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task APictureLargerThanAnyPoster_IsDropped_AndNotAskedForAgainAtOnce()
    {
        var calls = 0;
        _http = new HttpClient(new StubHandler((_, _) =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream()) };
        }));
        var cache = new ImageCache(_http, _connectivity, _dir, _clock, hub: _hub);

        Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct));
        Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct));

        Assert.Equal(1, calls);
        Assert.Empty(_hub.Recent);
        Assert.Empty(FilesInCacheDir());
    }

    [Fact]
    public async Task APictureThatStopsArriving_IsGivenUpOn()
    {
        _http = new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream(stallAfter: 1)) }));
        var cache = new ImageCache(_http, _connectivity, _dir, _clock, hub: _hub, bodyTimeout: TimeSpan.FromMilliseconds(200));

        Assert.Null(await cache.GetAsync("/a.jpg", 342, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct));

        Assert.Empty(FilesInCacheDir());
    }

    // Hands out zeroes for ever, or stops answering after a number of reads.
    private sealed class EndlessStream(int stallAfter = int.MaxValue) : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads > stallAfter) await Task.Delay(Timeout.Infinite, cancellationToken);
            buffer.Span.Clear();
            return buffer.Length;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The connection was reset.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
