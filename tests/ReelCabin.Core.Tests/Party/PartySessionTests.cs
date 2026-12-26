using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// A session over the real <see cref="PlaybackService"/> and a library on disk. The room is a real
/// <see cref="PartyRoom"/> behind a fake service, the player is a fake and the clock moves only when a test moves it,
/// running each tick on the test's thread.
/// </summary>
public sealed class PartySessionTests : IAsyncLifetime
{
    private const double Hour = 6000;
    private const int Owner = LibraryDatabase.OwnerId;
    private const int HostSeat = 5;

    private static readonly TimeSpan Within = TimeSpan.FromSeconds(10);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-session-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _library = new();
    private readonly SteppedClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly ProgressStore _progress;
    private readonly ActivityHub _hub = new();
    private readonly SettingsStore _settings;
    private readonly PlaybackService _playback;
    private readonly FakeParties _parties;
    private readonly PartySession _session;
    private readonly int _folderId;

    public PartySessionTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _progress = new ProgressStore(_db);
        var source = new LocalPlaybackSource(new FileStore(_db), _progress);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _settings.Save(new AppSettings { DefaultPlayerId = "mpv" });
        _folderId = new FolderStore(_db).Add(_library.Root).Id;
        _playback = new PlaybackService(source, source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub, (_, _) =>
        {
            var player = new FakePlayerSession { ClosesAsItStarts = PlayersCloseAsTheyStart };
            Players.Add(player);
            return player;
        }, _clock);
        _parties = new FakeParties(_clock);
        _session = new PartySession(_parties, _playback, _clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private List<FakePlayerSession> Players { get; } = [];

    private FakePlayerSession Player => Players[^1];

    private bool PlayersCloseAsTheyStart { get; set; }

    private long NowMs => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        await _playback.DisposeAsync();
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task UncontrollablePlayer_SaysWhichToChoose()
    {
        var file = AddFile("Movie (2020).mkv");
        _settings.Save(new AppSettings { DefaultPlayerId = PlayerDetector.CustomId, CustomPlayerPath = @"C:\Tools\player.exe" });

        Assert.Equal("Choose a player from the list in Settings to watch together.", await _session.StartAsync(file, Ct));
        Assert.Equal("Choose a player from the list in Settings to watch together.", await _session.JoinAsync("r1", Ct));
        Assert.Empty(_parties.Calls);
        Assert.Empty(Players);
    }

    [Fact]
    public async Task SharingOff_SaysToTurnItOn()
    {
        var file = AddFile("Movie (2020).mkv");
        _parties.Available = false;

        Assert.Equal("Turn sharing on to watch together.", await _session.StartAsync(file, Ct));
        Assert.Empty(_parties.Calls);
        Assert.Null(_session.State);
    }

    [Fact]
    public async Task Start_OpensTheFilePaused_AtTheRoomsStart_AndReportsFromThen()
    {
        var file = AddFile("Movie (2020).mkv");
        _parties.StartS = 600;

        Assert.Null(await _session.StartAsync(file, Ct));

        Assert.Equal((_library.PathOf("Movie (2020).mkv"), TimeSpan.FromSeconds(600), true), Assert.Single(Player.Starts));
        Assert.Equal(file, _session.State!.FileId);
        Player.Snapshot = () => new PlayerSnapshot(false, TimeSpan.FromSeconds(600));
        _clock.Advance(PartyRules.TickEvery);
        Assert.Equal([new PartyStatus(MemberState.Ready, 600)], _parties.Reports);

        // Silent members are dropped, so the status goes out every StatusEvery whatever happens.
        _clock.Advance(PartyRules.StatusEvery);
        Assert.Equal(2, _parties.Reports.Count);
    }

    [Fact]
    public async Task LateJoiner_StartsAtTheExpectedPosition()
    {
        var file = AddFile("Movie (2020).mkv");
        _parties.OpenStartedRoom(file, startS: 100, startedAgo: TimeSpan.FromSeconds(10));

        Assert.Null(await _session.JoinAsync("r1", Ct));

        Assert.Equal((_library.PathOf("Movie (2020).mkv"), TimeSpan.FromSeconds(110), false), Assert.Single(Player.Starts));
    }

    [Fact]
    public async Task FollowsTheRoom_AndSendsWhatThePersonDoes()
    {
        var file = await JoinStartedRoomAsync();

        // The host pauses.
        _parties.Room!.Command(HostSeat, new PartyCommand(PartyCommandKind.Pause, null, _parties.Room.Seq), NowMs);
        _parties.RaiseChanged();
        await UntilAsync(() => _session.State is { Playing: false });
        _clock.Advance(PartyRules.TickEvery);
        Assert.Equal("pause", Player.Commands[^1]);

        // The pause lands. Then the person plays in their player.
        var at = PositionS();
        Player.Snapshot = () => new PlayerSnapshot(false, TimeSpan.FromSeconds(at));
        _clock.Advance(PartyRules.TickEvery);
        Player.Snapshot = () => new PlayerSnapshot(true, TimeSpan.FromSeconds(at));
        _clock.Advance(PartyRules.TickEvery);

        var command = Assert.Single(_parties.Commands);
        Assert.Equal(PartyCommandKind.Play, command.Kind);
        Assert.True(_session.State!.Playing);
        Assert.Equal(file, _session.State.FileId);
    }

    // The room's news moves the player by itself: no tick comes, and with the state sent along nothing is asked either.
    [Fact]
    public async Task RoomChange_MovesThePlayer_WithoutATick()
    {
        await JoinStartedRoomAsync();
        _clock.Advance(PartyRules.TickEvery);
        _parties.Room!.Command(HostSeat, new PartyCommand(PartyCommandKind.Pause, null, _parties.Room.Seq), NowMs);
        _parties.PushState();
        await UntilAsync(() => _session.State is { Playing: false });

        Assert.Equal(["pause"], Player.Commands);
        Assert.DoesNotContain("get", _parties.Calls);

        // An older server sends no state. The session asks, and moves the player as soon.
        _parties.Room.Command(HostSeat, new PartyCommand(PartyCommandKind.Play, null, _parties.Room.Seq), NowMs);
        Player.Snapshot = () => new PlayerSnapshot(false, TimeSpan.FromSeconds(110.5));
        _parties.RaiseChanged();
        await UntilAsync(() => _session.State is { Playing: true });

        Assert.Equal(["pause", "play"], Player.Commands);
        Assert.Contains("get", _parties.Calls);
    }

    [Fact]
    public async Task PushedState_OlderThanTheKnownOne_IsIgnored()
    {
        await JoinStartedRoomAsync();
        _clock.Advance(PartyRules.TickEvery);
        var before = _parties.Room!.State(0, NowMs);
        _parties.Room.Command(HostSeat, new PartyCommand(PartyCommandKind.Pause, null, _parties.Room.Seq), NowMs);
        _parties.PushState();
        await UntilAsync(() => _session.State is { Playing: false });

        _parties.PushState(before);
        await _session.WhenWokenAsync();

        Assert.False(_session.State!.Playing);
        Assert.Equal(["pause"], Player.Commands);
    }

    [Fact]
    public async Task ChangeToTheMembersAlone_LeavesThePlayerAlone()
    {
        await JoinStartedRoomAsync();
        _clock.Advance(PartyRules.TickEvery);
        var looks = 0;
        Player.Snapshot = () =>
        {
            looks++;
            return new PlayerSnapshot(true, TimeSpan.FromSeconds(110.5));
        };

        _parties.Room!.Join(new PartySeat(9, 3, "Kim"), NowMs);
        _parties.PushState();
        await UntilAsync(() => _session.State!.Members.Count == 3);

        Assert.Equal(0, looks);
    }

    // The server seats this device, and tells it of the next change, before the answer to the join is taken in.
    [Fact]
    public async Task PushedState_AheadOfTheJoin_IsKept()
    {
        var file = AddFile("Movie (2020).mkv");
        _parties.OpenStartedRoom(file, startS: 100, startedAgo: TimeSpan.FromSeconds(10));
        _parties.AfterJoin = () =>
        {
            _parties.Room!.Command(HostSeat, new PartyCommand(PartyCommandKind.Pause, null, _parties.Room.Seq), NowMs);
            _parties.PushState();
        };

        Assert.Null(await _session.JoinAsync("r1", Ct));

        Assert.False(_session.State!.Playing);
        Assert.True(Assert.Single(Player.Starts).Paused);
    }

    [Fact]
    public async Task HostsStart_PlaysAtOnce()
    {
        var file = AddFile("Movie (2020).mkv");
        Assert.Null(await _session.StartAsync(file, Ct));
        Player.Snapshot = () => new PlayerSnapshot(false, TimeSpan.Zero);

        await _session.SendAsync(PartyCommandKind.Start);

        Assert.Equal(["play"], Player.Commands);
    }

    // The session looks at the player every tick. A pause in the half second after the player took this app's Play is
    // paused at the look before and at the look after, and only the player's own events tell it from a Play that did
    // not take.
    [Fact]
    public async Task PausedBetweenTwoLooks_AfterThisAppsPlay_PausesTheRoom()
    {
        await JoinStartedRoomAsync();
        Player.Snapshot = () => new PlayerSnapshot(false, TimeSpan.FromSeconds(110));
        _clock.Advance(PartyRules.TickEvery);
        Assert.Equal(["play"], Player.Commands);

        Player.Raise(new PlaybackEvent.Playing());
        Player.Raise(new PlaybackEvent.Paused());
        _clock.Advance(PartyRules.TickEvery);
        _clock.Advance(PartyRules.TickEvery);

        Assert.Equal(PartyCommandKind.Pause, Assert.Single(_parties.Commands).Kind);
        Assert.False(_session.State!.Playing);
        _clock.Advance(PartyRules.EchoWindow);
        Assert.Equal(["play"], Player.Commands);
    }

    [Fact]
    public async Task PlayerClosed_Leaves()
    {
        await JoinStartedRoomAsync();

        Player.Raise(new PlaybackEvent.Closed());

        await UntilAsync(() => _session.State is null);
        Assert.Contains("leave", _parties.Calls);
        Assert.Equal([HostSeat], _parties.Room!.Seats.Select(s => s.Id));
    }

    // A player that closes before the session listens for it would otherwise leave a member reporting Loading for good.
    [Fact]
    public async Task PlayerClosedWhileOpening_Leaves()
    {
        var file = AddFile("Movie (2020).mkv");
        _parties.OpenStartedRoom(file, startS: 100, startedAgo: TimeSpan.FromSeconds(10));
        PlayersCloseAsTheyStart = true;

        // A player closed right after opening: no session, left cleanly without a false connection warning.
        Assert.Null(await _session.JoinAsync("r1", Ct));
        Assert.Single(Player.Starts);
        Assert.Null(_session.State);
        Assert.Contains("leave", _parties.Calls);
        Assert.Equal([HostSeat], _parties.Room!.Seats.Select(s => s.Id));
        Assert.DoesNotContain(_hub.Recent, e => e.Message == "mpv reported no progress");

        // The next episode's player closes the same way, after Join has returned: the session leaves on its own.
        PlayersCloseAsTheyStart = false;
        Assert.Null(await _session.JoinAsync("r1", Ct));
        var next = AddFile("Show S01E02.mkv");
        PlayersCloseAsTheyStart = true;
        _parties.Room!.MoveTo(HostSeat, new PartyFile(next, 1, "Show", Hour), NowMs);
        _parties.RaiseChanged();
        await UntilAsync(() => _session.State?.FileId == next);
        _clock.Advance(PartyRules.TickEvery);

        Assert.Null(_session.State);
        Assert.Equal(2, _parties.Calls.Count(c => c == "leave"));
        Assert.Equal([HostSeat], _parties.Room.Seats.Select(s => s.Id));
        var calls = _parties.Calls.Count;
        _clock.Advance(PartyRules.StatusEvery);
        Assert.Equal(calls, _parties.Calls.Count);
    }

    [Fact]
    public async Task PlayerKilledMidCommand_LeavesWithoutThrowing()
    {
        var file = await JoinStartedRoomAsync();
        Player.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Player.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(130)));
        Player.CommandFailure = new ObjectDisposedException("player");
        _clock.Advance(PartyRules.TickEvery);
        var reports = _parties.Reports.Count;

