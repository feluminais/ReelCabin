using System.Globalization;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MediaControls;

namespace ReelCabin.Core.Tests.Players;

public class MediaControlsSessionTests
{
    private const string File = @"C:\Videos\test.mp4";
    private const string Other = @"C:\Videos\Other.mkv";
    private static readonly StoreApp App = StoreApp.MediaPlayer;
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(10);

    private readonly FakeMediaControls _controls = new(App.AppId);
    private readonly FakeStoreAppHost _host = new();
    private readonly PlaybackLog _events = new();
    private readonly ManualClock _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MediaControlsSession Create(bool attached = false)
    {
        var session = new MediaControlsSession(
            App,
            _controls,
            _host,
            title => title == "Other" ? Other : null,
            _clock,
            pollInterval: Fast,
            attached: attached);
        session.Event += _events.Add;
        return session;
    }

    private async Task LooksAsync(int count = 3)
    {
        var reads = _controls.Reads;
        await Wait.UntilAsync(() => _controls.Reads > reads + count, Waiting.Timeout);
    }

    [Fact]
    public async Task Start_OpensTheFileInTheApp_AndRaisesLoadedPlayingAndPosition()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 12.5, lengthS: 1500);

        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal([(App, File)], _host.Opened);
        Assert.Empty(_controls.Sent);
        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)),
            new PlaybackEvent.Playing(),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(12.5)),
        ], _events.All);
    }

    [Fact]
    public async Task AddressInPlaceOfAFile_Fails_AndOpensNothing()
    {
        await using var session = Create();

        await session.StartAsync("http://127.0.0.1:5000/stream/7", null, Ct);

        Assert.Equal(new PlaybackEvent.Failed("Media Player can only play files on this PC"), await _events.WaitFor<PlaybackEvent.Failed>());
        Assert.Empty(_host.Opened);
    }

    [Fact]
    public async Task WindowsCannotOpenTheFile_RaisesFailed()
    {
        _host.Fails = true;
        await using var session = Create();

        await session.StartAsync(File, null, Ct);

        Assert.Equal(new PlaybackEvent.Failed("Media Player couldn't open the file"), await _events.WaitFor<PlaybackEvent.Failed>());
    }

    [Fact]
    public async Task StartFurtherIn_SeeksOnceTheFilePlays_AndReportsNoPositionBefore()
    {
        await using var session = Create();
        _controls.Set("test", playing: false, atS: 0);

        await session.StartAsync(File, TimeSpan.FromSeconds(30), Ct);
        await LooksAsync();

        // A file that is still opening shows as paused, and would lose the seek.
        Assert.Empty(_controls.Sent);
        Assert.Empty(_events.All);

        _controls.Set("test", playing: true, atS: 0.3);
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal(["seek 30"], _controls.Sent);
        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)),
            new PlaybackEvent.Playing(),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(30)),
        ], _events.All);
    }

    [Fact]
    public async Task PausedStart_PausesTheFileOnceItPlays_AndMovesItBackToTheStart()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 0.4);

        await session.StartAsync(File, null, paused: true, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal(["pause", "seek 0"], _controls.Sent);
        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)),
            new PlaybackEvent.Paused(),
            new PlaybackEvent.Position(TimeSpan.Zero),
        ], _events.All);
        Assert.Equal(new PlayerSnapshot(Playing: false, TimeSpan.Zero), await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task PausedStartFurtherIn_PausesThenSeeksThere()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 0.4);

        await session.StartAsync(File, TimeSpan.FromSeconds(20), paused: true, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal(["pause", "seek 20"], _controls.Sent);
        Assert.Equal(new PlayerSnapshot(Playing: false, TimeSpan.FromSeconds(20)), await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task PausedStart_FileThatStaysPaused_IsLoadedAfterAMoment()
    {
        await using var session = Create();
        _controls.Set("test", playing: false, atS: 0);

        await session.StartAsync(File, null, paused: true, Ct);
        await LooksAsync();
        Assert.Empty(_events.All);
        Assert.Null(await session.SnapshotAsync(Ct));

        _clock.Advance(TimeSpan.FromSeconds(2));
        await _events.WaitFor<PlaybackEvent.Paused>();

        Assert.Empty(_controls.Sent);
    }

    [Fact]
    public async Task BetweenTheAppsUpdates_PositionsRunWithTheClock()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 10);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        await LooksAsync();
        Assert.Single(_events.OfType<PlaybackEvent.Position>());

        await _controls.BetweenLooksAsync(() => _clock.Advance(TimeSpan.FromSeconds(1)));
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count == 2, Waiting.Timeout);

        Assert.Equal(TimeSpan.FromSeconds(11), _events.OfType<PlaybackEvent.Position>()[1].At);
        Assert.Equal(TimeSpan.FromSeconds(11), await session.GetPositionAsync(Ct));
    }

    [Fact]
    public async Task Pause_RaisesPausedWithThePosition()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 1);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _controls.Set("test", playing: false, atS: 4);
        await _events.WaitFor<PlaybackEvent.Paused>();
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count == 2, Waiting.Timeout);

        Assert.Equal(TimeSpan.FromSeconds(4), _events.OfType<PlaybackEvent.Position>()[1].At);
        Assert.Empty(_events.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public async Task PausedAtTheEnd_RaisesEndedOnce()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 59);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _controls.Set("test", playing: false, atS: 60);
        await _events.WaitFor<PlaybackEvent.Ended>();
        await LooksAsync();

        Assert.Single(_events.OfType<PlaybackEvent.Ended>());
        Assert.Empty(_events.OfType<PlaybackEvent.FileChanged>());
    }

    [Fact]
    public async Task FileGoneNearTheEnd_IsTheEnd_AndGoneEarlier_IsAFileChange()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 59.5);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _controls.Clear();
        await _events.WaitFor<PlaybackEvent.Ended>();
        Assert.Empty(_events.OfType<PlaybackEvent.FileChanged>());

        await _controls.BetweenLooksAsync(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            _controls.Set("test", playing: true, atS: 10);
        });
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count == 2, Waiting.Timeout);
        _controls.Clear();

        Assert.Equal(new PlaybackEvent.FileChanged(null), await _events.WaitFor<PlaybackEvent.FileChanged>());
        Assert.Single(_events.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public async Task AnotherTitle_IsLookedUpInTheLibrary_AndLoadedAnew()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 5);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _controls.Set("Other", playing: true, atS: 0, lengthS: 90);
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Loaded>().Count == 2, Waiting.Timeout);

        Assert.Equal([new PlaybackEvent.FileChanged(Other)], _events.OfType<PlaybackEvent.FileChanged>());
        Assert.Equal(TimeSpan.FromSeconds(90), _events.OfType<PlaybackEvent.Loaded>()[1].Duration);

        _controls.Set("Not in the library", playing: true, atS: 0);
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.FileChanged>().Count == 2, Waiting.Timeout);

        Assert.Null(_events.OfType<PlaybackEvent.FileChanged>()[1].Path);
    }

    [Fact]
    public async Task AppOpenAlready_WaitsForTheFileToBeIn_AndIsLeftOpenAndPaused()
    {
        _host.Running = true;
        _controls.Set("Old", playing: true, atS: 100);
        var session = Create();

        await session.StartAsync(File, TimeSpan.FromSeconds(30), Ct);
        await LooksAsync();

        // What the app played before is neither sought nor reported.
        Assert.Empty(_controls.Sent);
        Assert.Empty(_events.All);

        _controls.Set("test", playing: true, atS: 0);
        await _events.WaitFor<PlaybackEvent.Position>();
        Assert.Equal(["seek 30"], _controls.Sent);
        Assert.Empty(_events.OfType<PlaybackEvent.FileChanged>());

        await session.DisposeAsync();

        Assert.Equal(["seek 30", "pause"], _controls.Sent);
        Assert.False(_host.Process.CloseRequested);
        Assert.False(_host.Process.Killed);
        Assert.True(_host.Process.Disposed);
    }

    [Fact]
    public async Task AppOpenAlreadyWithAFileOfTheSameTitle_WaitsUntilTheAppSaysWhereItIs()
    {
        _host.Running = true;
        _controls.Set("test", playing: true, atS: 100);
        await using var session = Create();

        await session.StartAsync(File, TimeSpan.FromSeconds(30), Ct);
        await LooksAsync();
        Assert.Empty(_controls.Sent);

        _controls.Set("test", playing: true, atS: 0);
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal(["seek 30"], _controls.Sent);
    }

    [Fact]
    public async Task Dispose_ClosesTheAppItStarted()
    {
        var session = Create();
        _controls.Set("test", playing: true, atS: 1);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        await session.DisposeAsync();

        Assert.True(_host.Process.CloseRequested);
        Assert.Empty(_controls.Sent);
        Assert.Empty(_events.OfType<PlaybackEvent.Closed>());
    }

    [Fact]
    public async Task Detached_LeavesTheAppRunning()
    {
        var session = Create();
        _controls.Set("test", playing: true, atS: 1);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        session.Detach();
        await session.DisposeAsync();

        Assert.False(_host.Process.CloseRequested);
        Assert.False(_host.Process.Killed);
    }

    [Fact]
    public async Task AppClosedByTheViewer_RaisesClosed()
    {
        await using var session = Create();
        _controls.Set("test", playing: true, atS: 1);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _host.Process.Exit();

        await _events.WaitFor<PlaybackEvent.Closed>();
        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task AppGoneBeforeItPublishedAnything_RaisesFailed()
    {
        await using var session = Create();

        await session.StartAsync(File, null, Ct);
        _host.Process.Exit();

        Assert.Equal(new PlaybackEvent.Failed("Media Player closed right after starting"), await _events.WaitFor<PlaybackEvent.Failed>());
    }

    [Fact]
    public async Task Commands_GoToTheApp_AndASeekShowsAtOnce_EvenWhenTheAppDoesNotPublishIt()
    {
        await using var session = Create();
        _controls.Set("test", playing: false, atS: 20);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Paused>();

        // Media Player does not tell Windows about a seek while it is paused.
        _controls.PublishesSeeks = false;
        await session.SeekAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(new PlayerSnapshot(Playing: false, TimeSpan.FromSeconds(10)), await session.SnapshotAsync(Ct));

        await session.PlayAsync(Ct);
        Assert.True((await session.SnapshotAsync(Ct))?.Playing);
        await session.PauseAsync(Ct);

        Assert.Equal(["seek 10", "play", "pause"], _controls.Sent);
    }

    [Fact]
    public async Task Attach_FalseWhenNothingIsOpen_OrTheTitleIsNoLibraryFile()
    {
        await using (var nothing = Create(attached: true))
        {
            Assert.False(await nothing.AttachAsync(Ct));
        }

        _controls.Set("Not in the library", playing: true, atS: 5);
        await using var unknown = Create(attached: true);

        Assert.False(await unknown.AttachAsync(Ct));
        Assert.Empty(_events.All);
    }

    [Fact]
    public async Task Attach_FollowsTheLibraryFile_AndClosesWhenTheAppIsGone()
    {
        _controls.Set("Other", playing: true, atS: 5, lengthS: 90);
        var session = Create(attached: true);

        Assert.True(await session.AttachAsync(Ct));
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal(
        [
            new PlaybackEvent.FileChanged(Other),
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(90)),
            new PlaybackEvent.Playing(),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(5)),
        ], _events.All);
        Assert.Empty(_host.Opened);

        _controls.Clear();
        await _events.WaitFor<PlaybackEvent.Closed>();
        await session.DisposeAsync();

        Assert.Empty(_controls.Sent);
    }

    [Fact]
    public async Task ASessionStartsOrAttachesOnce()
    {
        await using var started = Create();
        await started.StartAsync(File, null, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => started.StartAsync(File, null, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => started.AttachAsync(Ct));

        await using var attached = Create(attached: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => attached.StartAsync(File, null, Ct));
    }
}

