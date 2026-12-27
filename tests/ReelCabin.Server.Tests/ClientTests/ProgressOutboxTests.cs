using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>The outbox against a <see cref="FakeApi"/>, on a clock the test moves. No real player is involved.</summary>
public sealed class ProgressOutboxTests
{
    private const int FileId = 7;
    private const int OtherFile = 8;

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-outbox-" + Guid.NewGuid().ToString("N"));
        private readonly ServerFixture _fixture = new();
        private readonly List<ProgressOutbox> _outboxes = [];
        private FakeApi _api = null!;

        public World() => Directory.CreateDirectory(_dir);

        public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

        /// <summary>What the server was sent, in order, each with the route it came on.</summary>
        public ConcurrentQueue<(string Route, ProgressEntry? Entry, WatchedRequest? Watched)> Received { get; } = new();

        /// <summary>Replaces the normal answer of 204. Returns true when it answered.</summary>
        public Func<HttpContext, Task<bool>>? Override { get; set; }

        public ApiClient Client { get; private set; } = null!;

        public ProgressOutbox Outbox { get; private set; } = null!;

        public string PathOnDisk => Path.Combine(_dir, "data", "pending-progress.json");

        public static async Task<World> StartAsync()
        {
            var world = new World();
            await world.StartApiAsync();
            world.Client = new ApiClient(
                new ServerEndpoint("Library", [world._api.Address], CertificateStore.Fingerprint(world._fixture.NewCertificate())), () => "token", _ => { });
            world.Outbox = world.NewOutbox();
            return world;
        }

        public ProgressOutbox NewOutbox(Func<bool>? canSend = null, ActivityHub? hub = null)
        {
            var outbox = new ProgressOutbox(Client, PathOnDisk, Clock, canSend, hub);
            _outboxes.Add(outbox);
            return outbox;
        }

        public Task StopApiAsync() => _api.DisposeAsync().AsTask();

        public async Task StartApiAsync()
        {
            _api = await FakeApi.StartAsync(_fixture.NewCertificate(), AnswerAsync, _api?.Port);
        }

        public Task WaitForAsync(int count) =>
            Wait.UntilAsync(() => Received.Count >= count, Within, $"{count} sends to arrive");

        /// <summary>
        /// Long enough for a send that shouldn't happen to have happened. Only for a test where no round can start, so
        /// <c>RoundsAsync</c> has nothing to wait for.
        /// </summary>
        public static Task SettleAsync() => Task.Delay(200, Ct);

        // The outboxes close first, while the server still answers: each sends what is left as it closes, under a limit
        // on the test's clock that nothing moves. A test's own answer could hang, so the normal one takes over.
        public async ValueTask DisposeAsync()
        {
            Override = null;
            foreach (var outbox in _outboxes) await outbox.DisposeAsync();
            await _api.DisposeAsync();
            Client.Dispose();
            await _fixture.DisposeAsync();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }

        private async Task AnswerAsync(HttpContext context)
        {
            if (Override is { } first && await first(context)) return;

            var route = context.Request.Path.Value!;
            if (route.EndsWith("/progress", StringComparison.Ordinal))
            {
                Received.Enqueue((route, await context.Request.ReadFromJsonAsync<ProgressEntry>(ApiJson.Options), null));
            }
            else
            {
                Received.Enqueue((route, null, await context.Request.ReadFromJsonAsync<WatchedRequest>(ApiJson.Options)));
            }

            context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
    }

    private static string Progress(int fileId) => $"/api/v1/files/{fileId}/progress";

    // A round that sends nothing shows no other way that it has run.
    private static Task RoundsAsync(ProgressOutbox outbox, int count) =>
        Wait.UntilAsync(() => outbox.RoundsDone >= count, Within, $"{count} rounds of the outbox to end");

