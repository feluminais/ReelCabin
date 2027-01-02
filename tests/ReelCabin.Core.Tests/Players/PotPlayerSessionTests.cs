using System.Diagnostics;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.PotPlayer;

namespace ReelCabin.Core.Tests.Players;

public class PotPlayerSessionTests
{
    private const string Exe = @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe";
    private const string File = @"C:\Videos\test.mp4";
    private const int Stopped = -1;
    private static readonly PlayerInfo Player = new(PlayerDetector.PotPlayerId, "PotPlayer", Exe, TracksProgress: true);
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(10);

    private readonly FakePlayerProcess _process = new();
    private readonly PlaybackLog _events = new();
    private readonly ManualClock _clock = new();
    private readonly FakePotWindow _window = new();
    private readonly List<int?> _lookedFor = [];
    private volatile bool _windowShown = true;
    private ProcessStartInfo? _startInfo;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PotPlayerSession Create(bool attached = false)
    {
        var session = new PotPlayerSession(
            Player,
            processId =>
            {
                lock (_lookedFor) _lookedFor.Add(processId);
                return _windowShown ? _window : null;
            },
            psi =>
            {
                _startInfo = psi;
                return _process;
            },
            _clock,
            pollInterval: Fast,
            attached: attached);
        session.Event += _events.Add;
        return session;
    }

    [Fact]
    public async Task Session_StartsPotPlayerAsAProcessOfItsOwn_AtTheSavedPosition()
    {
        await using var session = Create();

        await session.StartAsync(File, TimeSpan.FromSeconds(3725.6), Ct);

        Assert.NotNull(_startInfo);
        Assert.Equal(Exe, _startInfo.FileName);
        Assert.False(_startInfo.UseShellExecute);
        Assert.Equal([File, "/new", "/seek=01:02:05"], _startInfo.ArgumentList);
    }

