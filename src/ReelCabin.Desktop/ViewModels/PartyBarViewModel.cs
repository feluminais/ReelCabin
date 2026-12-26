using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;

namespace ReelCabin.Desktop.ViewModels;

public sealed partial class PartyPerson(int id, string name, Func<int, PartyModeration, Task> moderate) : ObservableObject
{
    public int Id { get; } = id;
    public string Name { get; } = name;

    [ObservableProperty]
    public partial string? Role { get; set; }

    [ObservableProperty]
    public partial string StateText { get; set; } = "";

    /// <summary>Their player waits for data, which the room waits for too.</summary>
    [ObservableProperty]
    public partial bool IsBuffering { get; set; }

    [ObservableProperty]
    public partial string Stats { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackAction))]
    public partial bool PlaybackRestricted { get; set; }

    public string PlaybackAction => PlaybackRestricted ? "Restore playback controls" : "Restrict playback controls";

    [ObservableProperty]
    public partial bool CanModerate { get; set; }

    [RelayCommand]
    private Task TogglePlaybackAsync() =>
        moderate(Id, PlaybackRestricted ? PartyModeration.AllowPlayback : PartyModeration.RestrictPlayback);

    [RelayCommand]
    private Task BlockAsync() => moderate(Id, PartyModeration.Block);
}

public sealed partial class PartyBlockedRow(int id, string name, Func<int, PartyModeration, Task> moderate)
    : ObservableObject
{
    public string Name { get; } = name;

    [RelayCommand]
    private Task UnblockAsync() => moderate(id, PartyModeration.Unblock);
}

public sealed record PartyActivityRow(string Time, string Text);

/// <summary>A watch-together room that this device can join: "Anna is watching Dune", with Join.</summary>
public sealed partial class PartyRow(string id, Func<string, Task> join) : ObservableObject
{
    public string Id { get; } = id;

    [ObservableProperty]
    public partial string Text { get; internal set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeopleText), nameof(ShowPeopleText))]
    public partial int People { get; internal set; } = 1;

    public string PeopleText => string.Create(CultureInfo.InvariantCulture, $"{People} in room");

    public bool ShowPeopleText => People > 1;

    [RelayCommand]
    private Task JoinAsync() => join(Id);
}

/// <summary>
/// The Watch together window and its shortcut in the library. The session raises Changed on timer, request and
/// network threads. The view model takes what the session says on the UI thread.
/// </summary>
public sealed partial class PartyBarViewModel : ObservableObject, IDisposable
{
    public const string AnyoneText = "Anyone";
    public const string HostOnlyText = "Host only";
    public const string OutOfSyncText = "Out of sync. Reconnecting.";

    private readonly PartySession _session;
    private readonly ActivityHub _hub;
    private int _applyQueued;
    private int _entering;
    private bool _disposed;
    private PartyControl _control;
    private bool _playing;
    private PartyDetails? _details;
    private int? _fileId;
    private (int Id, string Name)[] _blocked = [];
    private IReadOnlyList<PartySummary> _rooms = [];
    private int _roomsQueued;
    private int _roomsLoad;

    public PartyBarViewModel(PartySession session, IPartyService service, ActivityHub hub)
    {
        _session = session;
        Service = service;
        _hub = hub;
        session.Changed += OnSessionChanged;
        session.Blocked += OnBlocked;
        service.Changed += OnRoomsChanged;
    }

    public event Action? OpenWindowRequested;

    /// <summary>The rooms this device can see and join.</summary>
    public IPartyService Service { get; }

    /// <summary>The rooms this device can join, one row each. The room it is in has none.</summary>
    public BulkObservableCollection<PartyRow> Rooms { get; } = [];

    public bool HasRooms => Rooms.Count > 0;

