using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Tests.Support;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// One room and the sessions in it, each with a player inside the app. The room tells every seat its new state after each
/// change, as the server does. The clock moves only when a test moves it.
/// </summary>
internal sealed class PartyTable : IAsyncDisposable
{
    public const int FileId = 10;
    public const double FilmS = 6000;

    private readonly Lock _gate = new();
    private readonly List<PartyPlace> _places = [];

    public SteppedClock Clock { get; } = new();

    public PartyRoom? Room { get; private set; }

    public long NowMs => Clock.GetUtcNow().ToUnixTimeMilliseconds();

    private CancellationToken Ct { get; } = TestContext.Current.CancellationToken;

    /// <summary>A room the first person hosts, joined by the others and started. Every player has been looked at once.</summary>
    public async Task<PartyPlace[]> StartedAsync(params string[] names)
    {
        var places = names.Select((name, i) => new PartyPlace(this, i + 1, name)).ToArray();
        _places.AddRange(places);
        Assert.Null(await places[0].Session.StartAsync(FileId, Ct));
        foreach (var guest in places.Skip(1))
            Assert.Null(await guest.Session.JoinAsync(Room!.Id, Ct));
        await places[0].Session.SendAsync(PartyCommandKind.Start);
        await SettleAsync();
        Clock.Advance(PartyRules.TickEvery);
        await SettleAsync();
        foreach (var place in places)
        {
            Assert.True(place.Player.Now!.Value.Playing);
            place.Player.Forget();
            place.Commands.Clear();
        }

        return places;
    }

    /// <summary>Waits for what was pressed to be answered and for every session to have followed the room.</summary>
    public async Task SettleAsync()
    {
        // Following the room can change it, which wakes the others once more.
        for (var i = 0; i < 3; i++)
        {
            foreach (var place in _places)
            {
                await place.Session.WhenWokenAsync();
                await place.Session.WhenIdleAsync();
            }
        }
    }

    /// <summary>Lets time go by, a tick at a time, with every session following.</summary>
    public async Task PassAsync(TimeSpan time)
    {
        for (var gone = TimeSpan.Zero; gone < time; gone += PartyRules.TickEvery)
        {
            Clock.Advance(PartyRules.TickEvery);
            await SettleAsync();
        }
    }

    /// <summary>Changes the room, answers with it as <paramref name="seat"/> sees it, and tells everyone in it.</summary>
    public PartyState? Change(int seat, Action<PartyRoom> change)
    {
        PartyState? reply;
        List<(PartyPlace Place, PartyState? State, PartyLines Lines)> news = [];
        lock (_gate)
        {
            if (Room is not { } room) return null;
            var before = room.Seq;
            var lastMessageId = room.LastMessageId;
            change(room);
            reply = room.State(seat, NowMs);
            news = [.. _places.Where(p => room.Seats.Any(s => s.Id == p.Id)).Select(p =>
                (p, room.Seq != before ? room.State(p.Id, NowMs) : null, new PartyLines(room.Id, room.Messages(lastMessageId))))];
        }

        foreach (var (place, state, lines) in news) place.Tell(state, lines);
        return reply.You < 0 ? null : reply;
    }

    public void Open(PartySeat host)
    {
        lock (_gate) Room = new PartyRoom("r1", new PartyFile(FileId, 20, "The Film", FilmS), host, 0, NowMs);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var place in _places) await place.Session.DisposeAsync();
    }
}

/// <summary>One person at a <see cref="PartyTable"/>: their line to the room, their session and their player.</summary>
internal sealed class PartyPlace : IPartyService, IPlaybackService
{
    private readonly PartyTable _table;
    private readonly PartySeat _seat;

    public PartyPlace(PartyTable table, int id, string name)
    {
        _table = table;
        _seat = new PartySeat(id, id, name);
        Session = new PartySession(this, this, table.Clock);
    }

    public event Action? Changed { add { } remove { } }

    public event Action<PartyState>? StatePushed;

    public event Action<PartyLines>? LinesPushed;

    public int Id => _seat.Id;

    public PartySession Session { get; }

    public FakeOwnedPlayer Player { get; private set; } = null!;

    public List<PartyCommand> Commands { get; } = [];

    public List<PartyStatus> Reports { get; } = [];

