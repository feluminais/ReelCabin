using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.Kodi;
using ReelCabin.Core.Players.MediaControls;

namespace ReelCabin.Core.Tests.Players;

public class KodiSessionTests
{
    private const string Exe = @"C:\Program Files\Kodi\kodi.exe";
    private const string File = @"C:\Videos\test.mp4";
    private static readonly PlayerInfo Player = new(PlayerDetector.KodiId, "Kodi", Exe, TracksProgress: true);
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(10);

    private readonly FakePlayerProcess _process = new();
    private readonly PlaybackLog _events = new();
    private readonly ManualClock _clock = new();
    private readonly FakeKodiLink _kodi = new();
    private volatile bool _kodiOpen = true;
    private int _connects;
    private bool _portable;
    private ProcessStartInfo? _startInfo;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private KodiSession Create(bool attached = false, PlayerInfo? player = null, Func<string, bool>? folderExists = null)
    {
        var session = new KodiSession(
            player ?? Player,
            _ =>
            {
                Interlocked.Increment(ref _connects);
                return Task.FromResult<IKodiLink?>(_kodiOpen ? _kodi : null);
            },
            psi =>
            {
                _startInfo = psi;
                return _process;
            },
            folderExists ?? (folder => _portable && folder == @"C:\Program Files\Kodi\portable_data"),
            _clock,
            pollInterval: Fast,
            attached: attached);
        session.Event += _events.Add;
        return session;
    }

    [Fact]
    public async Task KodiOpenAlready_OpensTheFileThereAtTheSavedPosition_AndStartsNoProcess()
    {
        await using var session = Create();

        await session.StartAsync(File, TimeSpan.FromSeconds(3725.6), Ct);
        await Wait.UntilAsync(() => _kodi.Called(KodiRpc.Open), Waiting.Timeout);

        Assert.Null(_startInfo);
        Assert.Equal(
            """{"item":{"file":"C:\\Videos\\test.mp4"},"options":{"resume":{"hours":1,"minutes":2,"seconds":5,"milliseconds":600}}}""",
            _kodi.ParametersOf(KodiRpc.Open));
    }

    [Fact]
    public async Task NoKodiOpen_StartsIt_AndOpensTheFileOnceItListens()
    {
        _kodiOpen = false;
        await using var session = Create();

        await session.StartAsync(File, null, Ct);

        Assert.NotNull(_startInfo);
        Assert.Equal(Exe, _startInfo.FileName);
        Assert.False(_startInfo.UseShellExecute);
        Assert.Empty(_startInfo.ArgumentList);
        Assert.False(_kodi.Called(KodiRpc.Open));

        _kodiOpen = true;
        await Wait.UntilAsync(() => _kodi.Called(KodiRpc.Open), Waiting.Timeout);

        Assert.Equal("""{"item":{"file":"C:\\Videos\\test.mp4"}}""", _kodi.ParametersOf(KodiRpc.Open));
    }

    [Fact]
    public async Task KodiStartedButNeverListening_FailsOnceAMinuteHasPassed()
    {
        // Its remote control is off, or another program has the port.
        _kodiOpen = false;
        await using var session = Create();
        await session.StartAsync(File, null, Ct);

        _clock.Advance(TimeSpan.FromSeconds(59));
        // The second try after the move starts once the first has checked the time and found it short of a minute.
        var tries = Volatile.Read(ref _connects);
        await Wait.UntilAsync(() => Volatile.Read(ref _connects) >= tries + 2, Waiting.Timeout);
        Assert.Empty(_events.All);

        _clock.Advance(TimeSpan.FromSeconds(2));

        var failed = await _events.WaitFor<PlaybackEvent.Failed>();
        Assert.Equal("Couldn't connect to Kodi", failed.Message);
        Assert.False(_kodi.Called(KodiRpc.Open));
    }

    [Fact]
    public async Task KodiWithPortableDataBesideIt_IsStartedInPortableMode()
    {
        (_kodiOpen, _portable) = (false, true);
        await using var session = Create();

        await session.StartAsync(File, null, Ct);

        Assert.Equal(["-p"], _startInfo!.ArgumentList);
    }