public class TimelineClockTests
{
    private readonly ManualClock _time = new();

    private static MediaControlsState State(bool playing, double atS, long update, double ageS = 0, double lengthS = 60) =>
        new(Open: true, playing, "test", TimeSpan.FromSeconds(atS), TimeSpan.FromSeconds(lengthS), update, TimeSpan.FromSeconds(ageS));

    [Fact]
    public void Playing_GoesOnFromWhatTheAppSaid_CountingHowLongAgoItSaidIt()
    {
        var clock = new TimelineClock(_time);

        Assert.Equal(TimeSpan.FromSeconds(12), clock.Observe(State(playing: true, atS: 10, update: 1, ageS: 2)));

        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(15), clock.Observe(State(playing: true, atS: 10, update: 1, ageS: 5)));

        Assert.Equal(TimeSpan.FromSeconds(20), clock.Observe(State(playing: true, atS: 20, update: 2)));
    }

    [Fact]
    public void Paused_Stands_WhateverTheAgeOfWhatTheAppSaid()
    {
        var clock = new TimelineClock(_time);

        Assert.Equal(TimeSpan.FromSeconds(10), clock.Observe(State(playing: false, atS: 10, update: 1, ageS: 30)));

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(10), clock.Observe(State(playing: false, atS: 10, update: 1, ageS: 35)));
    }

    [Fact]
    public void PauseAndPlayTheAppDidNotPublish_StopAndStartTheClockWhereItIs()
    {
        var clock = new TimelineClock(_time);
        clock.Observe(State(playing: true, atS: 10, update: 1));

        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(13), clock.Observe(State(playing: false, atS: 10, update: 1)));

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(13), clock.Observe(State(playing: true, atS: 10, update: 1)));

        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(15), clock.Observe(State(playing: true, atS: 10, update: 1)));
    }

    [Fact]
    public void NeverRunsPastTheEndOfTheFile()
    {
        var clock = new TimelineClock(_time);
        clock.Observe(State(playing: true, atS: 58, update: 1));

        _time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(60), clock.Observe(State(playing: true, atS: 58, update: 1)));
    }

    [Fact]
    public void Moved_CountsFromThere_AndWhatTheAppSaidBeforeNoLongerCounts()
    {
        var clock = new TimelineClock(_time);
        clock.Observe(State(playing: false, atS: 5, update: 100));

        clock.Moved(TimeSpan.FromSeconds(40), update: 200);

        Assert.Equal(TimeSpan.FromSeconds(40), clock.Observe(State(playing: false, atS: 5, update: 150)));
        Assert.Equal(TimeSpan.FromSeconds(41), clock.Observe(State(playing: false, atS: 41, update: 300)));
    }
}

