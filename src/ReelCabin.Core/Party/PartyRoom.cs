using System.Globalization;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Party;

/// <summary>Someone who can be in a room.</summary>
/// <param name="Id">The device id; 0 is the sharing PC itself.</param>
/// <param name="UserId">The account the device signs in as.</param>
public sealed record PartySeat(int Id, int UserId, string Name, string? DeviceName = null);

/// <param name="DurationS">The file's length in seconds, or null when unknown.</param>
public sealed record PartyFile(int FileId, int TitleId, string Title, double? DurationS);

public enum CommandOutcome
{
    Applied,

    /// <summary>
    /// The command was based on a <see cref="PartyState.Seq"/> from before playback last changed, so the sender acted
    /// on a state that is gone. A change to the members alone leaves a command good: after a pause every member's
    /// player reports it, which changes the members, and a play sent in that moment is about the playback its sender saw.
    /// </summary>
    Stale,

    /// <summary>The sender may not give it now, or it lacks what it needs.</summary>
    Refused,
}

/// <summary>
/// One watch-together session: which file plays, where, and who is in it. Has no clock, I/O or locking of its own: time is
/// the nowMs argument, in Unix milliseconds, and the caller keeps calls from overlapping.
/// </summary>
/// <remarks>
/// While the room plays, a member who reports buffering for <see cref="PartyRules.StallAfter"/> holds it: playback stops
/// for everyone until they catch up or leave, <see cref="PartyRules.HoldLimit"/> passes, or the host continues. Catching
/// up is reporting ready or playing within <see cref="PartyRules.DriftLimit"/> of where the room stopped, without
/// buffering, for <see cref="PartyRules.StallAfter"/>. Both are <see cref="PartyRules.ExactStallAfter"/> for a member
/// whose player knows for itself how it is fed. After <see cref="PartyRules.HoldLimit"/> or Continue the member,
/// and anyone else stalled as long, is left behind, and so is anyone who joins a started room.
/// <para>
/// A member left behind holds no one, and a member whose hold ended by catching up who stalls again is left behind
/// without a hold, until they have reported playing within <see cref="PartyRules.DriftLimit"/> of the room, without
/// buffering, for <see cref="PartyRules.SteadyAfter"/> while it plays. Time the room doesn't play neither counts nor
/// starts that over. Buffering or drifting further does. So each member holds the room at most once per
/// <see cref="PartyRules.SteadyAfter"/> of steady play.
/// </para>
/// </remarks>
public sealed class PartyRoom
{
    private const int ActivityLimit = 50;
    private const int ChatLimit = 200;

    // As many messages as one device may send within this time.
    private const int MessagesAtOnce = 10;
    private static readonly TimeSpan MessagesWithin = TimeSpan.FromSeconds(10);

    // A member's skips closer together than this are one line in the chat.
    private static readonly TimeSpan SkipsAreOne = TimeSpan.FromSeconds(5);

    private readonly List<Member> _members = [];
    private readonly Dictionary<int, PartyBlockedMember> _blocked = [];
    private readonly HashSet<int> _restricted = [];
    private readonly Queue<PartyActivity> _activity = new(ActivityLimit);
    private long _activityVersion;
    private readonly List<PartyMessage> _chat = [];
    private readonly Dictionary<int, Queue<long>> _saidMs = [];
    private (long MessageId, int SeatId, long AtMs)? _lastSkip;
    private Member? _host;
    private Member? _holdFor;
    private long _holdSinceMs;
    private PartyControl _control = PartyControl.Anyone;
    private bool _started;
    private bool _playing;
    private bool _ended;
    private double _positionS;
    private long _atMs;
    private string? _lastActionBy;
    private PartyCommandKind? _lastAction;

    // The Seq that the last change to anything but the members left behind: what a play, pause or seek has to know of.
    private long _steeredSeq;

    /// <param name="startS">Where Start begins, in seconds.</param>
    public PartyRoom(string id, PartyFile file, PartySeat host, double startS, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(host);
        Id = id;
        File = file;
        host = Shown(host);
        _positionS = startS;
        _atMs = nowMs;
        _host = new Member(host, nowMs, leftBehind: false);
        _members.Add(_host);
        Seq = 1;
        _steeredSeq = 1;
        Log(nowMs, $"{host.Name} opened the room", by: host.Id);
    }

    public string Id { get; }

