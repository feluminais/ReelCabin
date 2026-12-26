using System.Globalization;
using ReelCabin.Core.Party;

namespace ReelCabin.Core.Remote;

/// <summary>
/// The watch-together rooms of the server a viewer is signed in to. A room that isn't there, or whose file this account
/// can't reach, answers 404, which reads as null. Anything else fails as <see cref="ApiClient"/> fails.
/// </summary>
public sealed class RemotePartyService : IPartyService, IDisposable
{
    private const string PartyChangedEvent = "party-changed";
    private const string PartyChatEvent = "party-chat";

    private readonly ApiClient _api;
    private readonly ConnectionMonitor _monitor;

    /// <param name="api">The client to ask through.</param>
    /// <param name="monitor">Holds the one events connection, so this listens to it and opens none.</param>
    public RemotePartyService(ApiClient api, ConnectionMonitor monitor)
    {
        _api = api;
        _monitor = monitor;
        monitor.EventReceived += OnEvent;
        monitor.Changed += OnConnectionChanged;
    }

    /// <summary>Raised on the monitor's thread.</summary>
    public event Action? Changed;

    /// <inheritdoc cref="Changed"/>
    public event Action<PartyState>? StatePushed;

    /// <inheritdoc cref="Changed"/>
    public event Action<PartyLines>? LinesPushed;

    /// <summary>A viewer can't turn the server's sharing on or off. One that is off can't be reached.</summary>
    public bool Available => true;

    public async Task<IReadOnlyList<PartySummary>> ListAsync(CancellationToken ct) =>
        await _api.GetAsync<List<PartySummary>>("parties", ct);

    public Task<PartyState?> CreateAsync(int fileId, CancellationToken ct) =>
        OrNull(_api.SendAsync<PartyState>(HttpMethod.Post, "parties", new CreatePartyRequest(fileId), ct));

    public Task<PartyState?> GetAsync(string id, CancellationToken ct) => OrNull(_api.GetAsync<PartyState>(Route(id), ct));

    public Task<PartyDetails?> GetDetailsAsync(string id, long? activityVersion, CancellationToken ct)
    {
        var route = Route(id, "details");
        if (activityVersion is { } version)
            route += "?activityVersion=" + version.ToString(CultureInfo.InvariantCulture);
        return OrNull(_api.GetAsync<PartyDetails>(route, ct));
    }

    public Task<PartyState?> JoinAsync(string id, CancellationToken ct) =>
        OrNull(_api.SendAsync<PartyState>(HttpMethod.Post, Route(id, "join"), null, ct));

    public Task LeaveAsync(string id, CancellationToken ct) => _api.SendAsync(HttpMethod.Post, Route(id, "leave"), null, ct);

    public Task<PartyState?> CommandAsync(string id, PartyCommand command, CancellationToken ct) =>
        OrNull(_api.SendAsync<PartyState>(HttpMethod.Post, Route(id, "command"), command, ct));

    public Task<PartyState?> SetControlAsync(string id, PartyControl control, CancellationToken ct) =>
        OrNull(_api.SendAsync<PartyState>(HttpMethod.Put, Route(id, "control"), new PartyControlRequest(control), ct));

    public Task<PartyState?> ReportAsync(string id, PartyStatus status, CancellationToken ct) =>
        OrNull(_api.SendAsync<PartyState>(HttpMethod.Put, Route(id, "status"), status, ct));

    public Task<PartyState?> ModerateAsync(string id, int targetId, PartyModeration action, CancellationToken ct) =>
        OrNull(_api.SendAsync<PartyState>(HttpMethod.Put, $"{Route(id, "members")}/{targetId}", new PartyModerationRequest(action), ct));

    public async Task<PartySaid> SayAsync(string id, string text, CancellationToken ct)
    {
        try
        {
            var message = await _api.SendAsync<PartyMessage>(HttpMethod.Post, Route(id, "messages"), new PartyMessageRequest(text), ct);
            return new PartySaid(SayOutcome.Said, message);
        }
        catch (ApiException e) when (e.Code is ApiErrorCode.NotFound or ApiErrorCode.BadRequest or ApiErrorCode.Busy)
        {
            return new PartySaid(e.Code switch
            {
                ApiErrorCode.NotFound => SayOutcome.NotSeated,
                ApiErrorCode.BadRequest => SayOutcome.BadText,
                _ => SayOutcome.TooFast,
            });
        }
    }

    public async Task<IReadOnlyList<PartyMessage>?> GetMessagesAsync(string id, long after, CancellationToken ct) =>
        await OrNull(_api.GetAsync<List<PartyMessage>>(
            Route(id, "messages") + "?after=" + after.ToString(CultureInfo.InvariantCulture), ct));

    public void Dispose()
    {
        _monitor.EventReceived -= OnEvent;
        _monitor.Changed -= OnConnectionChanged;
    }

    private static string Route(string id, string? action = null) =>
        action is null ? $"parties/{Uri.EscapeDataString(id)}" : $"parties/{Uri.EscapeDataString(id)}/{action}";

    private static async Task<T?> OrNull<T>(Task<T> call) where T : class
    {
        try
        {
            return await call;
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            return null;
        }
    }

    // A device in the room gets its new state along. Without one, or with one this version can't read, it asks.
    private void OnEvent(ServerEvent happened)
    {
        if (happened.Name == PartyChatEvent && happened.Read<PartyLines>() is { Id: not null, Messages: not null } lines)
            LinesPushed?.Invoke(lines);
        if (happened.Name != PartyChangedEvent) return;

        if (happened.Read<PartyState>() is { Members: not null } state) StatePushed?.Invoke(state);
        else Changed?.Invoke();
    }

    // Whatever changed while the link was down went unheard, so coming back is a change too.
    private void OnConnectionChanged()
    {
        if (_monitor.State == ConnectionState.Connected) Changed?.Invoke();
    }
}
