using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Party;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// Rooms over a real library: folder A holds what everyone reaches, folder B what only the owner and Kim do. The clock
/// stands still until a test moves it, and the hub's timer never fires: a test ticks by hand.
/// </summary>
public sealed class PartyHubTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-party-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _rootA = new();
    private readonly TempLibrary _rootB = new();
    private readonly FakeClock _scanClock = new();
    private readonly Clock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly ProgressStore _progress;
    private readonly AccountStore _accounts;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folderA;
    private readonly LibraryFolder _folderB;
    private readonly LocalLibrary _owner;
    private readonly ViewerAccess _access;
    private readonly PartyGuest _host;
    private readonly PartyGuest _sam;
    private readonly PartyGuest _kim;
    private readonly PartyGuest _kimsPhone;
    private int _tmdbId = 100;
    private int _changes;
    private PartyNews? _news;

    public PartyHubTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _scanClock);
        _matches = new MatchStore(_db);
        _progress = new ProgressStore(_db, _scanClock);
        _accounts = new AccountStore(_db, _scanClock);
        _scanner = new LibraryScanner(_db, new ActivityHub(_scanClock), _scanClock);
        var folders = new FolderStore(_db, _scanClock);
        _folderA = folders.Add(_rootA.Root);
        _folderB = folders.Add(_rootB.Root);
        _owner = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _scanClock, _ => DriveType.Fixed);
        _access = new ViewerAccess(_db);

        var sam = _accounts.Create("Sam", [_folderA.Id]);
        var kim = _accounts.Create("Kim", null);
        _host = new PartyGuest(new PartySeat(0, Viewer.Owner.UserId, "Owner"), Viewer.Owner);
        _sam = new PartyGuest(new PartySeat(7, sam.Id, "Sam"), _accounts.ViewerOf(sam));
        _kim = new PartyGuest(new PartySeat(8, kim.Id, "Kim"), _accounts.ViewerOf(kim));
        _kimsPhone = new PartyGuest(new PartySeat(9, kim.Id, "Kim"), _accounts.ViewerOf(kim));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _rootA.Dispose();
        _rootB.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The lookups default to the ones the app wires in.
    private PartyHub NewHub(Func<int, int, double>? savedPositionS = null, Func<Viewer, int, int?>? nextFile = null)
    {
        var hub = new PartyHub(
            _access, nextFile ?? ((viewer, fileId) => _owner.ForViewer(viewer).NextEpisodeFileAfter(fileId)), savedPositionS ?? _progress.ResumeS, _clock);
        hub.Changed += news =>
        {
            _changes++;
            _news = news;
        };
        return hub;
    }

    private int Movie(string name) => _titles.Upsert(new TitleDetails(
        _tmdbId++, TitleKind.Movie, name, 2020, null, $"About {name}.", 7.0, "/p.jpg", 100, []));

    private int Show(string name, int episodes)
    {
        var id = _titles.Upsert(new TitleDetails(_tmdbId++, TitleKind.Show, name, 2015, null, "About.", 8.0, "/p.jpg", 45, [1]));
        _titles.UpsertEpisodes(id, new SeasonDetails(
            1, Enumerable.Range(1, episodes).Select(n => new EpisodeDetails(1, n, $"{name} 1x{n}", 45, null)).ToList()));
        return id;
    }

    private async Task<int> FileIn(LibraryFolder folder, TempLibrary root, string relPath, int titleId, params (int Season, int Number)[] episodes)
    {
        root.File(relPath, 4096);
        await _scanner.ScanAsync(folder, Ct);
        var file = new FileStore(_db).ByFolder(folder.Id).Single(r => r.RelPath == relPath);
        Assert.True(_matches.SetMatch(file.Id, titleId, _titles.EpisodeIds(titleId, episodes), 1.0, "auto"));
        return file.Id;
    }

    // Deleted, and the next scan marks it missing.
    private async Task GoneFromDisk(LibraryFolder folder, TempLibrary root, string relPath)
    {
        File.Delete(root.PathOf(relPath));
        await _scanner.ScanAsync(folder, Ct);
    }

    private Task<int> OpenFilm(string name = "Heat") => FileIn(_folderA, _rootA, $"{name} (1995).mkv", Movie(name));

    private Task<int> PrivateFilm(string name = "Ronin") => FileIn(_folderB, _rootB, $"{name} (1998).mkv", Movie(name));

    private static IEnumerable<int> MemberIds(PartyState? state) => state!.Members.Select(m => m.Id);

    private static PartyCommand Send(PartyCommandKind kind, PartyState state) => new(kind, null, state.Seq);

    [Fact]
    public async Task Create_UnreachableFile_IsNull()
    {
        using var hub = NewHub();
        var hidden = await PrivateFilm();

        Assert.Null(hub.Create(_sam, hidden));
        Assert.Null(hub.Create(_sam, 99999));
        Assert.Empty(hub.List(Viewer.Owner));
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task Say_IsToldToTheRoomAlone_AndMovesNothing()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        var room = hub.Create(_host, film)!;
        hub.Join(_sam, room.Id);
        var seq = hub.Get(_host, room.Id)!.Seq;

        var said = hub.Say(_sam, room.Id, "Hi");

        Assert.Equal((SayOutcome.Said, "Hi", 7), (said.Outcome, said.Message!.Text, said.Message.From));
        Assert.False(_news!.Moved);
        Assert.Empty(_news.States);
        Assert.Equal([0, 7], _news.Lines.Keys.Order());
        Assert.Equal([said.Message], _news.Lines[0].Messages);
        Assert.Equal(seq, hub.Get(_host, room.Id)!.Seq);

        // Someone outside the room can neither write nor read.
        Assert.Equal(SayOutcome.NotSeated, hub.Say(_kim, room.Id, "Hi").Outcome);
        Assert.Null(hub.Messages(_kim, room.Id, 0));
        Assert.Equal([said.Message], hub.Messages(_host, room.Id, said.Message.Id - 1));
    }

    [Fact]
    public async Task ChatAndState_ComeTogether_WithACommand()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;

        hub.Command(_host, room.Id, Send(PartyCommandKind.Start, room));

        Assert.True(_news!.Moved);
        Assert.Equal("Owner started playback", Assert.Single(_news.Lines[0].Messages).Text);
        Assert.Equal(_news.Lines[0].Messages[0].Id, _news.States[0].LastMessageId);
    }

    [Fact]
    public async Task Create_ReturnsTheRoom_AsTheHostSeesIt()
    {
        using var hub = NewHub();
        var film = await OpenFilm();

        var state = hub.Create(_sam, film);

        Assert.NotNull(state);
        Assert.Matches("^[0-9a-f]{32}$", state.Id);
        Assert.Equal(film, state.FileId);
        Assert.Equal("Heat", state.Title);
        Assert.Equal(_sam.Seat.Id, state.You);
        Assert.True(Assert.Single(state.Members).IsHost);
        Assert.Equal(1, _changes);
    }

    [Fact]
    public async Task List_LeavesOutRoomsTheViewerCantReach()
    {
        using var hub = NewHub();
        var open = hub.Create(_host, await OpenFilm())!;
        var closed = hub.Create(_kim, await PrivateFilm())!;

        Assert.Equal([open.Id], hub.List(_sam.Viewer).Select(r => r.Id));
        Assert.Equal(new[] { open.Id, closed.Id }.Order(StringComparer.Ordinal), hub.List(Viewer.Owner).Select(r => r.Id).Order(StringComparer.Ordinal));
        var summary = Assert.Single(hub.List(_sam.Viewer));
        Assert.Equal("Owner", summary.HostName);
        Assert.Equal(1, summary.People);
    }

    [Fact]
    public async Task Get_UnreachableRoom_IsNull_LikeAnUnknownOne()
    {
        using var hub = NewHub();
        var room = hub.Create(_kim, await PrivateFilm())!;

        Assert.Null(hub.Get(_sam, room.Id));
        Assert.Null(hub.Get(_sam, "00000000000000000000000000000000"));
        Assert.Null(hub.Join(_sam, room.Id));
        Assert.Null(hub.Command(_sam, room.Id, Send(PartyCommandKind.Pause, room)));
        Assert.Null(hub.SetControl(_sam, room.Id, PartyControl.HostOnly));
        Assert.Null(hub.Report(_sam, room.Id, new PartyStatus(MemberState.Ready, 0)));
        Assert.Equal([_kim.Seat.Id], MemberIds(hub.Get(_kim, room.Id)));
        Assert.Equal(-1, hub.Get(_host, room.Id)!.You);
    }

    [Fact]
    public async Task OnlyMembers_Command_SetControl_AndReport()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;

        Assert.Null(hub.Command(_sam, room.Id, new PartyCommand(PartyCommandKind.Start, null, null)));
        Assert.Null(hub.SetControl(_sam, room.Id, PartyControl.HostOnly));
        Assert.Null(hub.Report(_sam, room.Id, new PartyStatus(MemberState.Ready, 0)));
        Assert.Equal(room.Seq, hub.Get(_host, room.Id)!.Seq);
    }

    [Fact]
    public async Task Join_MovesTheDeviceOutOfItsOtherRoom()
    {
        using var hub = NewHub();
        var first = hub.Create(_host, await OpenFilm("Heat"))!;
        var second = hub.Create(_kim, await OpenFilm("Alien"))!;

        Assert.NotNull(hub.Join(_sam, first.Id));
        var joined = hub.Join(_sam, second.Id);

        Assert.Equal([_kim.Seat.Id, _sam.Seat.Id], MemberIds(joined));
        Assert.Equal([_host.Seat.Id], MemberIds(hub.Get(_host, first.Id)));

        // Creating a room moves the device too, and the room it leaves empty goes.
        var third = hub.Create(_kim, await OpenFilm("Brazil"))!;
        Assert.Equal([_sam.Seat.Id], MemberIds(hub.Get(_sam, second.Id)));
        Assert.Equal(3, hub.List(Viewer.Owner).Count);
        Assert.Equal([_kim.Seat.Id], MemberIds(hub.Get(_kim, third.Id)));
    }

    [Fact]
    public async Task Join_Twice_KeepsOneSeat()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        var joined = hub.Join(_sam, room.Id)!;
        var changes = _changes;

        var again = hub.Join(_sam, room.Id);

        Assert.Equal(joined.Seq, again!.Seq);
        Assert.Equal([_host.Seat.Id, _sam.Seat.Id], MemberIds(again));
        Assert.Equal(changes, _changes);
    }

    [Fact]
    public async Task Create_StartsAtTheHostsSavedPosition()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        _progress.Save(Viewer.Owner.UserId, film, 600, 2700);
        _progress.Save(_sam.Seat.UserId, film, 90, 2700);

        var room = hub.Create(_host, film)!;

        Assert.Equal(600, room.PositionS);
        Assert.Equal(600, hub.Join(_sam, room.Id)!.PositionS);
    }

    [Fact]
    public async Task Create_WatchedFile_StartsAtZero()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        _progress.Save(Viewer.Owner.UserId, film, 2650, 2700);
        _progress.SetWatched(Viewer.Owner.UserId, film, true);

        Assert.Equal(0, hub.Create(_host, film)!.PositionS);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-5)]
    public async Task Create_UnsoundSavedPosition_StartsAtZero(double savedS)
    {
        using var hub = NewHub((_, _) => savedS);

        Assert.Equal(0, hub.Create(_host, await OpenFilm())!.PositionS);
    }

    [Fact]
    public async Task Next_MovesTheRoom_AndDropsWhoCantReachIt()
    {
        using var hub = NewHub();
        var show = Show("Skippy", 2);
        var first = await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1));
        var second = await FileIn(_folderB, _rootB, "Skippy.S01E02.mkv", show, (1, 2));
        var room = hub.Create(_host, first)!;
        hub.Join(_sam, room.Id);
        var joined = hub.Join(_kim, room.Id)!;

        // Moving on is the host's.
        Assert.Equal(joined.Seq, hub.Command(_kim, room.Id, Send(PartyCommandKind.Next, joined))!.Seq);
        var changes = _changes;

        var moved = hub.Command(_host, room.Id, Send(PartyCommandKind.Next, joined))!;

        Assert.Equal(second, moved.FileId);
        Assert.Equal("Skippy S01E02", moved.Title);
        Assert.False(moved.Started);
        Assert.Equal(0, moved.PositionS);
        Assert.Equal([_host.Seat.Id, _kim.Seat.Id], MemberIds(moved));
        Assert.Null(hub.Get(_sam, room.Id));
        Assert.Equal(changes + 1, _changes);
    }

    [Fact]
    public async Task Next_WithNoNextFile_ChangesNothing()
    {
        using var hub = NewHub();
        var show = Show("Skippy", 2);
        var last = hub.Create(_host, await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1)))!;
        var film = hub.Create(_kim, await OpenFilm())!;
        var changes = _changes;

        var afterLast = hub.Command(_host, last.Id, Send(PartyCommandKind.Next, last))!;
        var afterFilm = hub.Command(_kim, film.Id, Send(PartyCommandKind.Next, film))!;

        Assert.Equal((last.FileId, last.Seq), (afterLast.FileId, afterLast.Seq));
        Assert.Equal((film.FileId, film.Seq), (afterFilm.FileId, afterFilm.Seq));
        Assert.Equal(changes, _changes);
    }

    // Ended, as far as the room can tell: the scanned files have no known length, so any end counts.
    private static PartyState? Ended(PartyHub hub, PartyGuest host, PartyState room)
    {
        var started = hub.Command(host, room.Id, new PartyCommand(PartyCommandKind.Start, null, null))!;
        Assert.False(started.CanMoveOn);
        return hub.Report(host, room.Id, new PartyStatus(MemberState.Ended, 60));
    }

    [Fact]
    public async Task Next_WithNoNextFile_StateSaysSo()
    {
        using var hub = NewHub();
        var show = Show("Skippy", 2);
        var last = hub.Create(_host, await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1)))!;
        var film = hub.Create(_kim, await OpenFilm())!;

        var lastEnded = Ended(hub, _host, last)!;
        var filmEnded = Ended(hub, _kim, film)!;

        Assert.True(lastEnded.Ended && filmEnded.Ended);
        Assert.False(lastEnded.CanMoveOn);
        Assert.False(filmEnded.CanMoveOn);
    }

    [Fact]
    public async Task Ended_WithANextFile_StateSaysSo()
    {
        var asked = 0;
        using var hub = NewHub(nextFile: (viewer, fileId) =>
        {
            asked++;
            return _owner.ForViewer(viewer).NextEpisodeFileAfter(fileId);
        });
        var show = Show("Skippy", 2);
        var first = await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1));
        await FileIn(_folderA, _rootA, "Skippy.S01E02.mkv", show, (1, 2));
        var room = hub.Create(_host, first)!;
        hub.Join(_sam, room.Id);
        Assert.False(room.CanMoveOn);

        var ended = Ended(hub, _host, room)!;
        Assert.True(ended.CanMoveOn);
        Assert.True(hub.Get(_sam, room.Id)!.CanMoveOn);

        // Asked once for the ended room, not again for each status that changes nothing.
        hub.Report(_host, room.Id, new PartyStatus(MemberState.Ended, 60));
        hub.Get(_host, room.Id);
        Assert.Equal(1, asked);

        var moved = hub.Command(_host, room.Id, Send(PartyCommandKind.Next, ended))!;
        Assert.False(moved.Ended);
        Assert.False(moved.CanMoveOn);
    }

    [Fact]
    public async Task Ended_HostLimitedToSomeFolders_IsAskedForTheNextFileOnce()
    {
        var asked = 0;
        using var hub = NewHub(nextFile: (viewer, fileId) =>
        {
            asked++;
            return _owner.ForViewer(viewer).NextEpisodeFileAfter(fileId);
        });
        var show = Show("Skippy", 2);
        var first = await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1));
        await FileIn(_folderA, _rootA, "Skippy.S01E02.mkv", show, (1, 2));

        // The server makes a viewer anew for each request: equal, never the same object.
        PartyGuest Sam() => new(_sam.Seat, _sam.Viewer with { AllowedFolderIds = new HashSet<int>(_sam.Viewer.AllowedFolderIds!) });
        var room = hub.Create(Sam(), first)!;
        Assert.True(Ended(hub, Sam(), room)!.CanMoveOn);

        for (var i = 0; i < 5; i++)
        {
            hub.Report(Sam(), room.Id, new PartyStatus(MemberState.Ended, 60));
            Assert.True(hub.Get(Sam(), room.Id)!.CanMoveOn);
        }

        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Next_ToTheSameFile_ChangesNothing()
    {
        using var hub = NewHub(nextFile: (_, fileId) => fileId);
        var room = hub.Create(_host, await OpenFilm())!;
        var changes = _changes;

        var same = hub.Command(_host, room.Id, Send(PartyCommandKind.Next, room))!;

        Assert.Equal((room.FileId, room.Seq), (same.FileId, same.Seq));
        Assert.Equal(changes, _changes);
    }

    [Fact]
    public async Task Next_ToAFileGoneFromDisk_ChangesNothing()
    {
        using var hub = NewHub();
        var show = Show("Skippy", 3);
        var first = await FileIn(_folderA, _rootA, "Skippy.S01E01.mkv", show, (1, 1));
        await FileIn(_folderA, _rootA, "Skippy.S01E02.mkv", show, (1, 2));
        await FileIn(_folderA, _rootA, "Skippy.S01E03.mkv", show, (1, 3));
        await GoneFromDisk(_folderA, _rootA, "Skippy.S01E02.mkv");
        var room = hub.Create(_host, first)!;

        // The room moves on by one, so the episode after the missing one is no answer either.
        var next = hub.Command(_host, room.Id, Send(PartyCommandKind.Next, room))!;

        Assert.Equal((first, room.Seq), (next.FileId, next.Seq));
    }

    [Fact]
    public async Task Create_MissingFile_IsNull()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        await GoneFromDisk(_folderA, _rootA, "Heat (1995).mkv");

        Assert.NotNull(_access.File(Viewer.Owner, film));
        Assert.Null(hub.Create(_host, film));
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task AccessTakenAway_RemovesTheMember()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        var room = hub.Create(_host, film)!;
        hub.Join(_sam, room.Id);
        hub.Join(_kim, room.Id);
        var changes = _changes;

        _accounts.SetFolders(_sam.Seat.UserId, [_folderB.Id]);
        var narrowed = _accounts.ViewerOf(_accounts.Get(_sam.Seat.UserId)!);
        hub.RemoveUnreachable(narrowed);

        Assert.Equal([_host.Seat.Id, _kim.Seat.Id], MemberIds(hub.Get(_host, room.Id)));
        Assert.Null(hub.Get(_sam with { Viewer = narrowed }, room.Id));
        Assert.Equal(changes + 1, _changes);

        // A hide reaches everyone over the network, and the owner at this PC still sees the file.
        _owner.SetHidden(TargetKind.File, film, true);
        hub.RemoveUnreachable();

        Assert.Equal([_host.Seat.Id], MemberIds(hub.Get(_host, room.Id)));
    }

    [Fact]
    public async Task AccessTakenAway_TheMembersOwnNextRequestRemovesThem()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Join(_sam, room.Id);
        _accounts.SetFolders(_sam.Seat.UserId, [_folderB.Id]);
        var narrowed = _sam with { Viewer = _accounts.ViewerOf(_accounts.Get(_sam.Seat.UserId)!) };

        Assert.Null(hub.Report(narrowed, room.Id, new PartyStatus(MemberState.Ready, 0)));

        Assert.Equal([_host.Seat.Id], MemberIds(hub.Get(_host, room.Id)));
    }

    [Fact]
    public async Task DeviceSignedOut_RemovesTheMember()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Join(_sam, room.Id);
        hub.Join(_kim, room.Id);
        var other = hub.Create(_kimsPhone, await OpenFilm("Alien"))!;

        hub.RemoveDevice(_sam.Seat.Id);
        Assert.Equal([_host.Seat.Id, _kim.Seat.Id], MemberIds(hub.Get(_host, room.Id)));

        // A closed account takes every device of it, and a room left empty goes.
        hub.RemoveAccount(_kim.Seat.UserId);
        Assert.Equal([_host.Seat.Id], MemberIds(hub.Get(_host, room.Id)));
        Assert.Null(hub.Get(_host, other.Id));
    }

    [Fact]
    public async Task Leave_EndsTheSeat_AndAnyoneMayCallIt()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Join(_sam, room.Id);
        var changes = _changes;

        hub.Leave(_kim.Seat.Id, room.Id);
        Assert.Equal(changes, _changes);

        hub.Leave(_sam.Seat.Id, room.Id);
        Assert.Equal([_host.Seat.Id], MemberIds(hub.Get(_host, room.Id)));
        Assert.Equal(changes + 1, _changes);
    }

    [Fact]
    public async Task WallClockStep_DoesNotMoveRooms()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Join(_sam, room.Id);
        hub.Command(_host, room.Id, new PartyCommand(PartyCommandKind.Start, null, null));
        _clock.Advance(TimeSpan.FromSeconds(10));
        var before = hub.Get(_host, room.Id)!;

        _clock.StepWallClock(TimeSpan.FromHours(3));
        hub.Tick();

        var after = hub.Get(_host, room.Id);
        Assert.NotNull(after);
        Assert.Equal(MemberIds(before), MemberIds(after));
        Assert.Equal(before with { Members = after.Members }, after);
    }

    [Fact]
    public async Task EndAll_EmptiesTheHub_AndRaisesChanged()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Create(_kim, await OpenFilm("Alien"));
        var changes = _changes;

        hub.EndAll();

        Assert.Empty(hub.List(Viewer.Owner));
        Assert.Null(hub.Get(_host, room.Id));
        Assert.Equal(changes + 1, _changes);
        Assert.True(Assert.Single(_clock.Timers).Disposed);

        hub.EndAll();
        Assert.Equal(changes + 1, _changes);
    }

    [Fact]
    public async Task EmptyRoom_IsDropped()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        var timer = Assert.Single(_clock.Timers);
        Assert.Equal(PartyRules.TickEvery, timer.Period);

        hub.Leave(_host.Seat.Id, room.Id);

        Assert.Empty(hub.List(Viewer.Owner));
        Assert.Null(hub.Get(_host, room.Id));
        Assert.True(timer.Disposed);
    }

    [Fact]
    public async Task Tick_LetsSilentMembersGo_AndDropsTheRoomTheyLeaveEmpty()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Join(_sam, room.Id);
        var changes = _changes;

        _clock.Advance(PartyRules.SilentAfter - TimeSpan.FromSeconds(1));
        hub.Report(_sam, room.Id, new PartyStatus(MemberState.Ready, 0));
        hub.Tick();
        Assert.Equal(2, hub.Get(_host, room.Id)!.Members.Count);

        _clock.Advance(TimeSpan.FromSeconds(1));
        hub.Tick();
        Assert.Equal([_sam.Seat.Id], MemberIds(hub.Get(_sam, room.Id)));
        Assert.True(_changes > changes);

        _clock.Advance(PartyRules.SilentAfter);
        hub.Tick();
        Assert.Empty(hub.List(Viewer.Owner));
        Assert.True(Assert.Single(_clock.Timers).Disposed);
    }

    [Fact]
    public async Task Command_AnswersTheStateWhateverTheOutcome()
    {
        using var hub = NewHub();
        var room = hub.Create(_host, await OpenFilm())!;
        var started = hub.Command(_host, room.Id, new PartyCommand(PartyCommandKind.Start, null, null))!;
        hub.Join(_sam, room.Id);
        Assert.Equal(50, hub.Command(_host, room.Id, new PartyCommand(PartyCommandKind.Seek, 50, started.Seq))!.PositionS);

        var stale = hub.Command(_sam, room.Id, Send(PartyCommandKind.Pause, started))!;
        Assert.True(stale.Playing);
        Assert.Equal(_sam.Seat.Id, stale.You);

        var paused = hub.Command(_sam, room.Id, Send(PartyCommandKind.Pause, stale))!;
        Assert.False(paused.Playing);
        Assert.Equal(stale.Seq + 1, paused.Seq);
    }

    [Fact]
    public async Task TheTimerRunsOnlyWhileThereIsARoom()
    {
        using var hub = NewHub();
        hub.Create(_host, await OpenFilm());
        hub.Create(_kim, await OpenFilm("Alien"));
        Assert.Single(_clock.Timers);

        hub.EndAll();
        hub.Create(_host, await OpenFilm("Brazil"));

        Assert.Equal(2, _clock.Timers.Count);
        Assert.False(_clock.Timers[1].Disposed);

        hub.Dispose();
        Assert.True(_clock.Timers[1].Disposed);
    }

    [Fact]
    public async Task LocalService_SitsInSeatZero_AsTheOwner_AndLeavesOnlyItsOwnRoom()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        using var local = new LocalPartyService(hub, () => true, () => "Living room");

        var mine = await local.CreateAsync(film, Ct);
        var sams = hub.Create(_sam, film)!;

        Assert.Equal((0, "Living room"), (mine!.You, Assert.Single(mine.Members).Name));
        await local.LeaveAsync(sams.Id, Ct);
        Assert.Equal([0], MemberIds(hub.Get(_host, mine.Id)));
        await local.LeaveAsync(mine.Id, Ct);
        Assert.Null(hub.Get(_host, mine.Id));
    }

    [Fact]
    public async Task Change_CarriesTheRoom_AsEachOfItsMembersSeesIt_AndNamesNoOther()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        var room = hub.Create(_host, film)!;
        Assert.Equal([_host.Seat.Id], _news!.States.Keys);
        var kims = hub.Create(_kim, film)!;
        Assert.Equal([_kim.Seat.Id], _news.States.Keys);

        var joined = hub.Join(_sam, room.Id)!;
        Assert.Equal([_host.Seat.Id, _sam.Seat.Id], _news.States.Keys.Order());
        Assert.All(_news.States, told => Assert.Equal((told.Key, room.Id, joined.Seq), (told.Value.You, told.Value.Id, told.Value.Seq)));

        // Joining there leaves the other room, which has nobody left to tell.
        hub.Join(_kim, room.Id);
        Assert.Equal([0, 7, 8], _news.States.Keys.Order());
        Assert.All(_news.States.Values, told => Assert.Equal(room.Id, told.Id));
        Assert.Null(hub.Get(_kim, kims.Id));

        // Who is gone hears no state, and asks.
        hub.Moderate(_host, room.Id, _sam.Seat.Id, PartyModeration.Block);
        Assert.Equal([0, 8], _news.States.Keys.Order());
        hub.RemoveDevice(_kim.Seat.Id);
        Assert.Equal([0], _news.States.Keys);
        hub.EndAll();
        Assert.Empty(_news.States);
    }

    // Looking for the next file reads the library, which can fail. The change is told all the same, without a state.
    [Fact]
    public async Task Change_WhoseStateCantBeWorkedOut_IsStillTold()
    {
        var busy = false;
        using var hub = NewHub(nextFile: (_, _) => busy ? throw new InvalidOperationException("The library is busy.") : null);
        var room = hub.Create(_host, await OpenFilm())!;
        hub.Join(_sam, room.Id);
        hub.Command(_host, room.Id, new PartyCommand(PartyCommandKind.Start, null, null));
        Assert.True(hub.Command(_host, room.Id, new PartyCommand(PartyCommandKind.Seek, 5_990, hub.Get(_host, room.Id)!.Seq))!.Playing);
        Assert.True(hub.Report(_host, room.Id, new PartyStatus(MemberState.Ended, 5_990))!.Ended);
        var changes = _changes;

        busy = true;
        hub.RemoveDevice(_sam.Seat.Id);

        Assert.Equal(changes + 1, _changes);
        Assert.Empty(_news!.States);
    }

    // The hub raises Changed on its timer thread or a request's. Neither may wait for whoever listens.
    [Fact]
    public async Task LocalService_RaisesChanged_WithoutHoldingUpTheHub()
    {
        using var hub = NewHub();
        var film = await OpenFilm();
        using var local = new LocalPartyService(hub, () => true, () => "Living room");
        using var release = new ManualResetEventSlim();
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        local.Changed += () =>
        {
            release.Wait(Ct);
            heard.TrySetResult();
        };

        Assert.NotNull(await Task.Run(() => hub.Create(_sam, film), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct));
        release.Set();

        await heard.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    /// <summary>
    /// A clock that moves only when told to. Its wall clock can also be set apart from its timestamps, as when a PC's clock
    /// is changed. Its timers record how they were made and never fire.
    /// </summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        private long _stamp;

        public List<Timer> Timers { get; } = [];

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by)
        {
            _now += by;
            _stamp += by.Ticks;
        }

        public void StepWallClock(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long GetTimestamp() => _stamp;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(period);
            Timers.Add(timer);
            return timer;
        }

        public sealed class Timer(TimeSpan period) : ITimer
        {
            public TimeSpan Period { get; } = period;

            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