    public PartyFile File { get; private set; }

    public long Seq { get; private set; }

    /// <summary>The id of the newest line in the chat.</summary>
    public long LastMessageId { get; private set; }

    public bool IsEmpty => _members.Count == 0;

    /// <summary>The members, in the order they joined.</summary>
    public IReadOnlyList<PartySeat> Seats => [.. _members.Select(m => m.Seat)];

    public bool IsBlocked(int userId) => _blocked.ContainsKey(userId);

    internal PartyDetails Details(int you, long? activityVersion)
    {
        var hostAccount = IsHost(you) ? _host?.Seat.UserId : null;
        return new PartyDetails(File.DurationS,
            [.. _members.Select(m => new PartyMemberStats(m.Seat.Id, m.PositionS, m.DriftS, m.ReportedAtMs, m.Seat.DeviceName))],
            _activityVersion, activityVersion == _activityVersion ? null : [.. _activity.Reverse()],
            hostAccount is null ? null : [.. _members.Where(m => m.Seat.UserId != hostAccount).Select(m => m.Seat.Id)],
            hostAccount is null ? null : [.. _blocked.Values]);
    }

    /// <param name="you">The caller's member id; -1, or anyone not in the room, reads as -1.</param>
    public PartyState State(int you, long nowMs) => new(
        Id, File.FileId, File.TitleId, File.Title, _control, _started, _playing, _positionS, _atMs, Seq,
        _holdFor?.Seat.Name, _ended,
        [.. _members.Select(m => new PartyMember(m.Seat.Id, m.Seat.Name, m.State, m == _host, Restricted(m)))],
        Find(you) is null ? -1 : you, nowMs,
        LastActionBy: _lastActionBy, LastAction: _lastAction, LastMessageId: LastMessageId);

    /// <summary>The lines of the chat after <paramref name="after"/>, oldest first. It keeps the last <see cref="ChatLimit"/>.</summary>
    public IReadOnlyList<PartyMessage> Messages(long after) => [.. _chat.Where(line => line.Id > after)];

    /// <summary>Puts what a member wrote into the chat, as <see cref="PartyText.Clean"/> leaves it.</summary>
    public PartySaid Say(int seatId, string text, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Find(seatId) is not { } member)
            return new PartySaid(SayOutcome.NotSeated);

        var clean = PartyText.Clean(text);
        if (clean.Length is 0 or > PartyText.LongestMessage)
            return new PartySaid(SayOutcome.BadText);

        // By device and not by member, who could leave and join again to start over.
        if (!_saidMs.TryGetValue(seatId, out var said))
            _saidMs.Add(seatId, said = new Queue<long>(MessagesAtOnce));
        while (said.TryPeek(out var oldest) && Past(oldest, nowMs, MessagesWithin))
            said.Dequeue();
        if (said.Count == MessagesAtOnce)
            return new PartySaid(SayOutcome.TooFast);