    [Fact]
    public async Task Session_LooksForTheWindowOfTheProcessItStarted()
    {
        await using var session = Create();

        await session.StartAsync(File, null, Ct);
        await Wait.UntilAsync(() => _window.Asked(PotApi.GetPlayStatus), Waiting.Timeout);

        lock (_lookedFor) Assert.Equal([_process.Id], _lookedFor.Distinct());
        Assert.DoesNotContain(_startInfo!.ArgumentList, a => a.StartsWith("/seek", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlayingFile_RaisesLoadedPlayingAndPosition()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 12_500, totalMs: 1_500_000, File);

        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)),
            new PlaybackEvent.Playing(),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(12.5)),
        ], _events.All);
    }

    [Fact]
    public async Task FileStillOpening_RaisesNothing()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 0, totalMs: 0, File);

        await session.StartAsync(File, null, Ct);
        await Wait.UntilAsync(() => _window.AskCount(PotApi.GetTotalTime) > 3, Waiting.Timeout);

        Assert.Empty(_events.All);
        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Positions_AreRaisedAtMostOnceASecond()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 1000, totalMs: 60_000, File);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _window.Set(PotApi.Playing, timeMs: 1500, totalMs: 60_000, File);
        var asked = _window.AskCount(PotApi.GetPlayStatus);
        await Wait.UntilAsync(() => _window.AskCount(PotApi.GetPlayStatus) > asked + 3, Waiting.Timeout);
        Assert.Single(_events.OfType<PlaybackEvent.Position>());

        _clock.Advance(TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count == 2, Waiting.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(1.5), _events.OfType<PlaybackEvent.Position>()[1].At);
    }

    [Fact]
    public async Task Pause_RaisesPausedWithThePosition()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 1000, totalMs: 60_000, File);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _window.Set(PotApi.Paused, timeMs: 4000, totalMs: 60_000, File);
        await _events.WaitFor<PlaybackEvent.Paused>();
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count == 2, Waiting.Timeout);

        Assert.Equal(TimeSpan.FromSeconds(4), _events.OfType<PlaybackEvent.Position>()[1].At);
    }

    [Fact]
    public async Task StopAfterPlaying_RaisesEndedOnce()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 59_000, totalMs: 60_000, File);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _window.Set(status: 0, timeMs: 0, totalMs: 60_000, File);
        await _events.WaitFor<PlaybackEvent.Ended>();
        var asked = _window.AskCount(PotApi.GetPlayStatus);
        await Wait.UntilAsync(() => _window.AskCount(PotApi.GetPlayStatus) > asked + 3, Waiting.Timeout);

        Assert.Single(_events.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public async Task AnotherFile_RaisesFileChangedAndLoadsAgain()
    {
        const string next = @"C:\Videos\next.mp4";
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 1000, totalMs: 60_000, File);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _window.Set(PotApi.Playing, timeMs: 0, totalMs: 90_000, next);
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Playing>().Count == 2, Waiting.Timeout);

        Assert.Equal(
            [new PlaybackEvent.FileChanged(next), new PlaybackEvent.Loaded(TimeSpan.FromSeconds(90)), new PlaybackEvent.Playing()],
            _events.All.Skip(3).Take(3));
    }

    [Fact]
    public async Task PausedStart_PausesThePlayerAndLoadsOnceItIsPaused()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 20_100, totalMs: 60_000, File);
        _window.PauseOnCommand = true;

        await session.StartAsync(File, TimeSpan.FromSeconds(20), paused: true, Ct);
        await _events.WaitFor<PlaybackEvent.Paused>();

        Assert.Contains((PotApi.SetPlayStatus, (long)PotApi.Paused), _window.Commands);
        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)), new PlaybackEvent.Paused()], _events.All.Take(2));
        Assert.Empty(_events.OfType<PlaybackEvent.Playing>());
        Assert.Equal(new PlayerSnapshot(false, TimeSpan.FromSeconds(20.1)), await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Commands_GoToTheWindow()
    {
        await using var session = Create();
        _window.Set(PotApi.Paused, timeMs: 0, totalMs: 60_000, File);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        await session.PlayAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(30.25), Ct);
        await session.PauseAsync(Ct);

        Assert.Equal(
            [(PotApi.SetPlayStatus, PotApi.Playing), (PotApi.SetCurrentTime, 30_250), (PotApi.SetPlayStatus, PotApi.Paused)],
            _window.Commands);
    }

    [Fact]
    public async Task Snapshot_IsNullBeforeLoaded_AndWhenNoFileIsOpen()
    {
        await using var session = Create();
        await session.StartAsync(File, null, Ct);
        Assert.Null(await session.SnapshotAsync(Ct));

        _window.Set(PotApi.Playing, timeMs: 7000, totalMs: 60_000, File);
        await _events.WaitFor<PlaybackEvent.Loaded>();
        Assert.Equal(new PlayerSnapshot(true, TimeSpan.FromSeconds(7)), await session.SnapshotAsync(Ct));

        _window.Set(Stopped, timeMs: 0, totalMs: 0, null);
        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task ProcessExit_RaisesClosed()
    {
        await using var session = Create();
        _window.Set(PotApi.Playing, timeMs: 1000, totalMs: 60_000, File);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        _process.Exit();

        await _events.WaitFor<PlaybackEvent.Closed>();
    }

    [Fact]
    public async Task Attach_NoPotPlayer_IsFalse()
    {
        _windowShown = false;
        await using var session = Create(attached: true);

        Assert.False(await session.AttachAsync(Ct));
        Assert.Empty(_events.All);
    }

    [Fact]
    public async Task Attach_StartsWithTheFileThePlayerHasOpen_AndNeverClosesThePlayer()
    {
        _window.Set(PotApi.Playing, timeMs: 5000, totalMs: 60_000, File);
        var session = Create(attached: true);

        Assert.True(await session.AttachAsync(Ct));
        await _events.WaitFor<PlaybackEvent.Position>();
        await session.DisposeAsync();

        Assert.Equal(
            [new PlaybackEvent.FileChanged(File), new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)), new PlaybackEvent.Playing()],
            _events.All.Take(3));
        lock (_lookedFor) Assert.Equal([null], _lookedFor.Distinct());
        Assert.Null(_startInfo);
    }

    [Fact]
    public async Task Attached_WindowStopsAnswering_RaisesClosed()
    {
        _window.Set(PotApi.Playing, timeMs: 5000, totalMs: 60_000, File);
        await using var session = Create(attached: true);
        Assert.True(await session.AttachAsync(Ct));
        await _events.WaitFor<PlaybackEvent.Loaded>();

        _window.Gone = true;

        await _events.WaitFor<PlaybackEvent.Closed>();
    }

    [Fact]
    public void FormatSeek_IsWholeSecondsWhateverTheCulture()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
        try
        {
            Assert.Equal("26:03:09", PotApi.FormatSeek(new TimeSpan(1, 2, 3, 9, 900)));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    /// <summary>A PotPlayer window that answers from what the test set.</summary>
    private sealed class FakePotWindow : IPotWindow
    {
        private readonly Lock _gate = new();
        private readonly List<int> _asked = [];
        private readonly List<(int Command, long Value)> _commands = [];
        private long _status = Stopped;
        private long _timeMs;
        private long _totalMs;
        private string? _file;

        public volatile bool Gone;

        /// <summary>A pause command takes effect, as in the real player.</summary>
        public bool PauseOnCommand { get; set; }

        public List<(int Command, long Value)> Commands
        {
            get { lock (_gate) return [.. _commands]; }
        }

        public void Set(long status, long timeMs, long totalMs, string? file)
        {
            lock (_gate) (_status, _timeMs, _totalMs, _file) = (status, timeMs, totalMs, file);
        }

        public bool Asked(int command) => AskCount(command) > 0;

        public int AskCount(int command)
        {
            lock (_gate) return _asked.Count(c => c == command);
        }

        public long? Ask(int command, long value = 0)
        {
            if (Gone) return null;
            lock (_gate)
            {
                _asked.Add(command);
                switch (command)
                {
                    case PotApi.GetPlayStatus: return _status;
                    case PotApi.GetCurrentTime: return _timeMs;
                    case PotApi.GetTotalTime: return _totalMs;
                    default:
                        _commands.Add((command, value));
                        if (PauseOnCommand && command == PotApi.SetPlayStatus) _status = value;
                        return 0;
                }
            }
        }

        public Task<string?> FileAsync(CancellationToken ct)
        {
            lock (_gate) return Task.FromResult(_file);
        }

        public void Dispose()
        {
        }
    }
}
