using System.ComponentModel;
using System.Diagnostics;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MpcHc;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Players;

public class MpcHcSessionTests
{
    private const string Exe = @"C:\Program Files\MPC-HC\mpc-hc64.exe";
    private const nint PlayerHwnd = 4660;
    private static readonly PlayerInfo Player = new("mpc-hc", "MPC-HC", Exe, TracksProgress: true);

    // MpcHcSession checks where the player is this long after a seek that may lose against its own resume.
    private static readonly TimeSpan ResumeCheckDelay = TimeSpan.FromMilliseconds(500);

    private readonly FakeTransport _transport = new();
    private readonly FakePlayerProcess _process = new();
    private readonly PlaybackLog _events = new();

    // For the tests that wait on the position polls or the check after a seek. The others run on the system clock.
    private readonly SteppedClock _clock = new();
    private ProcessStartInfo? _startInfo;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MpcHcSession Create(
        TimeSpan? pollInterval = null,
        TimeSpan? closeTimeout = null,
        Func<ProcessStartInfo, IPlayerProcess>? start = null,
        TimeProvider? time = null)
    {
        var session = new MpcHcSession(
            Player,
            () => _transport,
            start ?? (psi =>
            {
                _startInfo = psi;
                return _process;
            }),
            pollInterval,
            closeTimeout,
            time);
        session.Event += _events.Add;
        return session;
    }

    private async Task<MpcHcSession> StartConnectedAsync(
        TimeSpan? startAt = null, TimeSpan? pollInterval = null, TimeProvider? time = null)
    {
        var session = Create(pollInterval, time: time);
        await session.StartAsync(@"C:\Videos\test.mp4", startAt, Ct);
        _transport.Receive(MpcApi.CMD_CONNECT, "4660");
        return session;
    }

    private async Task<MpcHcSession> LoadedAsync(TimeProvider? time = null)
    {
        var session = await StartConnectedAsync(time: time);
        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|1500.000");
        return session;
    }

    [Fact]
    public async Task Session_StartsSlaveWithArgumentList()
    {
        const string file = @"C:\Відео\Bob's Burgers (2011)\S01E01.mkv";
        await using var session = Create();

        await session.StartAsync(file, null, Ct);

        Assert.NotNull(_startInfo);
        Assert.Equal(Exe, _startInfo.FileName);
        Assert.False(_startInfo.UseShellExecute);
        Assert.Equal(["/slave", "4096", "/new", file], _startInfo.ArgumentList);
    }

