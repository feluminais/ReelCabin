using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>
/// An <see cref="IPartyService"/> whose room is whatever <see cref="Room"/> says. Every call about a room answers it, and
/// <see cref="Calls"/> records what was asked: "create 10", "join r1", "get r1", "leave r1", "command Start",
/// "control HostOnly", "status".
/// </summary>
internal sealed class FakeParties : IPartyService
{
    private readonly List<string> _calls = [];
    private volatile PartyState? _room;

    public event Action? Changed;

    public event Action<PartyState>? StatePushed { add { } remove { } }

    public event Action<PartyLines>? LinesPushed;

    public bool Available { get; set; } = true;

    /// <summary>Every call about a room fails as a server that can't be reached does.</summary>
    public bool Unreachable { get; set; }

    /// <summary>What every call about a room answers. Null for a room that is gone.</summary>
    public PartyState? Room
    {
        get => _room;
        set => _room = value;
    }

    /// <summary>What <see cref="ListAsync"/> answers.</summary>
    public List<PartySummary> Rooms { get; } = [];

    /// <summary>When set, <see cref="ListAsync"/> throws it.</summary>
    public Exception? ListFailure { get; set; }

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_calls) return _calls.ToList();
        }
    }

    /// <summary>Raised on a thread of its own, as the real services raise it on a timer, request or network thread.</summary>
    public Task RaiseChangedAsync() => Task.Run(() => Changed?.Invoke());

    /// <summary>Moves the room on, one <see cref="PartyState.Seq"/> later, and says so.</summary>
    public Task ChangeAsync(Func<PartyState, PartyState> change)
    {
        var room = Room ?? throw new InvalidOperationException("There is no room to change.");
        Room = change(room) with { Seq = room.Seq + 1 };
        return RaiseChangedAsync();
    }

    public Task<IReadOnlyList<PartySummary>> ListAsync(CancellationToken ct)
    {
        Record("list");
        if (ListFailure is { } failure) return Task.FromException<IReadOnlyList<PartySummary>>(failure);

        lock (Rooms) return Task.FromResult<IReadOnlyList<PartySummary>>(Rooms.ToList());
    }

    public Task<PartyState?> CreateAsync(int fileId, CancellationToken ct) => Answer($"create {fileId}");

    public Task<PartyState?> GetAsync(string id, CancellationToken ct) => Answer($"get {id}");

    public Task<PartyState?> JoinAsync(string id, CancellationToken ct) => Answer($"join {id}");

    public Task LeaveAsync(string id, CancellationToken ct)
    {
        Record($"leave {id}");
        return Task.CompletedTask;
    }

    public Task<PartyState?> CommandAsync(string id, PartyCommand command, CancellationToken ct) => Answer($"command {command.Kind}");

    public Task<PartyState?> SetControlAsync(string id, PartyControl control, CancellationToken ct) => Answer($"control {control}");

    public Task<PartyState?> ModerateAsync(string id, int targetId, PartyModeration action, CancellationToken ct) =>
        Answer($"moderate {targetId} {action}");

    public PartyDetails? Details { get; set; }

    public Task<PartyDetails?> GetDetailsAsync(string id, long? activityVersion, CancellationToken ct) =>
        Task.FromResult(Details);

    public Task<PartyState?> ReportAsync(string id, PartyStatus status, CancellationToken ct) => Answer("status");

    /// <summary>The room's chat, which <see cref="WriteAsync"/> adds to.</summary>
    public List<PartyMessage> Lines { get; } = [];

    /// <summary>What <see cref="SayAsync"/> answers instead of putting the text into the chat.</summary>
    public SayOutcome? Refusal { get; set; }

    /// <summary>A new line in the room's chat, told of as <see cref="RaiseChangedAsync"/> does.</summary>
    public Task WriteAsync(string text, int? from = null, string? name = null, long? replaces = null)
    {
        var line = Add(text, from, name, replaces);
        return Task.Run(() => LinesPushed?.Invoke(new PartyLines(Room!.Id, [line])));
    }

    public Task<PartySaid> SayAsync(string id, string text, CancellationToken ct)
    {
        Record($"say {text}");
        if (Unreachable) return Task.FromException<PartySaid>(new ServerUnreachableException());
        return Task.FromResult(Refusal is { } refusal ? new PartySaid(refusal) : new PartySaid(SayOutcome.Said, Add(text, Room!.You, "Me")));
    }

    public Task<IReadOnlyList<PartyMessage>?> GetMessagesAsync(string id, long after, CancellationToken ct)
    {
        lock (Lines) return Task.FromResult<IReadOnlyList<PartyMessage>?>(Lines.Where(line => line.Id > after).ToList());
    }

    private PartyMessage Add(string text, int? from, string? name, long? replaces = null)
    {
        lock (Lines)
        {
            var line = new PartyMessage(Lines.Count == 0 ? 1 : Lines[^1].Id + 1, 1_800_000_000_000, text, from, name, replaces);
            Lines.Add(line);
            Room = Room! with { LastMessageId = line.Id };
            return line;
        }
    }

    private Task<PartyState?> Answer(string call)
    {
        Record(call);
        return Unreachable ? Task.FromException<PartyState?>(new ServerUnreachableException()) : Task.FromResult(Room);
    }

    private void Record(string call)
    {
        lock (_calls) _calls.Add(call);
    }
}

/// <summary>A player the session can drive, which does nothing and never says where it is.</summary>
internal sealed class FakeControlledPlayer : IControllablePlayer
{
    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public void Raise(PlaybackEvent e) => Event?.Invoke(e);

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => Task.CompletedTask;

    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct) => Task.CompletedTask;

    public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult<TimeSpan?>(null);

    public Task PlayAsync(CancellationToken ct) => Task.CompletedTask;

    public Task PauseAsync(CancellationToken ct) => Task.CompletedTask;

    public Task SeekAsync(TimeSpan at, CancellationToken ct) => Task.CompletedTask;

    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct) => Task.FromResult<PlayerSnapshot?>(null);

    public void Detach()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// A real <see cref="PartySession"/> over <see cref="FakeParties"/> and a player that opens, with the bar on top. The
/// session's clock stands still, so it never ticks: what it knows of the room comes from entering and from Changed.
/// </summary>
internal sealed class PartyWorld
{
    public const int Me = 0;

    public PartyWorld(ActivityHub hub, FakePlayback? playback = null)
    {
        Playback = playback ?? new FakePlayback();
        Playback.ControlledPlayer ??= new FakeControlledPlayer();
        Session = new PartySession(Parties, Playback, Clock);
        Bar = new PartyBarViewModel(Session, Parties, hub);
    }

    public FakeParties Parties { get; } = new();

    public FakePlayback Playback { get; }

    public ManualClock Clock { get; } = new();

    public PartySession Session { get; }

    public PartyBarViewModel Bar { get; }

    /// <summary>A room on file 10 of title 1, "Dune", before Start: this device and Anna, with this device as host or guest.</summary>
    public static PartyState Room(bool host = true, string title = "Dune", int titleId = 1) => new(
        "r1", 10, titleId, title, PartyControl.Anyone, Started: false, Playing: false, PositionS: 0, AtMs: 0, Seq: 1,
        WaitingFor: null, Ended: false,
        [new PartyMember(Me, "Owner", MemberState.Ready, host), new PartyMember(5, "Anna", MemberState.Loading, !host)],
        Me, NowMs: 0);
}