    /// <summary>
    /// The trace lines written by code this test started after the capture began. <see cref="Trace.Listeners"/> is
    /// process-wide, and tests in other classes run beside this one and trace about progress too, so a line counts only
    /// when it is written in this test's async flow: the test's own calls and the loops of outboxes made after this.
    /// </summary>
    private sealed class TraceCapture : TraceListener
    {
        private static readonly AsyncLocal<TraceCapture?> Owner = new();

        // Set outside an async method, so the value stays with the test's flow after the constructor returns.
        public TraceCapture()
        {
            Owner.Value = this;
            Trace.Listeners.Add(this);
        }

        public List<string> Lines { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (Owner.Value != this) return;
            lock (Lines) Lines.Add(message ?? "");
        }

        protected override void Dispose(bool disposing)
        {
            Trace.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task Save_ReturnsWithoutNetwork()
    {
        await using var world = await World.StartAsync();
        world.Override = async context =>
        {
            await FakeApi.HangAsync(context);
            return true;
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        world.Outbox.Save(FileId, 10, 100);
        var flush = world.Outbox.FlushAsync(stop.Token);

        // The flush is stuck on a server that doesn't answer, and neither call can wait for it.
        world.Outbox.Save(FileId, 20, 100);
        world.Outbox.SetWatched(OtherFile, true);

        Assert.False(flush.IsCompleted);
        Assert.Equal(20, world.Outbox.Waiting(FileId)?.PositionS);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flush.WaitAsync(Within, Ct));
    }

    [Fact]
    public async Task KeepsNewestPerFile()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);
        world.Outbox.Save(FileId, 20, 100);
        world.Outbox.Save(OtherFile, 5, 50);

        await world.Outbox.FlushAsync(Ct);

        Assert.Equal(2, world.Received.Count);
        Assert.Equal(20, Assert.Single(world.Received, sent => sent.Route == Progress(FileId)).Entry?.PositionS);
        Assert.Equal(5, Assert.Single(world.Received, sent => sent.Route == Progress(OtherFile)).Entry?.PositionS);
        Assert.Null(world.Outbox.Waiting(FileId));
    }

    [Fact]
    public async Task Entry_CarriesItsTime()
    {
        await using var world = await World.StartAsync();
        var made = world.Clock.GetUtcNow();
        world.Outbox.Save(FileId, 10, 100);
        world.Clock.Advance(TimeSpan.FromMinutes(1));

        await world.Outbox.FlushAsync(Ct);

        var entry = Assert.Single(world.Received).Entry!;
        Assert.Equal(made, entry.At);
        Assert.Equal(100, entry.DurationS);
    }