    [Fact]
    public async Task Session_PicksAudioAndTurnsOffSubtitlesForTheLaunchedFile()
    {
        await using var session = Create();
        session.StartTracks = new PlaybackTracks("ja", PlaybackTracks.Off);
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETAUDIOTRACKS
            ? (MpcApi.CMD_LISTAUDIOTRACKS, "A: English [eng]|A: Japanese [jpn]|0")
            : null;
        await session.StartAsync(@"C:\Videos\test.mp4", null, Ct);
        _transport.Receive(MpcApi.CMD_CONNECT, "4660");
        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|30.000");

        Assert.Equal(["1"], _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETAUDIOTRACK));
        Assert.Equal(["-1"], _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETSUBTITLETRACK));

        _transport.Receive(MpcApi.CMD_STATE, "0");
        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"next|||C:\Videos\next.mp4|30.000");
        Assert.Single(_transport.SentTo(PlayerHwnd, MpcApi.CMD_GETAUDIOTRACKS));
    }

    [Fact]
    public async Task Session_SetsPositionAfterLoaded()
    {
        await using var session = await StartConnectedAsync(startAt: TimeSpan.FromSeconds(754.5));
        var sentBeforeLoaded = -1;
        session.Event += e =>
        {
            if (e is PlaybackEvent.Loaded) sentBeforeLoaded = _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION).Count;
        };

        _transport.Receive(MpcApi.CMD_STATE, "1");
        Assert.Empty(_transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));

        _transport.Receive(MpcApi.CMD_STATE, "2");
        Assert.Equal(["754.5"], _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));

        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|1500.000");
        Assert.Equal(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)), Assert.Single(_events.OfType<PlaybackEvent.Loaded>()));
        Assert.Equal(1, sentBeforeLoaded);
    }

    [Fact]
    public async Task Session_NoStartAt_DoesNotSeek()
    {
        await using var session = await StartConnectedAsync();

        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|30.000");

        Assert.Single(_events.OfType<PlaybackEvent.Loaded>());
        Assert.Empty(_transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));
    }

    [Fact]
    public async Task Session_ResumeOverriddenByPlayer_SeeksAgain()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "31.200") : null;
        await using var session = await StartConnectedAsync(startAt: TimeSpan.FromSeconds(600), time: _clock);

        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|1500.000");
        _clock.Advance(ResumeCheckDelay);

        await Wait.UntilAsync(() => _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION).Count == 2, Waiting.Timeout);
        Assert.Equal(["600", "600"], _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));
    }

    [Fact]
    public async Task Session_ResumeKept_SeeksOnce()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "600.480") : null;
        await using var session = await StartConnectedAsync(startAt: TimeSpan.FromSeconds(600), time: _clock);

        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|1500.000");
        _clock.Advance(ResumeCheckDelay);

        await Wait.UntilAsync(
            () => _transport.SentTo(PlayerHwnd, MpcApi.CMD_GETCURRENTPOSITION).Count == 1, Waiting.Timeout);
        // A check that finds the player in place sends nothing, and nothing marks that it has decided.
        await Task.Delay(100, Ct);
        Assert.Single(_transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));
    }

    [Fact]
    public async Task Session_EarlyExit_RaisesFailed()
    {
        await using var session = Create();

        await session.StartAsync(@"C:\Videos\test.mp4", null, Ct);
        _process.Exit();

        var failed = await _events.WaitFor<PlaybackEvent.Failed>();
        Assert.Equal("MPC-HC closed right after starting", failed.Message);

        _transport.Receive(MpcApi.CMD_CURRENTPOSITION, "12.000");
        _transport.Receive(MpcApi.CMD_DISCONNECT, "");
        Assert.Equal([failed], _events.All);
    }

    [Fact]
    public async Task Session_MissingExecutable_RaisesFailed()
    {
        await using var session = Create(start: _ => throw new Win32Exception(2, "The system cannot find the file specified."));

        await session.StartAsync(@"C:\Videos\test.mp4", null, Ct);

        var failed = Assert.IsType<PlaybackEvent.Failed>(Assert.Single(_events.All));
        Assert.Equal($"MPC-HC not found: {Exe}", failed.Message);
    }

    [Fact]
    public async Task Session_ProcessExitAfterConnect_RaisesClosed()
    {
        await using var session = await StartConnectedAsync();

        _process.Exit(exitCode: 0);

        await _events.WaitFor<PlaybackEvent.Closed>();
        Assert.Empty(_events.OfType<PlaybackEvent.Failed>());
    }

    [Fact]
    public async Task Session_CrashAfterConnect_RaisesFailed()
    {
        await using var session = await StartConnectedAsync();

        _process.Exit(exitCode: unchecked((int)0xC0000005));

        var failed = await _events.WaitFor<PlaybackEvent.Failed>();
        Assert.Equal("MPC-HC stopped unexpectedly", failed.Message);
        Assert.Equal([failed], _events.All);
    }

    [Fact]
    public async Task Session_DisconnectThenNonZeroExit_StaysClosed()
    {
        await using var session = await StartConnectedAsync();

        _transport.Receive(MpcApi.CMD_DISCONNECT, "");
        _process.Exit(exitCode: 1);
        // An event after Closed would come from the exit watcher, which nothing can wait on.
        await Task.Delay(50, Ct);

        Assert.Equal([new PlaybackEvent.Closed()], _events.All);
    }

    [Fact]
    public async Task Session_OtherFileOpened_RaisesFileChangedAndKeepsReporting()
    {
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"next|||C:\Videos\test2.mp4|1300.000");
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "3.000");
        _transport.Receive(MpcApi.CMD_NOTIFYENDOFSTREAM, "");

        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)),
            new PlaybackEvent.FileChanged(@"C:\Videos\test2.mp4"),
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1300)),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(3)),
            new PlaybackEvent.Ended(),
        ], _events.All);
    }

    [Fact]
    public async Task Session_SameFileReported_KeepsSession()
    {
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||c:\videos\.\TEST.mp4|1500.000");
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "3.000");

        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)), new PlaybackEvent.Position(TimeSpan.FromSeconds(3))], _events.All);
    }

    // MPC-BE names the file without its folder. MPC-HC sends the whole path.
    [Fact]
    public async Task Session_LaunchedFileReportedByNameOnly_IsTheSameFile()
    {
        await using var session = await StartConnectedAsync();

        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, "test|||TEST.mp4|1500");
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "3.000");

        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)), new PlaybackEvent.Position(TimeSpan.FromSeconds(3))], _events.All);
        Assert.Empty(_transport.SentTo(PlayerHwnd, MpcApi.CMD_GETPLAYLIST));
    }

    [Fact]
    public async Task Session_OtherFileReportedByNameOnly_AsksThePlaylistForItsPath()
    {
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_NOWPLAYING, "next|||test2.mp4|1300");

        // Nothing is said about the new file until its path is known, and what the player reports meanwhile is
        // dropped: it would be taken for the file before.
        Assert.Single(_transport.SentTo(PlayerHwnd, MpcApi.CMD_GETPLAYLIST));
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "3.000");
        _transport.Receive(MpcApi.CMD_NOTIFYENDOFSTREAM, "");
        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500))], _events.All);

        _transport.Receive(MpcApi.CMD_PLAYLIST, @"C:\Videos\test.mp4|D:\Other\test2.mp4|1");
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "4.000");

        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)),
            new PlaybackEvent.FileChanged(@"D:\Other\test2.mp4"),
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1300)),
            new PlaybackEvent.Position(TimeSpan.FromSeconds(4)),
        ], _events.All);
    }

    [Fact]
    public async Task Session_FileReopenedByNameOnly_RaisesFileChangedOnceItsPathIsKnown()
    {
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_STATE, "0"); // MLS_CLOSED
        _transport.Receive(MpcApi.CMD_STATE, "2"); // MLS_LOADED
        _transport.Receive(MpcApi.CMD_NOWPLAYING, "test|||test.mp4|1300");
        _transport.Receive(MpcApi.CMD_PLAYLIST, @"D:\Other\test.mp4|0");

        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)),
            new PlaybackEvent.FileChanged(null),
            new PlaybackEvent.FileChanged(@"D:\Other\test.mp4"),
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1300)),
        ], _events.All);
    }

    [Fact]
    public async Task Session_PlaylistNamesTheFileThatPlayedBefore_ChangesNothing()
    {
        await using var session = await LoadedAsync();

        // The player went to another file and came back before its playlist answered.
        _transport.Receive(MpcApi.CMD_NOWPLAYING, "other|||other.mp4|1300");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, "test|||test.mp4|1500");
        _transport.Receive(MpcApi.CMD_PLAYLIST, @"C:\Videos\test.mp4|D:\Other\other.mp4|0");
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "3.000");

        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)), new PlaybackEvent.Position(TimeSpan.FromSeconds(3))], _events.All);
    }

    [Theory]
    [InlineData(@"C:\Videos\test.mp4|D:\Other\elsewhere.mp4|1")] // not the file that was named
    [InlineData(@"C:\Videos\test.mp4|7")] // no such entry
    [InlineData("")]
    public async Task Session_PlaylistWithoutTheNamedFile_KeepsWaiting(string playlist)
    {
        await using var session = await LoadedAsync();
        _transport.Receive(MpcApi.CMD_NOWPLAYING, "next|||test2.mp4|1300");

        _transport.Receive(MpcApi.CMD_PLAYLIST, playlist);
        _transport.Receive(MpcApi.CMD_NOTIFYSEEK, "3.000");

        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500))], _events.All);
    }

    [Theory]
    [InlineData("3")] // MLS_CLOSING
    [InlineData("0")] // MLS_CLOSED
    public async Task Session_FileClosedAfterLoaded_RaisesFileChangedToNothing(string state)
    {
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_STATE, state);

        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)), new PlaybackEvent.FileChanged(null)], _events.All);
    }

    [Fact]
    public async Task Session_FileClosedThenReopened_RaisesFileChangedForTheNewFile()
    {
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_STATE, "3"); // MLS_CLOSING
        _transport.Receive(MpcApi.CMD_STATE, "0"); // MLS_CLOSED
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"next|||C:\Videos\test2.mp4|1300.000");
        _transport.Receive(MpcApi.CMD_STATE, "2"); // MLS_LOADED

        Assert.Equal(
        [
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1500)),
            new PlaybackEvent.FileChanged(null),
            new PlaybackEvent.FileChanged(@"C:\Videos\test2.mp4"),
            new PlaybackEvent.Loaded(TimeSpan.FromSeconds(1300)),
        ], _events.All);
    }

    [Fact]
    public async Task Session_ResumesOnlyTheLaunchedFile()
    {
        await using var session = Create();
        await session.StartAsync(@"C:\Videos\test.mp4", TimeSpan.FromSeconds(600), Ct);
        _transport.Receive(MpcApi.CMD_CONNECT, "4660");
        _transport.Receive(MpcApi.CMD_STATE, "2");
        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"test|||C:\Videos\test.mp4|1500.000");
        _transport.Receive(MpcApi.CMD_STATE, "3");
        var seeks = _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION).Count;

        _transport.Receive(MpcApi.CMD_NOWPLAYING, @"next|||C:\Videos\test2.mp4|1300.000");
        _transport.Receive(MpcApi.CMD_STATE, "2");

        Assert.Equal(1, seeks);
        Assert.Equal(seeks, _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION).Count);
    }

    [Fact]
    public async Task Session_ClosedStateBeforeLoaded_IsIgnored()
    {
        await using var session = await StartConnectedAsync();

        _transport.Receive(MpcApi.CMD_STATE, "0");

        Assert.Empty(_events.All);
    }

    [Fact]
    public async Task Handler_ThrowingOnPosition_StillGetsFinalEvent()
    {
        await using var session = await StartConnectedAsync();
        session.Event += e =>
        {
            if (e is not PlaybackEvent.Position) return;
            // The process exits while this thread is still delivering, so the exit's Closed is queued behind us.
            _process.Exit();
            // Nothing marks that the exit's Closed is queued. A watcher slower than this only makes the test pass
            // without the queue, never fail.
            Thread.Sleep(200);
            throw new InvalidOperationException("handler bug");
        };

        try
        {
            _transport.Receive(MpcApi.CMD_CURRENTPOSITION, "12.000");
        }
        catch (InvalidOperationException)
        {
            // Before the fix the handler's exception escaped here. Either way the final event must arrive.
        }

        await _events.WaitFor<PlaybackEvent.Closed>();
        Assert.Equal([new PlaybackEvent.Position(TimeSpan.FromSeconds(12)), new PlaybackEvent.Closed()], _events.All);
    }

    [Fact]
    public async Task Session_LoadFailure_RaisesFailed()
    {
        await using var session = await StartConnectedAsync();

        _transport.Receive(MpcApi.CMD_STATE, "4");
        _transport.Receive(MpcApi.CMD_STATE, "0");

        var failed = Assert.IsType<PlaybackEvent.Failed>(Assert.Single(_events.All));
        Assert.Equal("MPC-HC couldn't open the file", failed.Message);
    }

    [Fact]
    public async Task Session_PlayModes_MapToPlayingAndPaused()
    {
        await using var session = await StartConnectedAsync();

        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        _transport.Receive(MpcApi.CMD_PLAYMODE, "1");
        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");

        Assert.Equal([new PlaybackEvent.Playing(), new PlaybackEvent.Paused(), new PlaybackEvent.Playing()], _events.All);
    }

    [Fact]
    public async Task Session_PollsPositionOnlyWhilePlaying()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "12.500") : null;
        var interval = TimeSpan.FromMilliseconds(30);
        await using var session = await StartConnectedAsync(pollInterval: interval, time: _clock);

        _clock.Advance(5 * interval);
        Assert.Empty(_transport.SentTo(PlayerHwnd, MpcApi.CMD_GETCURRENTPOSITION));

        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        _clock.Advance(2 * interval);
        await Wait.UntilAsync(() => _events.OfType<PlaybackEvent.Position>().Count >= 2, Waiting.Timeout);
        Assert.All(_events.OfType<PlaybackEvent.Position>(), p => Assert.Equal(TimeSpan.FromSeconds(12.5), p.At));

        _transport.Receive(MpcApi.CMD_PLAYMODE, "1");
        var polls = _transport.SentTo(PlayerHwnd, MpcApi.CMD_GETCURRENTPOSITION).Count;
        _clock.Advance(5 * interval);
        Assert.Equal(polls, _transport.SentTo(PlayerHwnd, MpcApi.CMD_GETCURRENTPOSITION).Count);
    }

    [Fact]
    public async Task GetPosition_AsksPlayer()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "42.000") : null;
        await using var session = await StartConnectedAsync();

        Assert.Equal(TimeSpan.FromSeconds(42), await session.GetPositionAsync(Ct));
    }

    [Fact]
    public async Task GetPosition_BeforeConnect_IsNull()
    {
        await using var session = Create();
        await session.StartAsync(@"C:\Videos\test.mp4", null, Ct);

        Assert.Null(await session.GetPositionAsync(Ct));
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task Commands_GoToPlayerWindow()
    {
        await using var session = await StartConnectedAsync();

        await session.SeekAsync(TimeSpan.FromSeconds(10), Ct);
        await session.PauseAsync(Ct);
        session.Close();

        Assert.Equal(
            [(PlayerHwnd, MpcApi.CMD_SETPOSITION, "10"), (PlayerHwnd, MpcApi.CMD_PAUSE, ""), (PlayerHwnd, MpcApi.CMD_CLOSEAPP, "")],
            _transport.Sent);
    }

    [Fact]
    public async Task Play_Pause_Seek_SendTheExactCommand()
    {
        await using var session = await StartConnectedAsync();

        await session.PlayAsync(Ct);
        await session.PauseAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(12.5), Ct);

        Assert.Equal(
            [(PlayerHwnd, MpcApi.CMD_PLAY, ""), (PlayerHwnd, MpcApi.CMD_PAUSE, ""), (PlayerHwnd, MpcApi.CMD_SETPOSITION, "12.5")],
            _transport.Sent);
    }

    [Fact]
    public async Task StartPaused_AddsTheFlag()
    {
        await using var session = Create();

        await session.StartAsync(@"C:\Videos\test.mp4", null, paused: true, Ct);

        Assert.NotNull(_startInfo);
        Assert.Equal(["/slave", "4096", "/new", "/open", @"C:\Videos\test.mp4"], _startInfo.ArgumentList);
    }

    [Fact]
    public async Task Snapshot_NullBeforeLoaded()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "42.000") : null;
        await using var session = await StartConnectedAsync();
        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        Assert.Null(await session.SnapshotAsync(Ct));

        // The Loaded state alone is not Loaded: the now-playing duration has not come yet.
        _transport.Receive(MpcApi.CMD_STATE, "2");
        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Snapshot_NullUntilThePlayStateIsKnown()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "42.500") : null;
        await using var session = await LoadedAsync();
        Assert.Null(await session.SnapshotAsync(Ct)); // Loaded, but no CMD_PLAYMODE yet: not "paused"

        _transport.Receive(MpcApi.CMD_PLAYMODE, "1");

        Assert.Equal(new PlayerSnapshot(false, TimeSpan.FromSeconds(42.5)), await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Snapshot_ReportsStateAndPosition()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "42.500") : null;
        await using var session = await LoadedAsync();

        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        Assert.Equal(new PlayerSnapshot(true, TimeSpan.FromSeconds(42.5)), await session.SnapshotAsync(Ct));

        _transport.Receive(MpcApi.CMD_PLAYMODE, "1");
        Assert.Equal(new PlayerSnapshot(false, TimeSpan.FromSeconds(42.5)), await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Snapshot_NullAfterClosed()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "42.500") : null;
        await using var session = await LoadedAsync();
        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        Assert.NotNull(await session.SnapshotAsync(Ct));

        _transport.Receive(MpcApi.CMD_DISCONNECT, "");

        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Command_BeforeConnect_DoesNothing()
    {
        await using var session = Create();
        await session.PlayAsync(Ct);
        await session.StartAsync(@"C:\Videos\test.mp4", null, Ct);

        await session.PlayAsync(Ct);
        await session.PauseAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task Command_AfterPlayerExited_DoesNotThrow()
    {
        var session = await LoadedAsync();
        _process.Exit();
        await _events.WaitFor<PlaybackEvent.Closed>();
        var sent = _transport.Sent.Count;

        await session.PlayAsync(Ct);
        await session.PauseAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(10), Ct);
        await session.DisposeAsync();
        await session.PlayAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(sent, _transport.Sent.Count);
        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task Command_WhenTransportFails_DoesNotThrow()
    {
        await using var session = await LoadedAsync();
        _transport.Receive(MpcApi.CMD_PLAYMODE, "0");
        _transport.Reply = (_, _) => throw new Win32Exception(1400, "Invalid window handle.");

        await session.PlayAsync(Ct);
        await session.PauseAsync(Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Null(await session.SnapshotAsync(Ct));
    }

    [Fact]
    public async Task SeekRightAfterLoad_IsRepeatedWhenDropped()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "0.000") : null;
        await using var session = await LoadedAsync(_clock);

        await session.SeekAsync(TimeSpan.FromSeconds(600), Ct);
        _clock.Advance(ResumeCheckDelay);

        await Wait.UntilAsync(() => _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION).Count == 2, Waiting.Timeout);
        Assert.Equal(["600", "600"], _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));
    }

    [Fact]
    public async Task SeekRightAfterLoad_ALaterSeekIsNotUndone()
    {
        _transport.Reply = (cmd, _) => cmd == MpcApi.CMD_GETCURRENTPOSITION ? (MpcApi.CMD_CURRENTPOSITION, "300.000") : null;
        await using var session = await LoadedAsync(_clock);

        await session.SeekAsync(TimeSpan.FromSeconds(600), Ct);
        await session.SeekAsync(TimeSpan.FromSeconds(300), Ct);
        _clock.Advance(ResumeCheckDelay);

        await Wait.UntilAsync(
            () => _transport.SentTo(PlayerHwnd, MpcApi.CMD_GETCURRENTPOSITION).Count == 2, Waiting.Timeout);
        // A check that finds the player in place sends nothing, and nothing marks that it has decided.
        await Task.Delay(100, Ct);
        Assert.Equal(["600", "300"], _transport.SentTo(PlayerHwnd, MpcApi.CMD_SETPOSITION));
    }

    [Fact]
    public async Task Dispose_ClosesPlayerItStarted()
    {
        var session = await StartConnectedAsync();

        await session.DisposeAsync();

        Assert.True(_process.CloseRequested);
        Assert.False(_process.Killed);
        Assert.True(_transport.Disposed);
        Assert.Empty(_events.All);
    }

    [Fact]
    public async Task Detach_ThenDispose_LeavesPlayerRunning()
    {
        var session = await LoadedAsync();

        session.Detach();
        await session.DisposeAsync();

        Assert.False(_process.CloseRequested);
        Assert.False(_process.Killed);
        Assert.True(_process.Disposed);
        Assert.True(_transport.Disposed);
    }

    [Fact]
    public async Task Dispose_LeavesExitedPlayerAlone()
    {
        var session = await StartConnectedAsync();
        _process.Exit();
        await _events.WaitFor<PlaybackEvent.Closed>();

        await session.DisposeAsync();

        Assert.False(_process.CloseRequested);
        Assert.False(_process.Killed);
        Assert.True(_transport.Disposed);
    }

    [Fact]
    public async Task Dispose_DoesNotReadExitCodeAfterClosing()
    {
        var exitCodeReads = 0;
        var process = new ExitCodeCountingProcess(() => Interlocked.Increment(ref exitCodeReads));
        var session = Create(start: _ => process);
        await session.StartAsync(@"C:\Videos\test.mp4", null, Ct);

        await session.DisposeAsync();
        // A read after DisposeAsync would come from the exit watcher, which nothing can wait on.
        await Task.Delay(50, Ct);

        Assert.Equal(0, Volatile.Read(ref exitCodeReads));
    }

    private sealed class ExitCodeCountingProcess(Action onReadExitCode) : IPlayerProcess
    {
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Id => 1;
        public Task Exited => _exited.Task;
        public bool HasExited => _exited.Task.IsCompleted;

        public int ExitCode
        {
            get
            {
                onReadExitCode();
                return 0;
            }
        }

        public void CloseMainWindow() => _exited.TrySetResult();
        public void Kill() => _exited.TrySetResult();
        public void Dispose() { }
    }
}