        said.Enqueue(nowMs);
        return new PartySaid(SayOutcome.Said, AddLine(nowMs, clean, seatId, member.Seat.Name));
    }

    public PartySummary Summary() =>
        new(Id, File.FileId, File.TitleId, File.Title, _host?.Seat.Name ?? "", _members.Count);

    /// <returns>False for someone already in the room, or a room that has emptied.</returns>
    public bool Join(PartySeat seat, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(seat);
        if (IsEmpty || IsBlocked(seat.UserId) || Find(seat.Id) is not null)
            return false;

        var before = Look();
        seat = Shown(seat);
        _members.Add(new Member(seat, nowMs, leftBehind: _started));
        Log(nowMs, $"{seat.Name} joined", by: seat.Id);
        return Moved(before);
    }

    public bool Leave(int seatId, long nowMs)
    {
        if (Find(seatId) is not { } member)
            return false;

        var before = Look();
        Remove(member, nowMs);
        return Moved(before);
    }

    /// <summary>Applies Play, Pause, Seek, Start or Continue. Next is the host's <see cref="MoveTo"/> and is refused here.</summary>
    public CommandOutcome Command(int seatId, PartyCommand command, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Find(seatId) is not { } member)
            return CommandOutcome.Refused;

        var before = Look();
        var outcome = command.Kind switch
        {
            PartyCommandKind.Start => Start(member, nowMs),
            PartyCommandKind.Continue => Continue(member, nowMs),
            PartyCommandKind.Play or PartyCommandKind.Pause or PartyCommandKind.Seek => Steer(member, command, nowMs),
            _ => CommandOutcome.Refused,
        };
        if (outcome == CommandOutcome.Applied)
        {
            var text = command.Kind switch
            {
                PartyCommandKind.Start => $"{member.Seat.Name} started playback",
                PartyCommandKind.Play => $"{member.Seat.Name} resumed",
                PartyCommandKind.Pause => $"{member.Seat.Name} paused",
                PartyCommandKind.Seek => $"{member.Seat.Name} went to {TimeText(_positionS)}",
                _ => $"{member.Seat.Name} continued without waiting",
            };
            Log(nowMs, text, by: seatId, skip: command.Kind == PartyCommandKind.Seek);
        }

        Moved(before);
        return outcome;
    }

    /// <returns>True when the control changed. Only the host may change it.</returns>
    public bool SetControl(int seatId, PartyControl control, long nowMs = 0)
    {
        if (!IsHost(seatId) || !Enum.IsDefined(control) || _control == control)
            return false;

        var before = Look();
        _control = control;
        Log(nowMs, control == PartyControl.HostOnly ? "Playback controls set to Host only" : "Playback controls set to Anyone");
        return Moved(before);
    }

    /// <summary>Changes a participant account's permissions for the life of this room. Only its host can do so.</summary>
    public bool Moderate(int seatId, int targetId, PartyModeration action, long nowMs)
    {
        if (_host is not { } host || host.Seat.Id != seatId)
            return false;

        if (action == PartyModeration.Unblock)
        {
            foreach (var (userId, blocked) in _blocked)
            {
                if (blocked.Id != targetId)
                    continue;

                _blocked.Remove(userId);
                Log(nowMs, $"{host.Seat.Name} unblocked {blocked.Name}");
                Seq++;
                return true;
            }

            return false;
        }

        if (Find(targetId) is not { Seat: var target } || target.UserId == host.Seat.UserId)
            return false;

        var before = Look();
        switch (action)
        {
            case PartyModeration.RestrictPlayback when _restricted.Add(target.UserId):
                Log(nowMs, $"{host.Seat.Name} restricted playback controls for {target.Name}");
                if (_holdFor?.Seat.UserId == target.UserId)
                    Resume(nowMs, leaveBehind: true);
                break;
            case PartyModeration.AllowPlayback when _restricted.Remove(target.UserId):
                Log(nowMs, $"{host.Seat.Name} restored playback controls for {target.Name}");
                break;
            case PartyModeration.Block:
                _blocked.Add(target.UserId, new PartyBlockedMember(target.Id, target.Name));
                foreach (var member in _members.Where(m => m.Seat.UserId == target.UserId).ToList())
                    Remove(member, nowMs, logDeparture: false);
                Log(nowMs, $"{host.Seat.Name} blocked {target.Name}", by: seatId);
                break;
            default:
                return false;
        }

        return Moved(before);
    }

    /// <returns>True when the state changed, so the others must fetch it again. A report that only moves the member's
    /// position changes nothing.</returns>
    public bool Report(int seatId, PartyStatus status, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (Find(seatId) is not { } member || status.State is not { } state || !Enum.IsDefined(state))
            return false;

        var before = Look();
        member.HeardMs = nowMs;
        member.StallAfter = status.Exact ? PartyRules.ExactStallAfter : PartyRules.StallAfter;
        member.ReportedAtMs = nowMs;
        member.PositionS = status.PositionS is >= 0 and <= ProgressEntry.MaxSeconds ? status.PositionS : null;
        member.DriftS = member.PositionS - Expected(nowMs);
        member.State = state;
        if (state == MemberState.Buffering && member.BufferingSinceMs is null)
            Log(nowMs, $"{member.Seat.Name} started buffering");
        else if (state != MemberState.Buffering && member.BufferingSinceMs is not null)
            Log(nowMs, $"{member.Seat.Name} stopped buffering");
        member.BufferingSinceMs = state == MemberState.Buffering ? member.BufferingSinceMs ?? nowMs : null;
        Judge(member, state, status.PositionS, nowMs);
        if (member == _holdFor)
            EndHoldIfCaughtUp(nowMs);

        if (state == MemberState.Ended && _started && !_ended && !Restricted(member) && NearTheEnd(nowMs))
        {
            Freeze(nowMs);
            _holdFor = null;
            _ended = true;
            Log(nowMs, "Playback finished");
        }

        HoldIfStalled(nowMs);
        return Moved(before);
    }

    /// <summary>Lets members who went silent leave, ends a hold that ran out and starts one for a member who stalled.</summary>
    /// <returns>True when the state changed.</returns>
    public bool Tick(long nowMs)
    {
        var before = Look();
        foreach (var member in _members.Where(m => Past(m.HeardMs, nowMs, PartyRules.SilentAfter)).ToList())
            Remove(member, nowMs, timedOut: true);

        EndHoldIfCaughtUp(nowMs);
        if (_holdFor is not null && Past(_holdSinceMs, nowMs, PartyRules.HoldLimit))
            Resume(nowMs, leaveBehind: true);

        HoldIfStalled(nowMs);
        return Moved(before);
    }

    /// <summary>Moves everyone to another file, paused at its start, to start again once all have loaded it. Host only.</summary>
    public bool MoveTo(int seatId, PartyFile next, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (!IsHost(seatId))
            return false;

        var before = Look();
        File = next;
        _started = false;
        _playing = false;
        _ended = false;
        _holdFor = null;
        _positionS = 0;
        _atMs = nowMs;
        _lastActionBy = _host?.Seat.Name;
        _lastAction = PartyCommandKind.Next;
        foreach (var member in _members)
        {
            member.State = MemberState.Loading;
            member.ReportedAtMs = null;
            member.PositionS = null;
            member.DriftS = null;
            member.BufferingSinceMs = null;
            member.InPlaceSinceMs = null;
            member.LeftBehind = false;
            member.WaitedLately = false;
            member.Steady = false;
            member.SteadyMs = 0;
        }

        Log(nowMs, $"{_lastActionBy} opened the next episode", by: seatId);
        return Moved(before);
    }

    private CommandOutcome Start(Member member, long nowMs)
    {
        if (member != _host || _started)
            return CommandOutcome.Refused;

        Accrue(nowMs);
        _started = true;
        _playing = true;
        _atMs = nowMs;
        _lastActionBy = member.Seat.Name;
        _lastAction = PartyCommandKind.Start;
        return CommandOutcome.Applied;
    }

    private CommandOutcome Continue(Member member, long nowMs)
    {
        if (member != _host || _holdFor is null)
            return CommandOutcome.Refused;

        Resume(nowMs, leaveBehind: true);
        _lastActionBy = member.Seat.Name;
        _lastAction = PartyCommandKind.Continue;
        return CommandOutcome.Applied;
    }

    private CommandOutcome Steer(Member member, PartyCommand command, long nowMs)
    {
        if (!_started || (member != _host && (_control == PartyControl.HostOnly || Restricted(member))))
            return CommandOutcome.Refused;
        if (command.Seq is not { } basedOn || basedOn < _steeredSeq || basedOn > Seq)
            return CommandOutcome.Stale;

        switch (command.Kind)
        {
            case PartyCommandKind.Play:
                if (_holdFor is not null)
                    return CommandOutcome.Refused;
                Freeze(nowMs);
                _playing = true;
                _ended = false;
                _lastActionBy = member.Seat.Name;
                _lastAction = PartyCommandKind.Play;
                return CommandOutcome.Applied;

            case PartyCommandKind.Pause:
                // A pause during a hold ends the hold too, or the hold's end would play against it.
                Freeze(nowMs);
                _holdFor = null;
                _lastActionBy = member.Seat.Name;
                _lastAction = PartyCommandKind.Pause;
                return CommandOutcome.Applied;

            default:
                if (command.PositionS is not { } positionS || !double.IsFinite(positionS) || positionS < 0 || positionS > ProgressEntry.MaxSeconds)
                    return CommandOutcome.Refused;
                _positionS = positionS;
                _atMs = nowMs;
                _ended = false;
                _lastActionBy = member.Seat.Name;
                _lastAction = PartyCommandKind.Seek;

                // Where the room stands moved, so no one is in place there yet.
                foreach (var each in _members)
                    each.InPlaceSinceMs = null;
                return CommandOutcome.Applied;
        }
    }

    private void Remove(Member member, long nowMs, bool logDeparture = true, bool timedOut = false)
    {
        _members.Remove(member);
        if (logDeparture)
            Log(nowMs, timedOut ? $"{member.Seat.Name} stopped responding" : $"{member.Seat.Name} left", by: member.Seat.Id);
        if (member == _host)
        {
            _host = _members.FirstOrDefault();
            if (_host is { } host)
                Log(nowMs, $"{host.Seat.Name} became host", by: host.Seat.Id);
        }
        if (member == _holdFor)
            Resume(nowMs, leaveBehind: false);
    }

    private void HoldIfStalled(long nowMs)
    {
        if (!_playing)
            return;

        // A member the room waited for lately plays on behind instead of holding it again.
        foreach (var member in _members.Where(m => !m.LeftBehind && m.WaitedLately && Stalled(m, nowMs)))
            LeaveBehind(member);

        var stalled = _members.Find(m => !m.LeftBehind && !Restricted(m) && Stalled(m, nowMs));
        if (stalled is null)
            return;

        Freeze(nowMs);
        _holdFor = stalled;
        Log(nowMs, $"Waiting for {stalled.Seat.Name}");
        _holdSinceMs = nowMs;
        stalled.InPlaceSinceMs = null;
    }

    private void EndHoldIfCaughtUp(long nowMs)
    {
        if (_holdFor is not { InPlaceSinceMs: { } since } member || !Past(since, nowMs, member.StallAfter))
            return;

        member.WaitedLately = true;
        member.Steady = false;
        member.SteadyMs = 0;
        Resume(nowMs, leaveBehind: false);
    }

    /// <param name="leaveBehind">True when the room stops waiting without the member catching up: after
    /// <see cref="PartyRules.HoldLimit"/> or the host's Continue.</param>
    private void Resume(long nowMs, bool leaveBehind)
    {
        if (_holdFor is { } waiting)
            Log(nowMs, $"Stopped waiting for {waiting.Seat.Name}");
        // Everyone else stalled as long goes behind too, or the next of them would hold the room again at once.
        if (leaveBehind)
        {
            foreach (var member in _members.Where(m => m == _holdFor || Stalled(m, nowMs)))
                LeaveBehind(member);
        }

        Accrue(nowMs);
        _holdFor = null;
        _playing = true;
        _atMs = nowMs;
    }

    // Pins the expected position to nowMs and stops there. Play starts again from it.
    private void Freeze(long nowMs)
    {
        Accrue(nowMs);
        _positionS = Expected(nowMs);
        _atMs = nowMs;
        _playing = false;
    }

    private double Expected(long nowMs) => _playing ? _positionS + (nowMs - _atMs) / 1000.0 : _positionS;

    /// <summary>
    /// Takes in what a report says of where the member is: whether they are in place where the room is (Loading
    /// doesn't count, as a player still opening the file would stall the moment it starts), and how long they have played
    /// in step since they were last waited for or left behind.
    /// </summary>
    private void Judge(Member member, MemberState state, double? positionS, long nowMs)
    {
        var near = positionS is { } at && Math.Abs(at - Expected(nowMs)) <= PartyRules.DriftLimit.TotalSeconds;
        member.InPlaceSinceMs = state is MemberState.Ready or MemberState.Playing && near ? member.InPlaceSinceMs ?? nowMs : null;

        Accrue(member, nowMs);
        if (state == MemberState.Buffering || (positionS is not null && !near))
        {
            member.Steady = false;
            member.SteadyMs = 0;
        }
        else
        {
            member.Steady = state == MemberState.Playing && near && _playing;
        }

        if (member.SteadyMs >= PartyRules.SteadyAfter.TotalMilliseconds)
        {
            member.LeftBehind = false;
            member.WaitedLately = false;
        }
    }

    // Adds the play in step since each member's last report or the last change of whether the room plays: called before
    // the room starts or stops, so time it doesn't play isn't counted.
    private void Accrue(long nowMs)
    {
        foreach (var member in _members)
            Accrue(member, nowMs);
    }

    private void Accrue(Member member, long nowMs)
    {
        if (member.Steady && _playing)
            member.SteadyMs += Math.Max(0, nowMs - member.SteadyAtMs);
        member.SteadyAtMs = nowMs;
    }

    private static void LeaveBehind(Member member)
    {
        member.LeftBehind = true;
        member.Steady = false;
        member.SteadyMs = 0;
    }

    private bool NearTheEnd(long nowMs) =>
        File.DurationS is not { } durationS || durationS <= 0 || durationS - Expected(nowMs) <= PartyRules.EndMargin.TotalSeconds;

    private static bool Stalled(Member member, long nowMs) =>
        member.BufferingSinceMs is { } since && Past(since, nowMs, member.StallAfter);

    internal bool IsHost(int seatId) => _host?.Seat.Id == seatId;

    private bool Restricted(Member member) => member != _host && _restricted.Contains(member.Seat.UserId);

    /// <param name="by">Whose doing it is. What people do goes into the chat too, and how their players fare doesn't.</param>
    private void Log(long nowMs, string text, int? by = null, bool skip = false)
    {
        if (_activity.Count == ActivityLimit)
            _activity.Dequeue();
        _activity.Enqueue(new PartyActivity(nowMs, text));
        _activityVersion++;
        if (by is not { } seatId)
            return;

        long? replaces = null;
        if (skip && _lastSkip is { } last && (last.MessageId, last.SeatId) == (LastMessageId, seatId) && !Past(last.AtMs, nowMs, SkipsAreOne))
        {
            replaces = last.MessageId;
            _chat.RemoveAt(_chat.Count - 1);
        }

        AddLine(nowMs, text, seatId, name: null, replaces);
        if (skip)
            _lastSkip = (LastMessageId, seatId, nowMs);
    }

    /// <param name="name">The writer's, or null for an event.</param>
    private PartyMessage AddLine(long nowMs, string text, int from, string? name, long? replaces = null)
    {
        var line = new PartyMessage(++LastMessageId, nowMs, text, from, name, replaces);
        if (_chat.Count == ChatLimit)
            _chat.RemoveAt(0);
        _chat.Add(line);
        return line;
    }

    // Everything a room says of its members carries the name in this form.
    private static PartySeat Shown(PartySeat seat) => seat with
    {
        Name = PlainName.Strip(seat.Name) is { Length: > 0 } name ? name : "Guest",
        DeviceName = seat.DeviceName is { } device ? PlainName.Strip(device) : null,
    };

    private static string TimeText(double positionS)
    {
        var at = TimeSpan.FromSeconds(positionS);
        return at.TotalHours < 1
            ? at.ToString(@"m\:ss", CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{(int)at.TotalHours}:{at:mm\\:ss}");
    }

    private Member? Find(int seatId) => _members.Find(m => m.Seat.Id == seatId);

    private static bool Past(long sinceMs, long nowMs, TimeSpan span) => nowMs - sinceMs >= span.TotalMilliseconds;

    // The state as anyone sees it, to tell whether a call changed it. A line in the chat doesn't.
    private PartyState Look() => State(-1, 0) with { LastMessageId = 0 };

    private bool Moved(PartyState before)
    {
        var after = Look();
        var steered = after != before with { Members = after.Members };
        if (!steered && after.Members.SequenceEqual(before.Members))
            return false;

        Seq++;
        if (steered)
            _steeredSeq = Seq;
        return true;
    }

    private sealed class Member(PartySeat seat, long nowMs, bool leftBehind)
    {
        public PartySeat Seat { get; } = seat;

        public MemberState State { get; set; } = MemberState.Loading;

        /// <summary>When the member last sent a status, or joined.</summary>
        public long HeardMs { get; set; } = nowMs;

        /// <summary>How long this member's buffering, or being in place again, lasts before it counts.</summary>
        public TimeSpan StallAfter { get; set; } = PartyRules.StallAfter;

        public long? ReportedAtMs { get; set; }

        public double? PositionS { get; set; }

        public double? DriftS { get; set; }

        /// <summary>When the run of buffering reports began, or null while the last report said something else.</summary>
        public long? BufferingSinceMs { get; set; }

        public bool LeftBehind { get; set; } = leftBehind;

        /// <summary>A hold for the member ended by their catching up, and they haven't played steadily since.</summary>
        public bool WaitedLately { get; set; }

        /// <summary>Since when the member's reports have put them ready or playing where the room is, or null.</summary>
        public long? InPlaceSinceMs { get; set; }

        /// <summary>The last report had the member playing in step with the playing room.</summary>
        public bool Steady { get; set; }

        /// <summary>How long the member has played in step, in milliseconds, counted up to <see cref="SteadyAtMs"/>.</summary>
        public long SteadyMs { get; set; }

        public long SteadyAtMs { get; set; } = nowMs;
    }
}