    [Fact]
    public async Task StoreKodi_IsStartedByItsAppId_NeverInPortableMode()
    {
        _kodiOpen = false;
        var store = new PlayerInfo(PlayerDetector.KodiId, "Kodi", StoreApp.Kodi.ShellPath, TracksProgress: true);
        await using var session = Create(player: store, folderExists: _ => true);

        await session.StartAsync(File, null, Ct);

        Assert.Equal(StoreApp.Kodi.ShellPath, _startInfo!.FileName);
        Assert.Empty(_startInfo.ArgumentList);
    }

    [Fact]
    public async Task PlayingFile_RaisesLoadedPlayingAndPosition()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 12_500, totalMs: 1_500_000);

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
    public async Task OpenRefused_RaisesFailed()
    {
        _kodi.RefusesOpen = true;
        await using var session = Create();

        await session.StartAsync(File, null, Ct);

        Assert.Equal(new PlaybackEvent.Failed("Kodi couldn't open the file"), await _events.WaitFor<PlaybackEvent.Failed>());
        Assert.Equal(1, _kodi.CallCount(KodiRpc.Open));
    }

    [Fact]
    public async Task KodiJustStarted_IsAskedToOpenAgainWhenItRefuses()
    {
        (_kodiOpen, _kodi.RefusesOpen) = (false, true);
        await using var session = Create();
        await session.StartAsync(File, null, Ct);
        _kodiOpen = true;

        await _events.WaitFor<PlaybackEvent.Failed>();

        Assert.Equal(3, _kodi.CallCount(KodiRpc.Open));
    }

    [Fact]
    public async Task PausedStart_PausesKodiAndLoadsOnceItIsPaused()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 20_100, totalMs: 60_000);

        await session.StartAsync(File, TimeSpan.FromSeconds(20), paused: true, Ct);
        await _events.WaitFor<PlaybackEvent.Paused>();

        Assert.Equal("""{"playerid":1,"play":false}""", _kodi.ParametersOf(KodiRpc.PlayPause));
        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)), new PlaybackEvent.Paused()], _events.All.Take(2));
        Assert.Empty(_events.OfType<PlaybackEvent.Playing>());
        Assert.Equal(new PlayerSnapshot(false, TimeSpan.FromSeconds(20.1)), await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task KodiPlayingSomethingElse_IsNotReportedOrPausedWhileItSwitchesToTheFile()
    {
        await using var session = Create();
        _kodi.Play(@"C:\Videos\before.mp4", timeMs: 500_000, totalMs: 900_000);

        await session.StartAsync(File, null, paused: true, Ct);
        await Wait.UntilAsync(() => _kodi.CallCount(KodiRpc.Item) > 3, Waiting.Timeout);
        Assert.Empty(_events.All);
        Assert.False(_kodi.Called(KodiRpc.PlayPause));

        _kodi.Play(File, timeMs: 0, totalMs: 60_000);
        await _events.WaitFor<PlaybackEvent.Paused>();

        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)), new PlaybackEvent.Paused()], _events.All.Take(2));
    }

    [Fact]
    public async Task KodiThatKeepsPlayingSomethingElse_IsReportedAfterThreeSeconds()
    {
        const string other = @"C:\Videos\other.mp4";
        await using var session = Create();
        _kodi.Play(other, timeMs: 500_000, totalMs: 900_000);
        await session.StartAsync(File, null, Ct);
        await Wait.UntilAsync(() => _kodi.CallCount(KodiRpc.Item) > 3, Waiting.Timeout);

        _clock.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(new PlaybackEvent.FileChanged(other), await _events.WaitFor<PlaybackEvent.FileChanged>());
    }

    [Fact]
    public async Task Pause_RaisesPausedWithThePosition()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _kodi.Play(File, timeMs: 4000, totalMs: 60_000, speed: 0);
        await _events.WaitFor<PlaybackEvent.Paused>();
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count == 2, Waiting.Timeout);

        Assert.Equal(TimeSpan.FromSeconds(4), _events.OfType<PlaybackEvent.Position>()[1].At);
    }

    [Fact]
    public async Task AnotherFileOfTheSameLength_RaisesFileChangedAndLoadsAgain()
    {
        const string next = @"C:\Videos\next.mp4";
        await using var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _kodi.Play(next, timeMs: 0, totalMs: 60_000);
        _kodi.Notify(KodiRpc.OnPlay, "{}");
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Playing>().Count == 2, Waiting.Timeout);

        Assert.Equal(
            [new PlaybackEvent.FileChanged(next), new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)), new PlaybackEvent.Playing()],
            _events.All.Skip(3).Take(3));
    }

    // Kodi is asked every half second. A play and a pause between two looks are known only from what it announces.
    [Fact]
    public async Task PlayedAndPausedBetweenTwoLooks_RaisesPlayingThenPaused()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000, speed: 0);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Paused>();

        _kodi.Notify(KodiRpc.OnResume, """{"player":{"playerid":1,"speed":1}}""");
        _kodi.Notify(KodiRpc.OnPause, """{"player":{"playerid":1,"speed":0}}""");
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Paused>().Count == 2, Waiting.Timeout);

        Assert.Equal(
            [new PlaybackEvent.Paused(), new PlaybackEvent.Playing(), new PlaybackEvent.Paused()],
            _events.All.Where(e => e is PlaybackEvent.Playing or PlaybackEvent.Paused));
    }

    [Fact]
    public async Task PauseAnnounced_WhileAnOlderAnswerIsOnItsWay_StandsOverThatAnswer()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Playing>();

        // Kodi answered "playing", then paused and said so before the session read that answer.
        _kodi.AfterNextAnswer(KodiRpc.Properties, () =>
        {
            _kodi.Play(File, timeMs: 1500, totalMs: 60_000, speed: 0);
            _kodi.Notify(KodiRpc.OnPause, """{"player":{"playerid":1,"speed":0}}""");
        });
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Paused>().Count > 0, Waiting.Timeout);
        var looks = _kodi.CallCount(KodiRpc.Properties);
        await Wait.UntilAsync(() => _kodi.CallCount(KodiRpc.Properties) >= looks + 3, Waiting.Timeout);

        Assert.Equal(
            [new PlaybackEvent.Playing(), new PlaybackEvent.Paused()],
            _events.All.Where(e => e is PlaybackEvent.Playing or PlaybackEvent.Paused));
    }

    [Fact]
    public async Task PlayedToTheEnd_RaisesEndedOnce_AndKeepsTheFile()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 59_000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _kodi.Notify(KodiRpc.OnStop, """{"end":true}""");
        _kodi.Stop();
        await _events.WaitFor<PlaybackEvent.Ended>();
        var asked = _kodi.CallCount(KodiRpc.ActivePlayers);
        await Wait.UntilAsync(() => _kodi.CallCount(KodiRpc.ActivePlayers) > asked + 3, Waiting.Timeout);

        Assert.Single(_events.OfType<PlaybackEvent.Ended>());
        Assert.Empty(_events.OfType<PlaybackEvent.FileChanged>());
        Assert.Empty(_events.OfType<PlaybackEvent.Closed>());
    }

    [Fact]
    public async Task StoppedByTheViewer_RaisesFileChangedToNothing()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 10_000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _kodi.Notify(KodiRpc.OnStop, """{"end":false}""");
        _kodi.Stop();

        Assert.Equal(new PlaybackEvent.FileChanged(null), await _events.WaitFor<PlaybackEvent.FileChanged>());
        Assert.Empty(_events.OfType<PlaybackEvent.Ended>());
        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task StopWithNoWordFromKodi_IsNotTheEnd()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 59_000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Position>();

        _kodi.Stop();

        await _events.WaitFor<PlaybackEvent.FileChanged>();
        Assert.Empty(_events.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public async Task Commands_GoToThePlayerThatShowsTheVideo()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 0, totalMs: 60_000, speed: 0, playerId: 0);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        await session.PlayAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(3630.25), Ct);
        await session.PauseAsync(Ct);

        Assert.Equal(
        [
            (KodiRpc.PlayPause, """{"playerid":0,"play":true}"""),
            (KodiRpc.Seek, """{"playerid":0,"value":{"time":{"hours":1,"minutes":0,"seconds":30,"milliseconds":250}}}"""),
            (KodiRpc.PlayPause, """{"playerid":0,"play":false}"""),
        ], _kodi.Commands);
    }

    [Fact]
    public async Task Snapshot_IsNullBeforeLoaded_ThenWhatKodiSays()
    {
        await using var session = Create();
        await session.StartAsync(File, null, Ct);
        Assert.Null(await session.SnapshotAsync(Ct));

        _kodi.Play(File, timeMs: 7000, totalMs: 60_000);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        Assert.Equal(new PlayerSnapshot(true, TimeSpan.FromSeconds(7)), await session.SnapshotAsync(Ct));
        Assert.Equal(TimeSpan.FromSeconds(7), await session.GetPositionAsync(Ct));
    }

    [Fact]
    public async Task Dispose_InAKodiThatWasOpen_StopsTheFileAndLeavesKodi()
    {
        var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        await session.DisposeAsync();

        Assert.Equal("""{"playerid":1}""", _kodi.ParametersOf(KodiRpc.Stop));
        Assert.True(_kodi.Disposed);
        Assert.False(_process.CloseRequested);
    }

    [Fact]
    public async Task Detach_ThenDispose_LeavesTheFilePlaying()
    {
        var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        session.Detach();
        await session.DisposeAsync();

        Assert.False(_kodi.Called(KodiRpc.Stop));
        Assert.True(_kodi.Disposed);
    }

    [Fact]
    public async Task Dispose_ClosesTheKodiItStarted()
    {
        _kodiOpen = false;
        var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        _kodiOpen = true;
        await _events.WaitFor<PlaybackEvent.Loaded>();

        await session.DisposeAsync();

        Assert.True(_process.CloseRequested);
        Assert.False(_kodi.Called(KodiRpc.Stop));
        Assert.Empty(_events.OfType<PlaybackEvent.Closed>());
    }

    [Fact]
    public async Task ExitOfTheKodiItStarted_RaisesClosed()
    {
        _kodiOpen = false;
        await using var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        _kodiOpen = true;
        await _events.WaitFor<PlaybackEvent.Loaded>();

        _kodi.Close();
        _process.Exit();

        await _events.WaitFor<PlaybackEvent.Closed>();
        Assert.Single(_events.OfType<PlaybackEvent.Closed>());
    }

    [Fact]
    public async Task KodiThatWasOpen_Closes_RaisesClosed()
    {
        await using var session = Create();
        _kodi.Play(File, timeMs: 1000, totalMs: 60_000);
        await session.StartAsync(File, null, Ct);
        await _events.WaitFor<PlaybackEvent.Loaded>();

        _kodi.Close();

        await _events.WaitFor<PlaybackEvent.Closed>();
    }

    [Fact]
    public async Task Attach_NoKodi_OrNothingPlaying_IsFalse()
    {
        _kodiOpen = false;
        await using var none = Create(attached: true);
        Assert.False(await none.AttachAsync(Ct));

        _kodiOpen = true;
        await using var idle = Create(attached: true);
        Assert.False(await idle.AttachAsync(Ct));

        Assert.True(_kodi.Disposed);
        Assert.Empty(_events.All);
    }

    [Fact]
    public async Task Attach_FollowsWhatPlays_AndEndsWhenItStops()
    {
        _kodi.Play(File, timeMs: 5000, totalMs: 60_000);
        await using var session = Create(attached: true);

        Assert.True(await session.AttachAsync(Ct));
        await _events.WaitFor<PlaybackEvent.Position>();
        _kodi.Notify(KodiRpc.OnStop, """{"end":false}""");
        _kodi.Stop();
        await _events.WaitFor<PlaybackEvent.Closed>();

        Assert.Equal(
        [
            new PlaybackEvent.FileChanged(File),
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(60)),
            new PlaybackEvent.Playing(),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(5)),
            new PlaybackEvent.FileChanged(null),
            new PlaybackEvent.Closed(),
        ], _events.All);
        Assert.False(_kodi.Called(KodiRpc.Open));
        Assert.Null(_startInfo);
    }

    [Fact]
    public async Task Attached_Dispose_LeavesTheFilePlaying()
    {
        _kodi.Play(File, timeMs: 5000, totalMs: 60_000);
        var session = Create(attached: true);
        Assert.True(await session.AttachAsync(Ct));
        await _events.WaitFor<PlaybackEvent.Loaded>();

        await session.DisposeAsync();

        Assert.False(_kodi.Called(KodiRpc.Stop));
        Assert.True(_kodi.Disposed);
    }

    [Fact]
    public async Task Attached_KodiCloses_RaisesClosed()
    {
        _kodi.Play(File, timeMs: 5000, totalMs: 60_000);
        await using var session = Create(attached: true);
        Assert.True(await session.AttachAsync(Ct));
        await _events.WaitFor<PlaybackEvent.Loaded>();

        _kodi.Close();

        await _events.WaitFor<PlaybackEvent.Closed>();
    }

    /// <summary>A Kodi that answers from what the test set.</summary>
    private sealed class FakeKodiLink : IKodiLink
    {
        private readonly Lock _gate = new();
        private readonly List<(string Method, string? Parameters)> _calls = [];
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int? _playerId;
        private long _timeMs;
        private long _totalMs;
        private int _speed;
        private string? _file;
        private (string Method, Action Then)? _afterAnswer;

        public event Action<string, JsonElement>? Notified;

        public Task Closed => _closed.Task;

        public bool RefusesOpen { get; set; }

        public bool Disposed { get; private set; }

        /// <summary>The calls that tell Kodi to do something, in order.</summary>
        public List<(string Method, string? Parameters)> Commands
        {
            get
            {
                lock (_gate) return _calls.Where(c => c.Method is KodiRpc.PlayPause or KodiRpc.Seek or KodiRpc.Stop).ToList();
            }
        }

        public void Play(string file, long timeMs, long totalMs, int speed = 1, int playerId = 1)
        {
            lock (_gate) (_playerId, _file, _timeMs, _totalMs, _speed) = (playerId, file, timeMs, totalMs, speed);
        }

        public void Stop()
        {
            lock (_gate) _playerId = null;
        }

        public void Notify(string method, string data) => Notified?.Invoke(method, Json(data));

        /// <summary>Runs <paramref name="then"/> once, after the next answer to <paramref name="method"/> is made and before the caller reads it.</summary>
        public void AfterNextAnswer(string method, Action then)
        {
            lock (_gate) _afterAnswer = (method, then);
        }

        public void Close() => _closed.TrySetResult();

        public bool Called(string method) => CallCount(method) > 0;

        public int CallCount(string method)
        {
            lock (_gate) return _calls.Count(c => c.Method == method);
        }

        public string? ParametersOf(string method)
        {
            lock (_gate) return _calls.Last(c => c.Method == method).Parameters;
        }

        public Task<JsonElement?> CallAsync(string method, string? parameters, CancellationToken ct)
        {
            JsonElement? answer;
            Action? then = null;
            lock (_gate)
            {
                _calls.Add((method, parameters));
                answer = Answer(method, parameters);
                if (_afterAnswer is { } after && after.Method == method)
                    (then, _afterAnswer) = (after.Then, null);
            }

            then?.Invoke();
            return Task.FromResult(answer);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }

        private JsonElement? Answer(string method, string? parameters)
        {
            switch (method)
            {
                case KodiRpc.ActivePlayers:
                    return Json(_playerId is { } id ? """[{"playerid":2,"type":"picture"},{"playertype":"internal","type":"video","playerid":""" + id + "}]" : "[]");
                case KodiRpc.Properties when _playerId is not null:
                    return Json("{\"speed\":" + _speed + ",\"time\":" + Time(_timeMs) + ",\"totaltime\":" + Time(_totalMs) + "}");
                case KodiRpc.Item when _playerId is not null:
                    return Json("{\"item\":{\"label\":\"x\",\"type\":\"unknown\",\"file\":" + JsonSerializer.Serialize(_file) + "}}");
                case KodiRpc.Open:
                    return RefusesOpen ? null : Json("\"OK\"");
                case KodiRpc.PlayPause when _playerId is not null:
                    _speed = parameters!.Contains("\"play\":true", StringComparison.Ordinal) ? 1 : 0;
                    return Json("{\"speed\":" + _speed + "}");
                case KodiRpc.Seek or KodiRpc.Stop when _playerId is not null:
                    return Json("\"OK\"");
                default:
                    return null; // Kodi answers a call for a player that is gone with an error
            }
        }

        private static string Time(long ms)
        {
            var time = TimeSpan.FromMilliseconds(ms);
            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{{\"hours\":{(int)time.TotalHours},\"milliseconds\":{time.Milliseconds},\"minutes\":{time.Minutes},\"seconds\":{time.Seconds}}}");
        }

        private static JsonElement Json(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
    }
}

public class KodiRpcTests
{
    [Fact]
    public void Request_IsOneJsonRpcObject()
    {
        Assert.Equal(
            """{"jsonrpc":"2.0","id":7,"method":"Player.GetActivePlayers","params":{}}""",
            KodiRpc.Request(7, KodiRpc.ActivePlayers, null));
        Assert.Equal(
            """{"jsonrpc":"2.0","id":8,"method":"Player.GetProperties","params":{"playerid":1,"properties":["time","totaltime","speed"]}}""",
            KodiRpc.Request(8, KodiRpc.Properties, KodiRpc.PropertiesParams(1)));
    }

    [Fact]
    public void OpenParams_KeepTheFileNameReadable_AndSkipAResumeAtTheStart()
    {
        Assert.Equal(
            """{"item":{"file":"D:\\Відео\\Bob's \"Burgers\".mkv"}}""",
            KodiRpc.OpenParams("""D:\Відео\Bob's "Burgers".mkv""", TimeSpan.Zero));
    }

    [Fact]
    public void Answers_AreReadAsKodiWritesThem()
    {
        var properties = Parse("""{"speed":0,"time":{"hours":1,"milliseconds":845,"minutes":2,"seconds":25},"totaltime":{"hours":0,"milliseconds":10,"minutes":1,"seconds":0}}""");
        var players = Parse("""[{"playerid":0,"playertype":"internal","type":"audio"},{"playerid":1,"playertype":"internal","type":"video"}]""");

        Assert.Equal(new TimeSpan(0, 1, 2, 25, 845), KodiRpc.Time(properties, "time"));
        Assert.Equal(TimeSpan.FromSeconds(60.01), KodiRpc.Time(properties, "totaltime"));
        Assert.Null(KodiRpc.Time(properties, "percentage"));
        Assert.Equal(0, KodiRpc.Speed(properties));
        Assert.Equal(1, KodiRpc.VideoPlayer(players));
        Assert.Null(KodiRpc.VideoPlayer(Parse("""[{"playerid":0,"type":"audio"}]""")));
        Assert.Equal(@"M:\Lab\video.mkv", KodiRpc.File(Parse("""{"item":{"file":"M:\\Lab\\video.mkv","label":"video.mkv","type":"unknown"}}""")));
        Assert.Null(KodiRpc.File(Parse("""{"item":{"file":"","label":"","type":"unknown"}}""")));
        Assert.True(KodiRpc.StoppedAtEnd(Parse("""{"end":true,"item":{"type":"movie"}}""")));
        Assert.False(KodiRpc.StoppedAtEnd(Parse("""{"end":false}""")));
        Assert.False(KodiRpc.StoppedAtEnd(default));
    }

    [Fact]
    public void Framer_CutsObjectsThatArriveTogetherAndInPieces()
    {
        const string first = """{"id":4,"jsonrpc":"2.0","result":"OK"}""";
        const string second = """{"jsonrpc":"2.0","method":"Player.OnPlay","params":{"data":{"item":{"title":"a } \"quoted\\\" { name","type":"movie"}}}}""";
        const string third = """{"id":5,"result":{"speed":1}}""";
        var stream = Encoding.UTF8.GetBytes(first + second + "\r\n" + third);
        var framer = new JsonFramer();
        var found = new List<string>();

        // Every way of cutting the stream in two gives the same three objects.
        for (var cut = 0; cut <= stream.Length; cut++)
        {
            found.Clear();
            found.AddRange(framer.Push(stream.AsSpan(0, cut)).Select(Encoding.UTF8.GetString));
            found.AddRange(framer.Push(stream.AsSpan(cut)).Select(Encoding.UTF8.GetString));

            Assert.Equal([first, second, third], found);
        }
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