    /// <summary>What a command waits for on its way to the room.</summary>
    public Task Way { get; set; } = Task.CompletedTask;

    public bool Unreachable { get; set; }

    /// <summary>New lines in the chat don't arrive.</summary>
    public bool Deaf { get; set; }

    public bool Available => true;

    public void Tell(PartyState? state, PartyLines lines)
    {
        if (Unreachable) return;
        if (!Deaf && lines.Messages.Count > 0) LinesPushed?.Invoke(lines);
        if (state is not null) StatePushed?.Invoke(state);
    }

    public Task<PartyState?> CreateAsync(int fileId, CancellationToken ct)
    {
        _table.Open(_seat);
        return ActAsync(_ => { });
    }

    public Task<PartyState?> JoinAsync(string id, CancellationToken ct) => ActAsync(room => room.Join(_seat, _table.NowMs));

    public Task<PartyState?> GetAsync(string id, CancellationToken ct) => ActAsync(_ => { });

    public Task LeaveAsync(string id, CancellationToken ct) => ActAsync(room => room.Leave(Id, _table.NowMs));

    public async Task<PartyState?> CommandAsync(string id, PartyCommand command, CancellationToken ct)
    {
        Commands.Add(command);
        await Way.WaitAsync(ct);
        return await ActAsync(room => room.Command(Id, command, _table.NowMs));
    }

    public Task<PartyState?> SetControlAsync(string id, PartyControl control, CancellationToken ct) =>
        ActAsync(room => room.SetControl(Id, control, _table.NowMs));

    public Task<PartyState?> ReportAsync(string id, PartyStatus status, CancellationToken ct)
    {
        Reports.Add(status);
        return ActAsync(room => room.Report(Id, status, _table.NowMs));
    }

    public async Task<PartySaid> SayAsync(string id, string text, CancellationToken ct)
    {
        var said = new PartySaid(SayOutcome.NotSeated);
        await ActAsync(room => said = room.Say(Id, text, _table.NowMs));
        return said;
    }

    public async Task<IReadOnlyList<PartyMessage>?> GetMessagesAsync(string id, long after, CancellationToken ct)
    {
        IReadOnlyList<PartyMessage>? lines = null;
        return await ActAsync(room => lines = room.Messages(after)) is null ? null : lines;
    }

    public Task<IReadOnlyList<PartySummary>> ListAsync(CancellationToken ct) => throw new NotSupportedException();

    public Task<PartyDetails?> GetDetailsAsync(string id, long? activityVersion, CancellationToken ct) => throw new NotSupportedException();

    public Task<PartyState?> ModerateAsync(string id, int targetId, PartyModeration action, CancellationToken ct) =>
        throw new NotSupportedException();

    private Task<PartyState?> ActAsync(Action<PartyRoom> act) =>
        Unreachable ? Task.FromException<PartyState?>(new ServerUnreachableException()) : Task.FromResult(_table.Change(Id, act));

    public event Action<int, string>? AskFinished { add { } remove { } }

    public event Action? ProgressChanged { add { } remove { } }

    public event Action<int?>? NowPlayingChanged;

    public string? CurrentPlayer => "Built in";

    public bool CanControlChosenPlayer => true;

    public Task<IControllablePlayer?> PlayControlledAsync(int fileId, TimeSpan startAt, bool paused, CancellationToken ct)
    {
        NowPlayingChanged?.Invoke(fileId);
        Player = new FakeOwnedPlayer(_table.Clock, startAt, !paused);
        return Task.FromResult<IControllablePlayer?>(Player);
    }

    public Task PlayAsync(int fileId, bool fromStart, CancellationToken ct, string? playerId = null, PlaybackTracks? tracks = null) =>
        throw new NotSupportedException();

    public Task PreviewAsync(int fileId, CancellationToken ct) => throw new NotSupportedException();

    public Task WaitUntilOpenAsync(CancellationToken ct) => throw new NotSupportedException();

    public void AnswerFinished(int fileId, bool finished) => throw new NotSupportedException();

    public Task SavePositionAsync(CancellationToken ct) => Task.CompletedTask;

    public Task StopAsync(bool closePlayer, CancellationToken ct) => Task.CompletedTask;
}