        // The host pauses just before a status is due. The pause finds the player gone, and the tick goes on to report.
        _clock.Advance(PartyRules.StatusEvery - PartyRules.TickEvery);
        _parties.Room!.Command(HostSeat, new PartyCommand(PartyCommandKind.Pause, null, _parties.Room.Seq), NowMs);
        _parties.RaiseChanged();
        await UntilAsync(() => _session.State is { Playing: false });
        _clock.Advance(PartyRules.TickEvery);
        Assert.Equal("pause", Player.Commands[^1]);
        Assert.Equal(reports + 1, _parties.Reports.Count);

        Player.Raise(new PlaybackEvent.Closed());

        await UntilAsync(() => _session.State is null);
        Assert.Contains("leave", _parties.Calls);
        Assert.Equal(130, _progress.Get(Owner, file)!.PositionS, 3);
    }

    [Fact]
    public async Task PlayerMovedToAnotherFile_Leaves()
    {
        await JoinStartedRoomAsync();
        AddFile("Other (2021).mkv");

        Player.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Other (2021).mkv")));

        await UntilAsync(() => _session.State is null);
        Assert.Contains("leave", _parties.Calls);
        Assert.False(Player.Disposed);
    }

    [Fact]
    public async Task RoomGone_EndsTheSession_PlayerKeepsPlaying()
    {
        await JoinStartedRoomAsync();

        _parties.Room = null;
        _parties.RaiseChanged();

        await UntilAsync(() => _session.State is null);
        Assert.DoesNotContain("leave", _parties.Calls);
        Assert.False(Player.Disposed);
        Assert.Equal("mpv", _playback.CurrentPlayer);

        // Nothing more goes to the player or the server.
        var calls = _parties.Calls.Count;
        _clock.Advance(PartyRules.StatusEvery);
        Assert.Equal(calls, _parties.Calls.Count);
        Assert.Empty(Player.Commands);
    }

    [Fact]
    public async Task ServerUnreachable_IsOutOfSync_ThenRejoins()
    {
        await JoinStartedRoomAsync();
        _parties.Unreachable = true;

        // The next status finds no server.
        _clock.Advance(PartyRules.StatusEvery);
        Assert.True(_session.OutOfSync);

        // Meanwhile the host pauses: the player is left alone, and each tick asks to join again.
        _parties.Room!.Command(HostSeat, new PartyCommand(PartyCommandKind.Pause, null, _parties.Room.Seq), NowMs);
        var joins = _parties.Calls.Count(c => c == "join");
        _clock.Advance(4 * PartyRules.TickEvery);
        Assert.Empty(Player.Commands);
        Assert.Equal(joins + 4, _parties.Calls.Count(c => c == "join"));

        _parties.Unreachable = false;
        _clock.Advance(PartyRules.TickEvery);
        Assert.False(_session.OutOfSync);
        Assert.False(_session.State!.Playing);

        // The room paused at 112 s. The player ran on alone to 114.5 s, so it goes back there too.
        Assert.Equal(["seek 112", "pause"], Player.Commands);
    }

    [Fact]
    public async Task NextEpisode_OpensTheNewFilePaused()
    {
        await JoinStartedRoomAsync();
        var next = AddFile("Show S01E02.mkv");
        var first = Player;

        _parties.Room!.MoveTo(HostSeat, new PartyFile(next, 1, "Show", Hour), NowMs);
        _parties.RaiseChanged();
        await UntilAsync(() => _session.State?.FileId == next);
        _clock.Advance(PartyRules.TickEvery);

        Assert.NotSame(first, Player);
        Assert.Equal((_library.PathOf("Show S01E02.mkv"), (TimeSpan?)null, true), Assert.Single(Player.Starts));
        Assert.Equal(next, _session.State!.FileId);
        Assert.Contains(_parties.Reports, r => r.State == MemberState.Loading);
    }

    [Fact]
    public async Task Progress_SavesAsInSoloPlayback()
    {
        var file = await JoinStartedRoomAsync();

        // The player still sits at 0 before its start position lands: that isn't progress.
        Player.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Player.Raise(new PlaybackEvent.Position(TimeSpan.Zero));
        Assert.Null(_progress.Get(Owner, file));

        Player.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(125)));
        Player.Raise(new PlaybackEvent.Closed());

        var saved = _progress.Get(Owner, file)!;
        Assert.Equal((125.0, Hour), (saved.PositionS, saved.DurationS));
        await UntilAsync(() => _session.State is null);
    }

    [Fact]
    public async Task Leave_LeavesTheRoom_AndThePlayerPlaying()
    {
        await JoinStartedRoomAsync();

        await _session.LeaveAsync();

        Assert.Null(_session.State);
        Assert.Contains("leave", _parties.Calls);
        Assert.False(Player.Disposed);
        Assert.Equal("mpv", _playback.CurrentPlayer);
    }

    [Fact]
    public async Task SwitchingToAClosedRoom_KeepsTheCurrentSession()
    {
        await JoinStartedRoomAsync();

        Assert.Equal("This room is no longer available.", await _session.JoinAsync("gone", Ct));
        Assert.Equal("r1", _session.State?.Id);
        Assert.DoesNotContain("leave", _parties.Calls);
        Assert.False(Player.Disposed);
    }

    [Fact]
    public async Task ChangesDuringAFetch_QueueOneFollowUp()
    {
        await JoinStartedRoomAsync();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _parties.BeforeGet = () =>
        {
            if (first.TrySetResult()) return release.Task;
            second.TrySetResult();
            return Task.CompletedTask;
        };

        _parties.RaiseChanged();
        await first.Task.WaitAsync(Within, Ct);
        for (var i = 0; i < 100; i++) _parties.RaiseChanged();
        release.SetResult();
        await second.Task.WaitAsync(Within, Ct);
        await _session.LeaveAsync();
        Assert.Equal(2, _parties.Calls.Count(call => call == "get"));
    }

    // Joins a room the host started 10 s ago at 100 s, so it is at 110 s now, with a player that runs with the clock.
    private async Task<int> JoinStartedRoomAsync()
    {
        var file = AddFile("Movie (2020).mkv");
        _parties.OpenStartedRoom(file, startS: 100, startedAgo: TimeSpan.FromSeconds(10));
        Assert.Null(await _session.JoinAsync("r1", Ct));
        var joinedMs = NowMs;
        Player.Snapshot = () => new PlayerSnapshot(true, TimeSpan.FromSeconds(110 + (NowMs - joinedMs) / 1000.0));
        return file;
    }

    private double PositionS() => Player.Snapshot()!.Value.Position.TotalSeconds;

    // Then waits for the work that raised the change to end: it can still be telling the room, and a tick on the test's
    // thread meanwhile would be skipped.
    private async Task UntilAsync(Func<bool> condition)
    {
        using var changed = new SemaphoreSlim(0);
        void OnChanged() => changed.Release();
        _session.Changed += OnChanged;
        try
        {
            while (!condition())
                Assert.True(await changed.WaitAsync(Within, Ct), "The session didn't get there in time");
        }
        finally
        {
            _session.Changed -= OnChanged;
        }

        await _session.WhenIdleAsync();
    }

    private int AddFile(string relPath)
    {
        _library.File(relPath);
        const string json =
            """{"Kind":"Movie","Title":"Movie","Year":2020,"Season":null,"Episodes":[],"EpisodeTitles":[],"ShowFolder":null,"TmdbId":null,"ImdbId":null}""";
        using var connection = _db.Open();
        return connection.ExecuteScalar<int>(
            """
            INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status)
            VALUES (@folderId, @relPath, 1, 1, '2026-01-01', 0, @json, 'matched');
            SELECT last_insert_rowid()
            """,
            new { folderId = _folderId, relPath, json });
    }

    /// <summary>
    /// One room on a server, with this device in seat 0 and a host in <see cref="HostSeat"/>. <see cref="Room"/> set to
    /// null is a room that is gone. <see cref="Unreachable"/> is a server that can't be reached.
    /// </summary>
    private sealed class FakeParties(SteppedClock clock) : IPartyService
    {
        private const int Me = 0;

        public event Action? Changed;

        public event Action<PartyState>? StatePushed;

        public event Action<PartyLines>? LinesPushed { add { } remove { } }

        public PartyRoom? Room { get; set; }

        public bool Available { get; set; } = true;

        public bool Unreachable { get; set; }

        /// <summary>Where a room this device creates starts, in seconds.</summary>
        public double StartS { get; set; }

        private readonly List<string> _calls = [];

        // A copy: the session calls from its own thread while a test reads.
        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_calls) return [.. _calls];
            }
        }

        public List<PartyCommand> Commands { get; } = [];

        public List<PartyStatus> Reports { get; } = [];

        private long NowMs => clock.GetUtcNow().ToUnixTimeMilliseconds();

        public void RaiseChanged() => Changed?.Invoke();

        /// <summary>Sends this device the room as it is now, or as it was.</summary>
        public void PushState(PartyState? state = null) => StatePushed?.Invoke(state ?? Room!.State(Me, NowMs));

        /// <summary>Runs once the server has seated this device, before the join is answered.</summary>
        public Action? AfterJoin { get; set; }

        public void OpenStartedRoom(int fileId, double startS, TimeSpan startedAgo)
        {
            var thenMs = NowMs - (long)startedAgo.TotalMilliseconds;
            Room = new PartyRoom("r1", new PartyFile(fileId, 1, "Movie", Hour), new PartySeat(HostSeat, 2, "Anna"), startS, thenMs);
            Room.Command(HostSeat, new PartyCommand(PartyCommandKind.Start, null, null), thenMs);
        }

        public Task<IReadOnlyList<PartySummary>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PartySummary>>(Room is { } room ? [room.Summary()] : []);

        public Task<PartyState?> CreateAsync(int fileId, CancellationToken ct) => Act("create", () =>
        {
            Room = new PartyRoom("r1", new PartyFile(fileId, 1, "Movie", Hour), new PartySeat(Me, Owner, "Owner"), StartS, NowMs);
            return Room;
        });

        public Func<Task>? BeforeGet { get; set; }

        public async Task<PartyState?> GetAsync(string id, CancellationToken ct)
        {
            if (BeforeGet is { } before) await before().WaitAsync(ct);
            return await Act("get", () => Room);
        }

        public Task<PartyState?> JoinAsync(string id, CancellationToken ct) => Act("join", () =>
        {
            if (id != "r1") return null;
            Room?.Join(new PartySeat(Me, Owner, "Owner"), NowMs);
            return Room;
        }, AfterJoin);

        public Task LeaveAsync(string id, CancellationToken ct) => Act("leave", () =>
        {
            Room?.Leave(Me, NowMs);
            return null;
        });

        public Task<PartyState?> CommandAsync(string id, PartyCommand command, CancellationToken ct) => Act("command", () =>
        {
            Commands.Add(command);
            Room?.Command(Me, command, NowMs);
            return Room;
        });

        public Task<PartyState?> SetControlAsync(string id, PartyControl control, CancellationToken ct) => Act("control", () =>
        {
            Room?.SetControl(Me, control);
            return Room;
        });

        public Task<PartyState?> ModerateAsync(string id, int targetId, PartyModeration action, CancellationToken ct) => Act("moderate", () =>
        {
            Room?.Moderate(Me, targetId, action, NowMs);
            return Room;
        });

        public Task<PartyDetails?> GetDetailsAsync(string id, long? activityVersion, CancellationToken ct) =>
            Task.FromResult<PartyDetails?>(null);

        public Task<PartyState?> ReportAsync(string id, PartyStatus status, CancellationToken ct) => Act("status", () =>
        {
            Reports.Add(status);
            Room?.Report(Me, status, NowMs);
            return Room;
        });

        public Task<PartySaid> SayAsync(string id, string text, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<PartyMessage>?> GetMessagesAsync(string id, long after, CancellationToken ct) =>
            Task.FromResult(Room?.Messages(after));

        private Task<PartyState?> Act(string call, Func<PartyRoom?> act, Action? afterwards = null)
        {
            lock (_calls) _calls.Add(call);
            if (Unreachable) return Task.FromException<PartyState?>(new ServerUnreachableException());

            var reply = act()?.State(Me, NowMs) is { You: Me } state ? state : null;
            afterwards?.Invoke();
            return Task.FromResult(reply);
        }
    }
}