    [Fact]
    public async Task SurvivesRestart()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);
        world.Outbox.SetWatched(FileId, true);

        var afterRestart = world.NewOutbox();
        await afterRestart.FlushAsync(Ct);

        var entry = Assert.Single(world.Received).Entry!;
        Assert.Equal(10, entry.PositionS);
        Assert.True(entry.Watched);
    }

    [Fact]
    public async Task Save_WritesTheFileEvery5s_AndAPauseWritesAtOnce()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);
        var first = File.ReadAllText(world.PathOnDisk);

        world.Outbox.Save(FileId, 20, 100);
        Assert.Equal(first, File.ReadAllText(world.PathOnDisk));

        world.Clock.Advance(TimeSpan.FromSeconds(5));
        world.Outbox.Save(FileId, 30, 100);
        var second = File.ReadAllText(world.PathOnDisk);
        Assert.NotEqual(first, second);

        world.Outbox.Save(FileId, 40, 100);
        Assert.Equal(second, File.ReadAllText(world.PathOnDisk));

        world.Outbox.Paused(FileId);
        Assert.NotEqual(second, File.ReadAllText(world.PathOnDisk));
    }

    [Fact]
    public async Task AWriteThatFailed_IsTriedAgain_AtThePause()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);

        using (new FileStream(world.PathOnDisk, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            world.Outbox.SetWatched(FileId, true);
        }

        world.Outbox.Paused(FileId);

        Assert.Contains("\"watched\":true", File.ReadAllText(world.PathOnDisk), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnExit_WritesWhatTheThrottleHeldBack()
    {
        await using var world = await World.StartAsync();
        var outbox = world.NewOutbox(() => false);
        outbox.Save(FileId, 10, 100);
        outbox.Save(FileId, 20, 100);

        await outbox.DisposeAsync();

        Assert.Equal(20, world.NewOutbox().Waiting(FileId)?.PositionS);
    }

    [Fact]
    public async Task AnExit_GivesUpOnASilentServerAfter3s_AndKeepsTheEntry()
    {
        await using var world = await World.StartAsync();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Override = async context =>
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return true;
        };
        var outbox = world.NewOutbox();
        outbox.Save(FileId, 10, 100);

        var closing = outbox.DisposeAsync().AsTask();
        await asked.Task.WaitAsync(Within, Ct);
        world.Clock.Advance(TimeSpan.FromSeconds(3) - TimeSpan.FromMilliseconds(1));
        await World.SettleAsync();
        Assert.False(closing.IsCompleted);

        world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await closing.WaitAsync(Within, Ct);

        Assert.Empty(world.Received);
        Assert.Equal(10, world.NewOutbox().Waiting(FileId)?.PositionS);
    }

    [Fact]
    public async Task WhenItCantSend_NothingGoesOut_AndTheEntriesWait()
    {
        await using var world = await World.StartAsync();
        var canSend = false;
        var outbox = world.NewOutbox(() => canSend);
        outbox.Save(FileId, 10, 100);

        await outbox.FlushAsync(Ct);

        Assert.Empty(world.Received);
        Assert.NotNull(outbox.Waiting(FileId));

        canSend = true;
        await outbox.FlushAsync(Ct);

        Assert.Single(world.Received);
    }

    [Fact]
    public async Task WritesThroughATempFile_LeavesOnlyTheFile()
    {
        await using var world = await World.StartAsync();

        world.Outbox.Save(FileId, 10, 100);

        var file = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(world.PathOnDisk)!));
        Assert.Equal(world.PathOnDisk, file);
    }

    [Fact]
    public async Task WatchedAlone_NeverInventsAPosition()
    {
        await using var world = await World.StartAsync();

        world.Outbox.SetWatched(FileId, true);
        await world.Outbox.FlushAsync(Ct);

        var (route, entry, watched) = Assert.Single(world.Received);
        Assert.Equal($"/api/v1/files/{FileId}/watched", route);
        Assert.Null(entry);
        Assert.True(watched?.Watched);
    }

    [Fact]
    public async Task Flushes_Every10s_AndOnPauseEndClose()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Start();
        world.Outbox.Save(FileId, 10, 100);

        world.Clock.Advance(Every - TimeSpan.FromMilliseconds(1));
        await World.SettleAsync(); // nothing has asked for a round yet
        Assert.Empty(world.Received);

        world.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await world.WaitForAsync(1);

        // None of these moves the clock.
        world.Outbox.Save(FileId, 20, 100);
        world.Outbox.Paused(FileId);
        await world.WaitForAsync(2);

        world.Outbox.Save(FileId, 30, 100);
        world.Outbox.Finished(FileId);
        await world.WaitForAsync(3);

        world.Outbox.Save(FileId, 40, 100);
        await world.Outbox.DisposeAsync();

        Assert.Equal([10d, 20d, 30d, 40d], world.Received.Select(sent => sent.Entry!.PositionS));
    }

    [Fact]
    public async Task Paused_ResendsLastPositionEvery10s_WhileStreamOpen()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Start();
        world.Outbox.Save(FileId, 10, 100);
        world.Outbox.Paused(FileId);
        await world.WaitForAsync(1);

        world.Clock.Advance(Every);
        await world.WaitForAsync(2);
        world.Clock.Advance(Every);
        await world.WaitForAsync(3);

        // The entry first, then beats the server counts and throws away.
        var sent = world.Received.Select(received => received.Entry!).ToList();
        Assert.All(sent, entry => Assert.Equal(10, entry.PositionS));
        Assert.NotEqual(DateTimeOffset.UnixEpoch, sent[0].At);
        Assert.Equal(DateTimeOffset.UnixEpoch, sent[1].At);
        Assert.Equal(DateTimeOffset.UnixEpoch, sent[2].At);

        await RoundsAsync(world.Outbox, 3);
        world.Outbox.Finished(FileId);
        world.Clock.Advance(Every);
        await RoundsAsync(world.Outbox, 5);

        Assert.Equal(3, world.Received.Count);
    }

    /// <summary>The outbox against the real server and store, with a stream open so beats can be counted.</summary>
    private sealed class RealWorld : IAsyncDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-outbox-" + Guid.NewGuid().ToString("N"));
        private int _changes;

        private RealWorld(LiveServer live, int file, FakeTimeProvider clock)
        {
            Live = live;
            File = file;
            Clock = clock;
            Client = live.NewClient();
            Outbox = new ProgressOutbox(Client, Path.Combine(_dir, "pending-progress.json"), clock);
        }

        public LiveServer Live { get; }

        public int File { get; }

        public FakeTimeProvider Clock { get; }

        public ApiClient Client { get; }

        public ProgressOutbox Outbox { get; }

        public int UserId => Live.Sam.Id;

        public Progress? Stored => Live.Fixture.Progress.Get(UserId, File);

        public int Finishes => Live.Fixture.Log.Recent(50).Count(entry => entry.Kind == SharingEvent.FinishedWatching);

        public static async Task<RealWorld> StartAsync(DateTimeOffset viewerClock)
        {
            var live = await LiveServer.StartAsync(Ct);
            var (file, _) = await live.AddFilmAsync("Heat (1995).mkv", 4096);
            var world = new RealWorld(live, file, new FakeTimeProvider(viewerClock));
            using (await world.Client.OpenStreamAsync(file, "bytes=0-0", null, Ct))
            {
                // The session stays after the response, until it has been quiet for 30 s.
            }

            live.Fixture.Streams.Changed += () => Interlocked.Increment(ref world._changes);
            world.Outbox.Start();
            return world;
        }

        /// <summary>Lets two beats through. The second proves the first has been answered, since sends run one at a time.</summary>
        public async Task BeatTwiceAsync()
        {
            foreach (var _ in new[] { 1, 2 })
            {
                var before = Volatile.Read(ref _changes);
                Clock.Advance(Every);
                await Wait.UntilAsync(() => Volatile.Read(ref _changes) > before, Within);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Outbox.DisposeAsync();
            Client.Dispose();
            await Live.DisposeAsync();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Beat_AfterTheViewerResetsProgress_RestoresNothing_AndLogsNoSecondFinish()
    {
        await using var world = await RealWorld.StartAsync(DateTimeOffset.UtcNow);
        world.Outbox.SetWatched(world.File, true);
        world.Outbox.Save(world.File, 500, 6000);
        world.Outbox.Paused(world.File);
        await Wait.UntilAsync(() => world.Stored is { PositionS: 500, Watched: true }, Within);
        // The server stores the entry before it logs the finish. Its answer, which lets the outbox forget the entry,
        // comes after both.
        await Wait.UntilAsync(() => world.Outbox.Waiting(world.File) is null, Within);
        Assert.Equal(1, world.Finishes);

        await world.Client.SendAsync(HttpMethod.Delete, $"files/{world.File}/progress", null, Ct);

        await world.BeatTwiceAsync();

        Assert.Equal(0, world.Stored?.PositionS);
        Assert.False(world.Stored?.Watched);
        Assert.Equal(1, world.Finishes);
    }

    [Fact]
    public async Task Unwatch_BeforeTheFirstSend_KeepsTheMidwayPlace_AndNoBeatFollows()
    {
        await using var world = await RealWorld.StartAsync(DateTimeOffset.UtcNow);

        world.Outbox.Save(world.File, 500, 6000);
        world.Outbox.SetWatched(world.File, false);
        world.Outbox.Paused(world.File);
        await Wait.UntilAsync(() => world.Outbox.Waiting(world.File) is null, Within);
        var stored = world.Stored;

        world.Clock.Advance(Every);
        world.Clock.Advance(Every);
        await RoundsAsync(world.Outbox, 3);

        Assert.Equal((500.0, false), (stored!.PositionS, stored.Watched));
        Assert.Equal(stored, world.Stored); // a beat dated 1970 would have lost, and none was sent
    }

    [Fact]
    public async Task Unwatch_BeforeTheFirstSend_StartsAFinishedFileOver()
    {
        await using var world = await RealWorld.StartAsync(DateTimeOffset.UtcNow);

        world.Outbox.Save(world.File, 5800, 6000);
        world.Outbox.SetWatched(world.File, false);
        await world.Outbox.FlushAsync(Ct);

        Assert.Equal((0.0, false), (world.Stored!.PositionS, world.Stored.Watched));
    }

    [Fact]
    public async Task Beat_FromAFastClock_LosesToAnotherDevicesNewerSave()
    {
        await using var world = await RealWorld.StartAsync(DateTimeOffset.UtcNow.AddHours(1));
        world.Outbox.Save(world.File, 500, 6000);
        world.Outbox.Paused(world.File);
        await Wait.UntilAsync(() => world.Stored?.PositionS == 500, Within);

        Assert.True(world.Live.Fixture.Progress.SaveIfNewer(world.UserId, world.File, new ProgressEntry(800, 6000, null, DateTimeOffset.UtcNow)));

        await world.BeatTwiceAsync();

        Assert.Equal(800, world.Stored?.PositionS);
    }

    [Fact]
    public async Task Start_OnAUiThread_DoesNotStayOnIt()
    {
        await using var world = await World.StartAsync();
        var ui = new CountingContext();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            world.Outbox.Start();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        world.Outbox.Save(FileId, 10, 100);
        world.Outbox.Paused(FileId);
        await world.WaitForAsync(1);
        await RoundsAsync(world.Outbox, 1);

        Assert.Equal(0, ui.Posts);
    }

    private sealed class CountingContext : SynchronizationContext
    {
        private int _posts;

        public int Posts => Volatile.Read(ref _posts);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            base.Post(d, state);
        }
    }

    [Fact]
    public async Task NotPaused_NothingNew_SendsNothing()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Start();
        world.Outbox.Save(FileId, 10, 100);
        world.Clock.Advance(Every);
        await world.WaitForAsync(1);

        world.Clock.Advance(Every);
        await RoundsAsync(world.Outbox, 2);

        Assert.Single(world.Received);
    }

    [Fact]
    public async Task ForbiddenFile_DropsEntry()
    {
        await using var world = await World.StartAsync();
        world.Override = async context =>
        {
            await Results.Json(new ApiErrorBody(ApiErrorCode.NotFound), ApiJson.Options, statusCode: StatusCodes.Status404NotFound).ExecuteAsync(context);
            return true;
        };
        world.Outbox.Save(FileId, 10, 100);

        await world.Outbox.FlushAsync(Ct);

        Assert.Null(world.Outbox.Waiting(FileId));
        Assert.Null(world.NewOutbox().Waiting(FileId));
    }

    [Fact]
    public async Task ServerRefusingToAnswer_KeepsEntries()
    {
        await using var world = await World.StartAsync();
        world.Override = context =>
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            return Task.FromResult(true);
        };
        world.Outbox.Save(FileId, 10, 100);

        await world.Outbox.FlushAsync(Ct);

        Assert.Equal(10, world.Outbox.Waiting(FileId)?.PositionS);
    }

    [Fact]
    public async Task NewerSave_DuringASend_IsNotForgotten()
    {
        await using var world = await World.StartAsync();
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Override = async _ =>
        {
            sending.TrySetResult();
            await release.Task;
            return false;
        };
        world.Outbox.Save(FileId, 10, 100);

        var flush = world.Outbox.FlushAsync(Ct);
        await sending.Task.WaitAsync(Within, Ct);
        world.Clock.Advance(TimeSpan.FromSeconds(1));
        world.Outbox.Save(FileId, 20, 100);
        release.SetResult();
        await flush.WaitAsync(Within, Ct);

        Assert.Equal(20, world.Outbox.Waiting(FileId)?.PositionS);
    }

    [Fact]
    public async Task Flushes_DoNotOverlap()
    {
        await using var world = await World.StartAsync();
        var running = 0;
        var most = 0;
        world.Override = async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await Task.Delay(100, Ct); // holds the answer, so a send that overlapped this one would be counted
            Interlocked.Decrement(ref running);
            return false;
        };
        world.Outbox.Save(FileId, 10, 100);

        var flushes = Enumerable.Range(0, 4).Select(_ => world.Outbox.FlushAsync(Ct)).ToList();
        await Task.WhenAll(flushes).WaitAsync(Within, Ct);

        Assert.Equal(1, most);
        Assert.Single(world.Received);

        static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while (value > (seen = Volatile.Read(ref target))) Interlocked.CompareExchange(ref target, value, seen);
        }
    }

    [Fact]
    public async Task CorruptFile_StartsEmpty_LogsOnce()
    {
        await using var world = await World.StartAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(world.PathOnDisk)!);
        await File.WriteAllTextAsync(world.PathOnDisk, "{ this is not", Ct);
        using var trace = new TraceCapture();

        var outbox = world.NewOutbox();
        await outbox.FlushAsync(Ct);
        await outbox.FlushAsync(Ct);
        outbox.Save(FileId, 10, 100);

        Assert.Single(trace.Lines, line => line.Contains("progress", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(trace.Lines, line => line.Contains(world.PathOnDisk, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(world.Received);
        Assert.Equal(10, world.NewOutbox().Waiting(FileId)?.PositionS);
    }

    [Theory]
    [InlineData("[null]")]
    [InlineData("null")]
    public async Task FileHoldingNulls_IsCorrupt(string content)
    {
        await using var world = await World.StartAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(world.PathOnDisk)!);
        await File.WriteAllTextAsync(world.PathOnDisk, content, Ct);
        using var trace = new TraceCapture();

        var outbox = world.NewOutbox();

        Assert.Null(outbox.Waiting(FileId));
        Assert.Single(trace.Lines, line => line.Contains("progress", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LockedFile_IsNotCorrupt_ItsEntriesSurviveAndGoOut()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);
        var locked = new FileStream(world.PathOnDisk, FileMode.Open, FileAccess.Read, FileShare.None);

        var afterRestart = world.NewOutbox();
        afterRestart.Save(OtherFile, 5, 50);
        await afterRestart.FlushAsync(Ct);

        // Only what this run knows so far has gone out, and nothing replaced the file behind the lock.
        Assert.Equal(Progress(OtherFile), Assert.Single(world.Received).Route);

        await locked.DisposeAsync();
        await afterRestart.FlushAsync(Ct);

        Assert.Equal(10, Assert.Single(world.Received, sent => sent.Route == Progress(FileId)).Entry?.PositionS);
        Assert.Null(afterRestart.Waiting(FileId));
    }

    [Fact]
    public async Task LockedFile_ThenASave_KeepsTheNewerOfBoth()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);
        var locked = new FileStream(world.PathOnDisk, FileMode.Open, FileAccess.Read, FileShare.None);
        var afterRestart = world.NewOutbox();
        Assert.Null(afterRestart.Waiting(FileId));

        world.Clock.Advance(TimeSpan.FromSeconds(1));
        afterRestart.Save(FileId, 20, 100);
        await locked.DisposeAsync();

        Assert.Equal(20, afterRestart.Waiting(FileId)?.PositionS);
    }
    // What was in the file never reaches the server, and only the viewer can make up for it.
    [Fact]
    public async Task CorruptFile_TellsTheViewerOnce()
    {
        await using var world = await World.StartAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(world.PathOnDisk)!);
        await File.WriteAllTextAsync(world.PathOnDisk, "{ this is not", Ct);
        var hub = new ActivityHub();

        var outbox = world.NewOutbox(hub: hub);
        await outbox.FlushAsync(Ct);
        outbox.Save(FileId, 10, 100);

        var entry = Assert.Single(hub.Recent);
        Assert.Equal((ActivityLevel.Warning, "Lost progress that was waiting to be sent"), (entry.Level, entry.Message));
        Assert.Equal("What you watched while the server was out of reach may be missing there. Mark those files watched by hand.", entry.Hint);
    }

    // Progress that can't be written lives in memory only, so closing the app before it is sent loses it.
    [Fact]
    public async Task AFileThatCannotBeWritten_IsOneEntry_ThatLeavesWhenAWriteWorks()
    {
        await using var world = await World.StartAsync();
        var folder = Path.GetDirectoryName(world.PathOnDisk)!;
        await File.WriteAllTextAsync(folder, "a file where the folder should be", Ct);
        var hub = new ActivityHub();
        var outbox = world.NewOutbox(() => false, hub); // nothing gets sent, so the entry stays owed to the file

        outbox.Save(FileId, 10, 100);
        outbox.SetWatched(FileId, true);

        var entry = Assert.Single(hub.Recent);
        Assert.Equal((ActivityLevel.Warning, "Couldn't save progress on this PC"), (entry.Level, entry.Message));
        Assert.Equal(
            $"Keep ReelCabin open until the server can be reached. Check that you can write to {folder}.",
            entry.Hint);

        File.Delete(folder);
        await outbox.FlushAsync(Ct);

        Assert.Empty(hub.Recent);
        Assert.True(File.Exists(world.PathOnDisk));
    }

    [Fact]
    public async Task ALockedFile_IsSaidToo_UntilItCanBeReadAndWritten()
    {
        await using var world = await World.StartAsync();
        world.Outbox.Save(FileId, 10, 100);
        var locked = new FileStream(world.PathOnDisk, FileMode.Open, FileAccess.Read, FileShare.None);
        var hub = new ActivityHub();
        var afterRestart = world.NewOutbox(() => false, hub);

        afterRestart.Save(OtherFile, 5, 50);

        Assert.Equal("Couldn't save progress on this PC", Assert.Single(hub.Recent).Message);

        await locked.DisposeAsync();
        await afterRestart.FlushAsync(Ct);

        Assert.Empty(hub.Recent);
    }

    // On the handler's own connect, so an outbox send that a real refused connect ends stays covered.
    public sealed class RealConnect
    {
        [Fact]
        public async Task WatchedMark_DuringOutage_ReachesServerLater()
        {
            await using var world = await World.StartAsync();
            await world.StopApiAsync();
            world.Outbox.Save(FileId, 95, 100);
            world.Outbox.SetWatched(FileId, true);

            await world.Outbox.FlushAsync(Ct);

            Assert.True(world.Outbox.Waiting(FileId)?.Watched);
            await world.StartApiAsync();

            await world.Outbox.FlushAsync(Ct);

            var entry = Assert.Single(world.Received).Entry!;
            Assert.Equal(95, entry.PositionS);
            Assert.True(entry.Watched);
            Assert.Null(world.Outbox.Waiting(FileId));
        }
    }
}
