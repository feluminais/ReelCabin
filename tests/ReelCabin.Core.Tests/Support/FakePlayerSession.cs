using ReelCabin.Core.Players;

namespace ReelCabin.Core.Tests.Support;

/// <summary>
/// An <see cref="IControllablePlayer"/> a test drives by hand: <see cref="Raise"/> sends the service an event,
/// <see cref="Starts"/> records what it was asked to play and <see cref="Commands"/> what it was told to do.
/// </summary>
public sealed class FakePlayerSession(bool tracksProgress = true) : IControllablePlayer
{
    public bool TracksProgress => tracksProgress;

    public event Action<PlaybackEvent>? Event;

    /// <summary>What each start asked for. <c>Paused</c> is null for a start that didn't say.</summary>
    public List<(string FilePath, TimeSpan? StartAt, bool? Paused)> Starts { get; } = [];

    /// <summary>"play", "pause" and "seek {seconds}", in order, including those that failed.</summary>
    public List<string> Commands { get; } = [];

    /// <summary>What <see cref="GetPositionAsync"/> reports.</summary>
    public TimeSpan? Position { get; set; }

    /// <summary>What <see cref="SnapshotAsync"/> reports, asked afresh each time.</summary>
    public Func<PlayerSnapshot?> Snapshot { get; set; } = () => null;

    /// <summary>When set, <see cref="StartAsync(string, TimeSpan?, CancellationToken)"/> throws it.</summary>
    public Exception? StartFailure { get; set; }

    /// <summary>When set, the player closes as it starts: the start succeeds and Closed follows before it returns.</summary>
    public bool ClosesAsItStarts { get; set; }

    /// <summary>When set, play, pause and seek throw it, as a player killed mid-command can.</summary>
    public Exception? CommandFailure { get; set; }

    public bool Disposed { get; private set; }

    /// <summary>The service let the player run on (<see cref="Detach"/>) before disposing the session.</summary>
    public bool Detached { get; private set; }

    public void Detach() => Detached = true;

    public void Raise(PlaybackEvent e) => Event?.Invoke(e);

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => Start(filePath, startAt, null, ct);

    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct) => Start(filePath, startAt, paused, ct);

    public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult(Position);

    public Task PlayAsync(CancellationToken ct) => Command("play");

    public Task PauseAsync(CancellationToken ct) => Command("pause");

    public Task SeekAsync(TimeSpan at, CancellationToken ct) => Command(FormattableString.Invariant($"seek {at.TotalSeconds}"));

    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct) => Task.FromResult(Snapshot());

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private Task Start(string filePath, TimeSpan? startAt, bool? paused, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (StartFailure is not null) throw StartFailure;
        Starts.Add((filePath, startAt, paused));
        if (ClosesAsItStarts) Raise(new PlaybackEvent.Closed());
        return Task.CompletedTask;
    }

    private Task Command(string what)
    {
        Commands.Add(what);
        return CommandFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }
}
