using System.Diagnostics;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Party;

/// <summary>
/// The rooms of this PC's own sharing server, reached in-process. The PC sits in seat 0 as the owner: device ids come
/// from an AUTOINCREMENT column that starts at 1, so no device ever takes that seat.
/// </summary>
/// <param name="hub">The sharing server's rooms.</param>
/// <param name="sharingOn">Whether sharing is on now.</param>
/// <param name="ownerName">The name the others see, read at each call.</param>
public sealed class LocalPartyService : IPartyService, IDisposable
{
    public const int OwnerSeatId = 0;

    private readonly PartyHub _hub;
    private readonly Func<bool> _sharingOn;
    private readonly Func<string> _ownerName;

    public LocalPartyService(PartyHub hub, Func<bool> sharingOn, Func<string> ownerName)
    {
        _hub = hub;
        _sharingOn = sharingOn;
        _ownerName = ownerName;
        hub.Changed += OnHubChanged;
    }

    public event Action? Changed;

    public event Action<PartyState>? StatePushed;

    public event Action<PartyLines>? LinesPushed;

    public bool Available => _sharingOn();

    public Task<IReadOnlyList<PartySummary>> ListAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.List(Viewer.Owner));
    }

    public Task<PartyState?> CreateAsync(int fileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Create(Owner(), fileId));
    }

    public Task<PartyState?> GetAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Get(Owner(), id));
    }

    public Task<PartyState?> JoinAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Join(Owner(), id));
    }

    public Task<PartyDetails?> GetDetailsAsync(string id, long? activityVersion, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.GetDetails(Owner(), id, activityVersion));
    }

    public Task LeaveAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _hub.Leave(OwnerSeatId, id);
        return Task.CompletedTask;
    }

    public Task<PartyState?> CommandAsync(string id, PartyCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Command(Owner(), id, command));
    }

    public Task<PartyState?> SetControlAsync(string id, PartyControl control, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.SetControl(Owner(), id, control));
    }

    public Task<PartyState?> ReportAsync(string id, PartyStatus status, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Report(Owner(), id, status));
    }

    public Task<PartyState?> ModerateAsync(string id, int targetId, PartyModeration action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Moderate(Owner(), id, targetId, action));
    }

    public Task<PartySaid> SayAsync(string id, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Say(Owner(), id, text));
    }

    public Task<IReadOnlyList<PartyMessage>?> GetMessagesAsync(string id, long after, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_hub.Messages(Owner(), id, after));
    }

    public void Dispose() => _hub.Changed -= OnHubChanged;

    private PartyGuest Owner() => new(new PartySeat(OwnerSeatId, LibraryDatabase.OwnerId, _ownerName()), Viewer.Owner);

    // The hub raises this on its timer thread or a request's, neither of which may wait for, or fail with, a listener.
    private void OnHubChanged(PartyNews news) => _ = Task.Run(() =>
    {
        try
        {
            if (news.Lines.TryGetValue(OwnerSeatId, out var lines))
                LinesPushed?.Invoke(lines);
            if (news.States.TryGetValue(OwnerSeatId, out var state))
                StatePushed?.Invoke(state);
            else if (news.Moved)
                Changed?.Invoke();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A party listener failed: {e}");
        }
    });
}
