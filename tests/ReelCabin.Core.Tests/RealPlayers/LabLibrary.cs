using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.RealPlayers;

/// <summary>A library on disk with one film in it, a copy of the lab's video, and the real services over it.</summary>
public sealed class LabLibrary : IDisposable
{
    public const int Owner = LibraryDatabase.OwnerId;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-lab-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _folder = new();
    private readonly LibraryDatabase _db;
    private readonly ActivityHub _hub = new();
    private int _members;

    public LabLibrary(string video)
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        Progress = new ProgressStore(_db);

        const string name = "Lab Film (2020).mkv";
        File.Copy(video, _folder.PathOf(name));
        var folderId = new FolderStore(_db).Add(_folder.Root).Id;
        const string parsed =
            """{"Kind":"Movie","Title":"Lab Film","Year":2020,"Season":null,"Episodes":[],"EpisodeTitles":[],"ShowFolder":null,"TmdbId":null,"ImdbId":null}""";
        using var connection = _db.Open();
        FileId = connection.ExecuteScalar<int>(
            """
            INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status)
            VALUES (@folderId, @name, 1, 1, '2026-01-01', 0, @parsed, 'matched');
            SELECT last_insert_rowid()
            """,
            new { folderId, name, parsed });

        // A room is opened for a file that belongs to a title.
        var titleId = new TitleStore(_db).Upsert(new TitleDetails(100, TitleKind.Movie, "Lab Film", 2020, null, "A film.", 7.0, "/p.jpg", 1, []));
        Assert.True(new MatchStore(_db).SetMatch(FileId, titleId, [], 1.0, "auto"));
    }

    public int FileId { get; }

    public ProgressStore Progress { get; }

    /// <summary>What the owner's progress row for the film says now.</summary>
    public Progress? Saved => Progress.Get(Owner, FileId);

    /// <summary>
    /// The app's playback service, playing with the lab's build of the player: the detector says the player is
    /// installed, and the session is made for the lab's exe. Sessions it makes are added to <paramref name="made"/>.
    /// </summary>
    public PlaybackService NewPlayback(LabCopy copy, EventLog log, List<IPlayerSession>? made = null)
    {
        var settings = new SettingsStore(Path.Combine(_dir, $"settings-{Interlocked.Increment(ref _members)}.json"));
        settings.Save(new AppSettings { DefaultPlayerId = copy.Player.Id });
        var source = new LocalPlaybackSource(new FileStore(_db), Progress);
        return new PlaybackService(source, source, new PlayerDetector(_ => true, () => [], _hub), settings, _hub, (_, tracks) =>
        {
            var session = PlayerSessionFactory.Create(copy.Player, tracks);
            session.Event += e => log.Note($"{copy.Id}: {e}");
            made?.Add(session);
            return session;
        });
    }

    /// <summary>The rooms of this library, on the real clock.</summary>
    public PartyHub NewRooms() => new(new ViewerAccess(_db), (_, _) => null, Progress.ResumeS, TimeProvider.System);

    public void Dispose()
    {
        _folder.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }
}

/// <summary>One seat's way into the rooms, without the server in between.</summary>
public sealed class SeatPartyService : IPartyService, IDisposable
{
    private readonly PartyHub _hub;
    private readonly PartyGuest _who;

    public SeatPartyService(PartyHub hub, int seatId, string name)
    {
        _hub = hub;
        _who = new PartyGuest(new PartySeat(seatId, LabLibrary.Owner, name), Viewer.Owner);
        hub.Changed += OnHubChanged;
    }

    public event Action? Changed;

    public event Action<PartyState>? StatePushed;

    public event Action<PartyLines>? LinesPushed;

    public bool Available => true;

    public Task<IReadOnlyList<PartySummary>> ListAsync(CancellationToken ct) => Task.FromResult(_hub.List(_who.Viewer));

    public Task<PartyState?> CreateAsync(int fileId, CancellationToken ct) => Task.FromResult(_hub.Create(_who, fileId));

    public Task<PartyState?> GetAsync(string id, CancellationToken ct) => Task.FromResult(_hub.Get(_who, id));

    public Task<PartyDetails?> GetDetailsAsync(string id, long? activityVersion, CancellationToken ct) =>
        Task.FromResult(_hub.GetDetails(_who, id, activityVersion));

    public Task<PartyState?> JoinAsync(string id, CancellationToken ct) => Task.FromResult(_hub.Join(_who, id));

    public Task LeaveAsync(string id, CancellationToken ct)
    {
        _hub.Leave(_who.Seat.Id, id);
        return Task.CompletedTask;
    }

    public Task<PartyState?> CommandAsync(string id, PartyCommand command, CancellationToken ct) =>
        Task.FromResult(_hub.Command(_who, id, command));

    public Task<PartyState?> SetControlAsync(string id, PartyControl control, CancellationToken ct) =>
        Task.FromResult(_hub.SetControl(_who, id, control));

    public Task<PartyState?> ModerateAsync(string id, int targetId, PartyModeration action, CancellationToken ct) =>
        Task.FromResult(_hub.Moderate(_who, id, targetId, action));

    public Task<PartyState?> ReportAsync(string id, PartyStatus status, CancellationToken ct) =>
        Task.FromResult(_hub.Report(_who, id, status));

    public Task<PartySaid> SayAsync(string id, string text, CancellationToken ct) => Task.FromResult(_hub.Say(_who, id, text));

    public Task<IReadOnlyList<PartyMessage>?> GetMessagesAsync(string id, long after, CancellationToken ct) =>
        Task.FromResult(_hub.Messages(_who, id, after));

    public void Dispose() => _hub.Changed -= OnHubChanged;

    private void OnHubChanged(PartyNews news)
    {
        if (news.Lines.TryGetValue(_who.Seat.Id, out var lines))
            LinesPushed?.Invoke(lines);
        if (news.States.TryGetValue(_who.Seat.Id, out var state))
            StatePushed?.Invoke(state);
        else if (news.Moved)
            Changed?.Invoke();
    }
}