    [ObservableProperty]
    public partial bool RoomsFailed { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WatchingLabel))]
    public partial int WatchingCount { get; private set; }

    public string WatchingLabel => string.Create(CultureInfo.InvariantCulture, $"{WatchingCount} watching");

    public bool ShowWatchingTag => HasRooms;

    internal event Action? RoomsChanging;

    /// <summary>Refreshes the joinable rooms list from the service.</summary>
    public void RefreshRooms() => QueueRooms();

    [RelayCommand]
    private void RetryRooms() => QueueRooms();

    /// <summary>This device is in a room.</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    /// <summary>The room this device is in. Null outside one.</summary>
    [ObservableProperty]
    public partial string? RoomId { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    /// <summary>Everyone in the room, in the order they joined.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PartyPerson> People { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivity))]
    public partial IReadOnlyList<PartyActivityRow> Activity { get; private set; } = [];

    public bool HasActivity => Activity.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBlockedMembers))]
    public partial IReadOnlyList<PartyBlockedRow> BlockedMembers { get; private set; } = [];

    public bool HasBlockedMembers => BlockedMembers.Count > 0;

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "Start or join a room from the library.";

    [ObservableProperty]
    public partial string PlaybackState { get; private set; } = "";

    [ObservableProperty]
    public partial string PlaybackTime { get; private set; } = "";

    [ObservableProperty]
    public partial string ConnectionText { get; private set; } = "";

    [ObservableProperty]
    public partial double ProgressPercent { get; private set; }

    [ObservableProperty]
    public partial bool HasDuration { get; private set; }

    [ObservableProperty]
    public partial bool ShowPlaybackToggle { get; private set; }

    [ObservableProperty]
    public partial string PlaybackToggleText { get; private set; } = "Resume";

    /// <summary>"Out of sync. Reconnecting.", "Waiting for Anna", or the session's notice. Null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? StatusText { get; private set; }

    public bool HasStatus => StatusText is not null;

    /// <summary>Who may play, pause and seek: "Anyone" or "Host only".</summary>
    [ObservableProperty]
    public partial string ControlText { get; private set; } = AnyoneText;

    public string ControlLabel => $"Playback controls: {ControlText}";

    partial void OnControlTextChanged(string value) => OnPropertyChanged(nameof(ControlLabel));

    /// <summary>This device is the host, so the control is a button that switches it. A guest sees it as a label.</summary>
    [ObservableProperty]
    public partial bool CanChangeControl { get; private set; }

    /// <summary>The host, before the room has started.</summary>
    [ObservableProperty]
    public partial bool ShowStart { get; private set; }

    /// <summary>The host, while everyone waits for someone.</summary>
    [ObservableProperty]
    public partial bool ShowContinue { get; private set; }

    /// <summary>The host, at the end of a file that has a following episode to move to.</summary>
    [ObservableProperty]
    public partial bool ShowNextEpisode { get; private set; }

    /// <summary>The server can't be reached: the room's buttons wait until it answers again.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(ContinueCommand), nameof(NextEpisodeCommand),
        nameof(ToggleControlCommand), nameof(TogglePlaybackCommand))]
    public partial bool IsOutOfSync { get; private set; }

    private bool InStep => !IsOutOfSync;

    [RelayCommand]
    private void OpenWindow() => OpenWindowRequested?.Invoke();

    /// <summary>What the bar says, from the most pressing down: the link to the server, a hold, then the session's notice.</summary>
    public static string? StatusOf(PartyState state, string? notice, bool outOfSync) =>
        outOfSync ? OutOfSyncText
        : state.WaitingFor is { } name ? $"Waiting for {name}"
        : notice;

    /// <summary>
    /// Opens a room on the file with this device as host. Call on the UI thread. A reason it couldn't is logged as a
    /// warning. A start while another start or join is on its way is ignored.
    /// </summary>
    public Task StartRoomAsync(int fileId) => EnterAsync(() => _session.StartAsync(fileId, CancellationToken.None));

    /// <summary>Seats this device in the room, leaving any other. Call on the UI thread. It logs like <see cref="StartRoomAsync"/>.</summary>
    public Task JoinRoomAsync(string id) => EnterAsync(() => _session.JoinAsync(id, CancellationToken.None));

    /// <summary>An empty list while sharing is off, or null if the refresh failed.</summary>
    public async Task<IReadOnlyList<PartySummary>?> ListRoomsAsync()
    {
        try
        {
            return Service.Available ? await Service.ListAsync(CancellationToken.None) : [];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceInformation($"The party list couldn't load: {e.Message}");
            return null;
        }
    }

    [RelayCommand(CanExecute = nameof(InStep))]
    private Task StartAsync() => RunAsync(() => _session.SendAsync(PartyCommandKind.Start));

    [RelayCommand(CanExecute = nameof(InStep))]
    private Task ContinueAsync() => RunAsync(() => _session.SendAsync(PartyCommandKind.Continue));

    [RelayCommand(CanExecute = nameof(InStep))]
    private Task NextEpisodeAsync() => RunAsync(() => _session.SendAsync(PartyCommandKind.Next));

    [RelayCommand(CanExecute = nameof(InStep))]
    private Task TogglePlaybackAsync()
    {
        var play = !_playing;
        return RunAsync(() => _session.SetPlayingAsync(play));
    }

    [RelayCommand(CanExecute = nameof(InStep))]
    private Task ToggleControlAsync()
    {
        var other = _control == PartyControl.Anyone ? PartyControl.HostOnly : PartyControl.Anyone;
        return RunAsync(() => _session.SetControlAsync(other));
    }

    /// <summary>Leaves the room. The player plays on.</summary>
    [RelayCommand]
    private Task LeaveAsync() => RunAsync(_session.LeaveAsync);

    public void Dispose()
    {
        _disposed = true;
        _session.Changed -= OnSessionChanged;
        _session.Blocked -= OnBlocked;
        Service.Changed -= OnRoomsChanged;
    }

    // Raised on a request or network thread: one load is posted however many changes come before it runs.
    private void OnRoomsChanged() => QueueRooms();

    private void QueueRooms()
    {
        if (_disposed || Interlocked.Exchange(ref _roomsQueued, 1) == 1) return;

        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _roomsQueued, 0);
            if (!_disposed) _ = LoadRoomsAsync();
        });
    }

    // On the UI thread. Only the newest load is shown: an older answer can arrive after a newer one.
    private async Task LoadRoomsAsync()
    {
        var load = ++_roomsLoad;
        var rooms = await Task.Run(ListRoomsAsync);
        if (_disposed || load != _roomsLoad) return;

        if (!Service.Available) rooms = [];
        if (rooms is null)
        {
            RoomsFailed = true;
            return;
        }

        _rooms = rooms;
        ShowRooms();
        RoomsFailed = false;
    }

    private void ShowRooms()
    {
        var known = Rooms.ToDictionary(row => row.Id);
        var rows = new List<PartyRow>();
        var watching = 0;
        foreach (var room in _rooms)
        {
            if (room.Id == RoomId) continue;
            var row = known.GetValueOrDefault(room.Id) ?? new PartyRow(room.Id, JoinRoomAsync);
            row.Text = $"{room.HostName} is watching {room.Title}";
            var people = Math.Max(1, room.People);
            row.People = people;
            watching += people;
            rows.Add(row);
        }

        WatchingCount = watching;
        if (!RoomsFailed && Rooms.SequenceEqual(rows)) return;
        RoomsChanging?.Invoke();
        CollectionUpdate.Apply(Rooms, rows);
        OnPropertyChanged(nameof(HasRooms));
        OnPropertyChanged(nameof(ShowWatchingTag));
    }

    private void OnBlocked()
    {
        _hub.Log(ActivityLevel.Warning, PartySession.BlockedReason);
        Dispatcher.UIThread.Post(() => EmptyText = PartySession.BlockedReason);
    }

    private async Task EnterAsync(Func<Task<string?>> enter)
    {
        if (Interlocked.CompareExchange(ref _entering, 1, 0) != 0) return;

        try
        {
            // Off the UI thread: the session finds the file and starts the player, which can touch a slow drive.
            if (await Task.Run(enter) is { } reason) _hub.Log(ActivityLevel.Warning, reason);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't start playback: {e.Message}");
        }
        finally
        {
            Volatile.Write(ref _entering, 0);
        }
    }

    // The session waits its turn behind a tick, and a viewer's request crosses the network, so this runs on the thread pool.
    // The session handles a server it can't reach (the bar goes out of sync) and a refusal (the room ends). Anything else
    // is a fault worth a trace and no more.
    private static async Task RunAsync(Func<Task> act)
    {
        try
        {
            await Task.Run(act);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A party command failed: {e}");
        }
    }

    // On a timer, request or network thread: one apply is posted however many changes come before it runs.
    private void OnSessionChanged()
    {
        if (Interlocked.Exchange(ref _applyQueued, 1) == 1) return;

        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _applyQueued, 0);
            Apply();
        });
    }

    private void Apply()
    {
        if (_disposed) return;

        var state = _session.State;
        var outOfSync = _session.OutOfSync;
        var roomChanged = RoomId != state?.Id;
        if (state is null)
        {
            IsVisible = false;
            RoomId = null;
            People = [];
            ClearDetails();
            StatusText = null;
            CanChangeControl = ShowStart = ShowContinue = ShowNextEpisode = IsOutOfSync = false;
            if (roomChanged) ShowRooms();
            return;
        }

        if (roomChanged)
        {
            EmptyText = "Start or join a room from the library.";
            People = [];
            ClearDetails();
        }
        else if (_fileId != state.FileId)
        {
            _details = null;
        }
        _fileId = state.FileId;

        var host = state.Members.Any(m => m.Id == state.You && m.IsHost);
        Title = state.Title;
        ApplyPeople(state, outOfSync);
        StatusText = StatusOf(state, _session.Notice, outOfSync);
        _control = state.Control;
        ControlText = state.Members.Any(m => m.Id == state.You && m.PlaybackRestricted) ? "Restricted"
            : state.Control == PartyControl.HostOnly ? HostOnlyText : AnyoneText;
        CanChangeControl = host;
        ShowStart = host && !state.Started;
        ShowContinue = host && state.Started && state.WaitingFor is not null;
        ShowNextEpisode = host && state.Ended && state.CanMoveOn;
        IsOutOfSync = outOfSync;
        ShowPlaybackToggle = state.Started && !state.Ended && state.WaitingFor is null && state.CanSteer(state.You);
        _playing = state.Playing;
        PlaybackToggleText = state.Playing ? "Pause" : "Resume";
        PlaybackState = PlaybackStateOf(state);
        RefreshStats();
        IsVisible = true;
        RoomId = state.Id;
        if (roomChanged) ShowRooms();
    }

    private Func<int, PartyModeration, Task> ModerationFor(string roomId) =>
        (id, action) => RunAsync(() => _session.ModerateAsync(roomId, id, action));

    private void ApplyPeople(PartyState state, bool outOfSync)
    {
        var existing = People.ToDictionary(person => person.Id);
        var people = new List<PartyPerson>(state.Members.Count);
        foreach (var member in state.Members)
        {
            if (!existing.TryGetValue(member.Id, out var person) || person.Name != member.Name)
                person = new PartyPerson(member.Id, member.Name, ModerationFor(state.Id));

            person.Role = member.IsHost ? member.Id == state.You ? "Host · You" : "Host" : member.Id == state.You ? "You" : null;
            person.StateText = StateText(member.State);
            person.IsBuffering = member.State == MemberState.Buffering;
            person.PlaybackRestricted = member.PlaybackRestricted;
            person.CanModerate = !outOfSync && _details?.ModerationTargets?.Contains(member.Id) == true;
            people.Add(person);
        }

        if (!People.SequenceEqual(people))
            People = people;
    }

    private void ClearDetails()
    {
        _details = null;
        _blocked = [];
        BlockedMembers = [];
        Activity = [];
    }

    /// <summary>Fetches optional room data for the open window. A server without this route only has the basic room state.</summary>
    public async Task<bool> RefreshDetailsAsync(CancellationToken ct)
    {
        if (_session.State is not { } state || _session.OutOfSync)
            return true;

        try
        {
            var version = _details?.ActivityVersion;
            var details = await Task.Run(() => Service.GetDetailsAsync(state.Id, version, ct), ct);
            if (ct.IsCancellationRequested || _session.State is not { } current ||
                current.Id != state.Id || current.FileId != state.FileId)
                return true;
            if (details is null)
                return false;

            _details = details;
            if (details.Activity is { } activity)
                Activity = [.. activity.Select(entry => new PartyActivityRow(
                    DateTimeOffset.FromUnixTimeMilliseconds(entry.AtMs).ToLocalTime().ToString("T", CultureInfo.CurrentCulture), entry.Text))];
            var blocked = details.BlockedMembers ?? [];
            if (!blocked.Select(member => (member.Id, member.Name)).SequenceEqual(_blocked))
            {
                _blocked = [.. blocked.Select(member => (member.Id, member.Name))];
                BlockedMembers = [.. blocked.Select(member => new PartyBlockedRow(member.Id, member.Name, ModerationFor(state.Id)))];
            }

            ApplyPeople(current, _session.OutOfSync);
            RefreshStats();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceInformation($"Room details couldn't load: {e.Message}");
        }
        return true;
    }

    public void RefreshStats()
    {
        if (_session.State is not { } state)
            return;

        var nowMs = _session.OutOfSync ? state.NowMs : _session.ServerNowMs;
        var position = Math.Max(0, state.PositionS + (state.Playing ? (nowMs - state.AtMs) / 1000d : 0));
        HasDuration = _details?.DurationS is { } duration && double.IsFinite(duration) && duration > 0;
        if (HasDuration && _details?.DurationS is { } length)
        {
            position = Math.Min(position, length);
            ProgressPercent = position * 100 / length;
            PlaybackTime = $"{PlaybackTimeOf(position)} / {PlaybackTimeOf(length)}";
        }
        else
        {
            PlaybackTime = PlaybackTimeOf(position);
        }

        ConnectionText = _session.OutOfSync ? "Reconnecting"
            : Service is LocalPartyService ? "Local server"
            : $"Round trip · {_session.RoundTripMs} ms";

        var byId = _details?.MemberStats.ToDictionary(sample => sample.Id);
        foreach (var person in People)
            person.Stats = byId is not null && byId.TryGetValue(person.Id, out var sample) ? StatsOf(sample, nowMs) : "";
    }

    private static string StatsOf(PartyMemberStats sample, long nowMs)
    {
        var device = string.IsNullOrWhiteSpace(sample.DeviceName) ? "" : $"{sample.DeviceName} · ";
        if (sample.ReportedAtMs is not { } at) return $"{device}Awaiting report";
        var age = TimeSpan.FromMilliseconds(Math.Max(0, nowMs - at));
        var report = age.TotalSeconds < 1 ? "Reported just now" : $"Reported {(int)age.TotalSeconds}s ago";
        if (sample.PositionS is not { } position || sample.DriftS is not { } drift) return device + report;
        var offset = Math.Abs(drift) < 0.1 ? "In sync"
            : $"{Math.Abs(drift):0.0}s {(drift < 0 ? "behind" : "ahead")}";
        return $"{device}{PlaybackTimeOf(position)} · {offset} · {report}";
    }

    private static string PlaybackTimeOf(double seconds) =>
        TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.MaxValue.TotalSeconds - 1))
            .ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);

    private static string PlaybackStateOf(PartyState state)
    {
        if (state.Ended) return "Finished";
        if (!state.Started) return "Waiting to start";
        if (state.WaitingFor is not null) return "On hold";
        if (state.Playing) return "Playing";
        return state.LastAction == PartyCommandKind.Pause && state.LastActionBy is { } name ? $"Paused by {name}" : "Paused";
    }

    private static string StateText(MemberState state) => state switch
    {
        MemberState.Loading => "Loading",
        MemberState.Ready => "Ready",
        MemberState.Playing => "Playing",
        MemberState.Buffering => "Buffering",
        MemberState.Ended => "Finished",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "A member state the bar has no word for."),
    };
}
