using System.Diagnostics;
using System.Security.Cryptography;
using ReelCabin.Core.Library;

namespace ReelCabin.Core.Party;

/// <summary>Who calls the hub: the seat they take and what they may reach as of this call.</summary>
public sealed record PartyGuest(PartySeat Seat, Viewer Viewer);

/// <summary>What a change to the hub's rooms means for each device.</summary>
/// <param name="States">By seat id, the new state of the room each seated device is in. A device that isn't here is in no
/// room that changed, and all it may hear is that something did.</param>
/// <param name="Lines">By seat id, what is new in the chat of the room the device is in.</param>
/// <param name="Moved">A room changed, came or went. False when all that is new is something somebody wrote, which is
/// nobody's business outside that room.</param>
public sealed record PartyNews(IReadOnlyDictionary<int, PartyState> States, IReadOnlyDictionary<int, PartyLines> Lines, bool Moved);

/// <summary>
/// Every watch-together room the sharing server holds. Request threads and the hub's own timer call in at once, so one
/// lock covers every room, and <see cref="Changed"/> is raised outside it. A room whose file the caller can't reach
/// answers as one that doesn't exist, and a member who can no longer reach it leaves. A device sits in one room at most.
/// <para>
/// The hub's time is the wall clock read once at construction, run on by timestamps, so a change to this PC's clock
/// moves no room and no member's silence. A room's state says whether Next can move it on
/// (<see cref="PartyState.CanMoveOn"/>), worked out once each time an ended room changes.
/// </para>
/// </summary>
/// <param name="nextFile">The file to play after a given one, for a viewer, or null for none.</param>
/// <param name="savedPositionS">Where an account's playback of a file starts, in seconds.</param>
public sealed class PartyHub(ViewerAccess access, Func<Viewer, int, int?> nextFile, Func<int, int, double> savedPositionS, TimeProvider time)
    : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private readonly long _startMs = time.GetUtcNow().ToUnixTimeMilliseconds();
    private readonly long _startStamp = time.GetTimestamp();
    private ITimer? _ticker;
    private bool _disposed;

    /// <summary>
    /// A room's <see cref="PartyState.Seq"/> moved, a room came or went, or somebody wrote in one. Two changes at once can
    /// be raised the wrong way round, which the Seq and the lines' ids tell.
    /// </summary>
    public event Action<PartyNews>? Changed;

    /// <summary>The rooms whose file the viewer can reach.</summary>
    public IReadOnlyList<PartySummary> List(Viewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        PartySummary[] rooms;
        lock (_gate)
            rooms = [.. _rooms.Values.Where(r => !r.Party.IsBlocked(viewer.UserId)).Select(r => r.Party.Summary())];

        var reachable = rooms.Select(r => r.FileId).Distinct().Where(fileId => CanReach(viewer, fileId)).ToHashSet();
        return [.. rooms.Where(r => reachable.Contains(r.FileId))];
    }

    /// <summary>Opens a room with <paramref name="who"/> as its host, after taking them out of any other room.</summary>
    /// <returns>Null for a file the caller can't reach, that doesn't exist or that is gone from disk.</returns>
    public PartyState? Create(PartyGuest who, int fileId)
    {
        ArgumentNullException.ThrowIfNull(who);
        if (access.File(who.Viewer, fileId) is not { Missing: false } file)
            return null;

        // The room doesn't check where it starts, and a saved position comes from another PC.
        var startS = savedPositionS(who.Seat.UserId, fileId);
        if (!double.IsFinite(startS) || startS < 0)
            startS = 0;

        PartyState state;
        PartyNews news;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var nowMs = NowMs();
            LeaveAny(who.Seat.Id, nowMs);
            var room = new Room(new PartyRoom(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), ToPartyFile(file), who.Seat, startS, nowMs));
            room.Viewers[who.Seat.Id] = who.Viewer;
            _rooms.Add(room.Party.Id, room);
            _ticker ??= time.CreateTimer(_ => Tick(), null, PartyRules.TickEvery, PartyRules.TickEvery);
            state = StateOf(room, who.Seat.Id, nowMs);
            news = News(nowMs, moved: true);
        }

        Changed?.Invoke(news);
        return state;
    }

    /// <returns>Null for no such room, or one whose file the caller can't reach.</returns>
    public PartyState? Get(PartyGuest who, string id) => Act(who, id, membersOnly: false, (_, _) => false);

    public PartyDetails? GetDetails(PartyGuest who, string id, long? activityVersion)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate)
        {
            return _rooms.TryGetValue(id, out var room) && IsMember(room, who.Seat.Id) && CanReach(who.Viewer, room.Party.File.FileId)
                ? room.Party.Details(who.Seat.Id, activityVersion)
                : null;
        }
    }

    /// <summary>Seats <paramref name="who"/> in the room, after taking them out of any other one.</summary>
    /// <returns>Null for no such room, or one whose file the caller can't reach.</returns>
    public PartyState? Join(PartyGuest who, string id) => Act(who, id, membersOnly: false, (room, nowMs) =>
    {
        var leftOther = LeaveAny(who.Seat.Id, nowMs, except: room);
        room.Viewers[who.Seat.Id] = who.Viewer;
        room.Party.Join(who.Seat, nowMs);
        return leftOther;
    });

    /// <summary>
    /// Takes the device out of room <paramref name="id"/>. A device in another room, or in none, stays where it is: a
    /// leave that arrives after a join elsewhere is about the room it names.
    /// </summary>
    public void Leave(int seatId, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Change(nowMs => _rooms.GetValueOrDefault(id) is { } room && IsMember(room, seatId) && Remove(room, seatId, nowMs));
    }

    /// <summary>
    /// Applies a command. Next moves the room to <c>nextFile</c> of the current one, for the host only, and first lets go
    /// of every member who can't reach that file. A next file that is gone from disk refuses it.
    /// </summary>
    /// <returns>Null unless the caller is a member. Otherwise the state, whether or not the command took.</returns>
    public PartyState? Command(PartyGuest who, string id, PartyCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Act(who, id, membersOnly: true, (room, nowMs) =>
        {
            if (command.Kind == PartyCommandKind.Next)
                MoveOn(room, who, nowMs);
            else
                room.Party.Command(who.Seat.Id, command, nowMs);
            return false;
        });
    }

    /// <returns>Null unless the caller is a member.</returns>
    public PartyState? SetControl(PartyGuest who, string id, PartyControl control) => Act(who, id, membersOnly: true, (room, nowMs) =>
    {
        room.Party.SetControl(who.Seat.Id, control, nowMs);
        return false;
    });

    public PartyState? Moderate(PartyGuest who, string id, int targetId, PartyModeration action) =>
        Act(who, id, membersOnly: true, (room, nowMs) =>
        {
            if (room.Party.Moderate(who.Seat.Id, targetId, action, nowMs) && action == PartyModeration.Block)
                foreach (var gone in room.Viewers.Keys.Except(room.Party.Seats.Select(s => s.Id)).ToList())
                    room.Viewers.Remove(gone);
            return false;
        }, hostOnly: true);

    /// <returns>Null unless the caller is a member.</returns>
    public PartyState? Report(PartyGuest who, string id, PartyStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return Act(who, id, membersOnly: true, (room, nowMs) =>
        {
            room.Party.Report(who.Seat.Id, status, nowMs);
            return false;
        });
    }

    /// <summary>Puts what the caller wrote into the room's chat. Only members can write, so nobody the host blocked can.</summary>
    public PartySaid Say(PartyGuest who, string id, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var said = new PartySaid(SayOutcome.NotSeated);
        Act(who, id, membersOnly: true, (room, nowMs) =>
        {
            said = room.Party.Say(who.Seat.Id, text, nowMs);
            return false;
        });
        return said;
    }

    /// <summary>The lines of the room's chat after <paramref name="after"/>, oldest first.</summary>
    /// <returns>Null unless the caller is a member.</returns>
    public IReadOnlyList<PartyMessage>? Messages(PartyGuest who, string id, long after)
    {
        IReadOnlyList<PartyMessage>? lines = null;
        Act(who, id, membersOnly: true, (room, _) =>
        {
            lines = room.Party.Messages(after);
            return false;
        });
        return lines;
    }

    /// <summary>Lets go of every member who can no longer reach their room's file, as they could at their last call.</summary>
    public void RemoveUnreachable() => RemoveWhere(_ => true);

    /// <summary>
    /// The account's folders changed: its members reach what <paramref name="viewer"/> reaches from now on, and leave
    /// the rooms it can't.
    /// </summary>
    public void RemoveUnreachable(Viewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        RemoveWhere(seat => seat.UserId == viewer.UserId, viewer);
    }

    /// <summary>Takes every device of the account out of its room.</summary>
    public void RemoveAccount(int userId) => Change(nowMs =>
    {
        var changed = false;
        foreach (var room in _rooms.Values.ToList())
        {
            foreach (var seat in room.Party.Seats.Where(s => s.UserId == userId))
                changed |= Remove(room, seat.Id, nowMs);
        }

        return changed;
    });

    /// <summary>Takes the device out of whichever room it is in.</summary>
    public void RemoveDevice(int deviceId) => Change(nowMs => LeaveAny(deviceId, nowMs));

    /// <summary>Closes every room.</summary>
    public void EndAll() => Change(_ =>
    {
        var changed = _rooms.Count > 0;
        _rooms.Clear();
        StopTickerIfIdle();
        return changed;
    });

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _rooms.Clear();
            StopTickerIfIdle();
        }
    }

    /// <summary>Runs each room's <see cref="PartyRoom.Tick"/> and drops the rooms it leaves empty.</summary>
    internal void Tick() => Change(nowMs =>
    {
        var changed = false;
        foreach (var room in _rooms.Values.ToList())
        {
            if (!room.Party.Tick(nowMs))
                continue;

            changed = true;
            foreach (var gone in room.Viewers.Keys.Except(room.Party.Seats.Select(s => s.Id)).ToList())
                room.Viewers.Remove(gone);
            DropIfEmpty(room);
        }

        return changed;
    });

    // act runs under the lock, given the time, and returns whether it changed anything.
    private void Change(Func<long, bool> act)
    {
        PartyNews? news;
        lock (_gate)
        {
            var nowMs = NowMs();
            news = act(nowMs) ? News(nowMs, moved: true) : null;
        }

        if (news is not null)
            Changed?.Invoke(news);
    }

    // Called with _gate held, after a change: what every seated device sees of each room that moved since it was last told.
    private PartyNews News(long nowMs, bool moved)
    {
        var lines = new Dictionary<int, PartyLines>();
        foreach (var room in _rooms.Values.Where(r => r.ToldMessageId != r.Party.LastMessageId))
        {
            var fresh = new PartyLines(room.Party.Id, room.Party.Messages(room.ToldMessageId));
            room.ToldMessageId = room.Party.LastMessageId;
            foreach (var seat in room.Party.Seats)
                lines[seat.Id] = fresh;
        }

        var states = new Dictionary<int, PartyState>();
        foreach (var room in _rooms.Values.Where(r => r.ToldSeq != r.Party.Seq))
        {
            room.ToldSeq = room.Party.Seq;
            foreach (var seat in room.Party.Seats)
            {
                try
                {
                    states[seat.Id] = StateOf(room, seat.Id, nowMs);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // Looking for the next file failed. Without a state the device hears that something changed, and asks.
                    Trace.TraceWarning($"A room's state couldn't be sent along: {e.Message}");
                }
            }
        }

        return new PartyNews(states, lines, moved);
    }

    // act runs under the lock with a room the caller reaches, and returns true when it changed anything beyond that
    // room's Seq and chat, which are watched here.
    private PartyState? Act(PartyGuest who, string id, bool membersOnly, Func<Room, long, bool> act, bool hostOnly = false)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(id);

        PartyState? state = null;
        PartyNews? news;
        lock (_gate)
        {
            var changed = false;
            if (_rooms.GetValueOrDefault(id) is not { } room)
                return null;

            var nowMs = NowMs();
            var member = IsMember(room, who.Seat.Id);
            if (!CanReach(who.Viewer, room.Party.File.FileId))
            {
                changed = member && Remove(room, who.Seat.Id, nowMs);
            }
            else if (hostOnly && !room.Party.IsHost(who.Seat.Id))
            {
                return null;
            }
            else if (room.Party.IsBlocked(who.Seat.UserId))
            {
                // A client following the room can stop playback. No room details accompany the refusal.
                state = new PartyState(id, 0, 0, "", PartyControl.HostOnly, false, false, 0, nowMs, 0, null, false, [], -1, nowMs, Blocked: true);
            }
            else if (member || !membersOnly)
            {
                if (member)
                    room.Viewers[who.Seat.Id] = who.Viewer;

                var seq = room.Party.Seq;
                changed = act(room, nowMs) | room.Party.Seq != seq;
                state = StateOf(room, who.Seat.Id, nowMs);
            }

            news = changed || room.ToldMessageId != room.Party.LastMessageId ? News(nowMs, changed) : null;
        }

        if (news is not null)
            Changed?.Invoke(news);
        return state;
    }

    // Called with _gate held. Refused, the room stays as it was.
    private void MoveOn(Room room, PartyGuest who, long nowMs)
    {
        var party = room.Party;
        if (!party.IsHost(who.Seat.Id))
            return;
        if (NextFor(who.Viewer, party.File.FileId) is not { } next)
            return;

        foreach (var seat in party.Seats.Where(s => s.Id != who.Seat.Id && !CanReach(room.Viewers[s.Id], next.FileId)))
            Remove(room, seat.Id, nowMs);
        party.MoveTo(who.Seat.Id, ToPartyFile(next), nowMs);
    }

    // The file Next moves to from fileId for this viewer: another one, that they reach and that is on disk.
    private ReachableFile? NextFor(Viewer viewer, int fileId) =>
        nextFile(viewer, fileId) is { } nextId && nextId != fileId && access.File(viewer, nextId) is { Missing: false } next ? next : null;

    // Called with _gate held. Whether there is a next file is asked only of an ended room, once for each Seq and host.
    private PartyState StateOf(Room room, int seatId, long nowMs)
    {
        var state = room.Party.State(seatId, nowMs);
        if (!state.Ended || state.Members.FirstOrDefault(m => m.IsHost) is not { } host || !room.Viewers.TryGetValue(host.Id, out var viewer))
            return state;

        var asked = (state.Seq, host.Id, viewer);
        if (room.MoveOnAsked != asked)
        {
            room.MoveOnAsked = asked;
            room.CanMoveOn = NextFor(viewer, state.FileId) is not null;
        }

        return state with { CanMoveOn = room.CanMoveOn };
    }

    // viewer, when given, replaces the stored one of each seat that matches. A seat whose check fails leaves like one
    // that lost its access, and the checks after it still run.
    private void RemoveWhere(Func<PartySeat, bool> which, Viewer? viewer = null) => Change(nowMs =>
    {
        var changed = false;
        foreach (var room in _rooms.Values.ToList())
        {
            foreach (var seat in room.Party.Seats.Where(which))
            {
                if (viewer is not null)
                    room.Viewers[seat.Id] = viewer;
                if (!StillReaches(room.Viewers[seat.Id], room.Party.File.FileId))
                    changed |= Remove(room, seat.Id, nowMs);
            }
        }

        return changed;
    });

    // Called with _gate held.
    private bool LeaveAny(int seatId, long nowMs, Room? except = null)
    {
        var changed = false;
        foreach (var room in _rooms.Values.Where(r => r != except && IsMember(r, seatId)).ToList())
            changed |= Remove(room, seatId, nowMs);
        return changed;
    }

    // Called with _gate held.
    private bool Remove(Room room, int seatId, long nowMs)
    {
        room.Viewers.Remove(seatId);
        var changed = room.Party.Leave(seatId, nowMs);
        return DropIfEmpty(room) || changed;
    }

    // Called with _gate held.
    private bool DropIfEmpty(Room room)
    {
        if (!room.Party.IsEmpty || !_rooms.Remove(room.Party.Id))
            return false;

        StopTickerIfIdle();
        return true;
    }

    // Called with _gate held. A tick already on its way finds nothing to do.
    private void StopTickerIfIdle()
    {
        if (_rooms.Count > 0)
            return;

        _ticker?.Dispose();
        _ticker = null;
    }

    private bool CanReach(Viewer viewer, int fileId) => access.File(viewer, fileId) is not null;

    private bool StillReaches(Viewer viewer, int fileId)
    {
        try
        {
            return CanReach(viewer, fileId);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsMember(Room room, int seatId) => room.Party.Seats.Any(s => s.Id == seatId);

    // In Unix milliseconds, as every PartyState says it.
    private long NowMs() => _startMs + (long)time.GetElapsedTime(_startStamp).TotalMilliseconds;

    private static PartyFile ToPartyFile(ReachableFile file) => new(file.FileId, file.TitleId, file.Title, file.DurationS);

    /// <summary>A room, and what each member could reach at their last call.</summary>
    private sealed class Room(PartyRoom party)
    {
        public PartyRoom Party { get; } = party;

        /// <summary>By seat id, one per member.</summary>
        public Dictionary<int, Viewer> Viewers { get; } = [];

        /// <summary>The Seq its members were last told of.</summary>
        public long ToldSeq { get; set; }

        /// <summary>The newest line of the chat its members were told of.</summary>
        public long ToldMessageId { get; set; }

        /// <summary>The Seq, host and host's access <see cref="CanMoveOn"/> was worked out for.</summary>
        public (long Seq, int HostId, Viewer Viewer)? MoveOnAsked { get; set; }

        public bool CanMoveOn { get; set; }
    }
}