/// <summary>Windows media controls for one app. A test plays the app with <see cref="Set"/> and <see cref="Clear"/>.</summary>
internal sealed class FakeMediaControls(string appId) : IMediaControls
{
    private readonly Lock _gate = new();
    private readonly List<string> _sent = [];
    private MediaControlsState? _state;
    private long _update;
    private int _reads;
    private TaskCompletionSource? _hold;
    private TaskCompletionSource? _parked;

    /// <summary>Whether a seek shows in what the app publishes.</summary>
    public bool PublishesSeeks { get; set; } = true;

    public int Reads => Volatile.Read(ref _reads);

    public List<string> Sent
    {
        get { lock (_gate) return [.. _sent]; }
    }

    /// <summary>The app publishes this now, as a new moment.</summary>
    public void Set(string title, bool playing, double atS, double lengthS = 60)
    {
        lock (_gate)
        {
            _state = new MediaControlsState(
                Open: true, playing, title, TimeSpan.FromSeconds(atS), TimeSpan.FromSeconds(lengthS), NextUpdate(), TimeSpan.Zero);
        }
    }

    /// <summary>The app publishes nothing: it has no file, or is closed.</summary>
    public void Clear()
    {
        lock (_gate) _state = null;
    }

    /// <summary>
    /// Holds the session's next read, runs <paramref name="act"/> once that read is waiting, then lets it go on.
    /// A clock moved this way never lands in the middle of a look.
    /// </summary>
    public async Task BetweenLooksAsync(Action act)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) (_hold, _parked) = (release, parked);
        try
        {
            await parked.Task.WaitAsync(Waiting.Timeout, TestContext.Current.CancellationToken);
            act();
        }
        finally
        {
            lock (_gate) (_hold, _parked) = (null, null);
            release.TrySetResult();
        }
    }

    public async Task<MediaControlsState?> ReadAsync(string appId1, CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        TaskCompletionSource? hold;
        lock (_gate)
        {
            hold = _hold;
            _hold = null;
            _parked?.TrySetResult();
        }

        if (hold is not null) await hold.Task.WaitAsync(ct);
        lock (_gate) return appId1 == appId ? _state : null;
    }

    public Task<bool> PlayAsync(string appId1, CancellationToken ct) =>
        Send("play", state => state with { Playing = true, Update = NextUpdate() });

    public Task<bool> PauseAsync(string appId1, CancellationToken ct) =>
        Send("pause", state => state with { Playing = false, Update = NextUpdate() });

    public Task<bool> SeekAsync(string appId1, TimeSpan at, CancellationToken ct) =>
        Send(
            "seek " + at.TotalSeconds.ToString(CultureInfo.InvariantCulture),
            state => PublishesSeeks ? state with { Position = at, Update = NextUpdate() } : state);

    private Task<bool> Send(string what, Func<MediaControlsState, MediaControlsState> apply)
    {
        lock (_gate)
        {
            _sent.Add(what);
            if (_state is null) return Task.FromResult(false);

            _state = apply(_state);
            return Task.FromResult(true);
        }
    }

    // The session compares these with the time of day, as it does with the moments Windows gives.
    private long NextUpdate() => _update = Math.Max(_update + 1, DateTimeOffset.UtcNow.UtcTicks);
}

/// <summary>Opens files in a store app by handing out one <see cref="FakePlayerProcess"/>.</summary>
internal sealed class FakeStoreAppHost : IStoreAppHost
{
    private readonly List<(StoreApp App, string Path)> _opened = [];

    public bool Running { get; set; }

    public bool Fails { get; set; }

    public FakePlayerProcess Process { get; } = new();

    public List<(StoreApp App, string Path)> Opened
    {
        get { lock (_opened) return [.. _opened]; }
    }

    public bool IsInstalled(StoreApp app) => true;

    public bool IsRunning(StoreApp app) => Running;

    public IPlayerProcess OpenFile(StoreApp app, string path)
    {
        if (Fails) throw new InvalidOperationException("The app is not installed");

        lock (_opened) _opened.Add((app, path));
        return Process;
    }
}
