using ReelCabin.Core.Players;

namespace ReelCabin.Core.Tests.Support;

/// <summary>
/// A player inside the app that plays on by the test's clock, does what it is told at once and writes it down in
/// <see cref="Commands"/>.
/// </summary>
internal sealed class FakeOwnedPlayer(TimeProvider clock, TimeSpan start, bool playing) : IOwnedPlayer
{
    private readonly Lock _gate = new();
    private readonly List<string> _commands = [];
    private double _atS = start.TotalSeconds;
    private long _since = clock.GetTimestamp();
    private bool _playing = playing;
    private bool _starved;
    private double _speed = 1;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public event Action? FeedChanged;

    /// <summary>What a command returns, instead of a finished task.</summary>
    public Func<Task>? Taking { get; set; }

    /// <summary>"play", "pause", "seek {seconds}" and "nudge {factor}", in order.</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_gate) return [.. _commands];
        }
    }

    public PlayerSnapshot? Now
    {
        get
        {
            lock (_gate) return new PlayerSnapshot(_playing, TimeSpan.FromSeconds(PositionS()));
        }
    }

    public PlayerFeed Feed
    {
        get
        {
            lock (_gate) return new PlayerFeed(_starved && _playing, _starved ? 0 : 60, 0);
        }
    }

    /// <summary>The stream stops coming, or comes again.</summary>
    public void Starve(bool starved)
    {
        Change(() => _starved = starved);
        FeedChanged?.Invoke();
    }

    /// <summary>The player moves by nobody's press, as when it sticks or a stream jumps.</summary>
    public void Slip(double byS) => Change(() => _atS += byS);

    public void Forget()
    {
        lock (_gate) _commands.Clear();
    }

    public void Raise(PlaybackEvent e) => Event?.Invoke(e);

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => Task.CompletedTask;

    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct) => Task.CompletedTask;

    public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult(Now?.Position);

    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct) => Task.FromResult(Now);

    public Task PlayAsync(CancellationToken ct) => Do("play", () => _playing = true);

    public Task PauseAsync(CancellationToken ct) => Do("pause", () => _playing = false);

    public Task SeekAsync(TimeSpan at, CancellationToken ct) =>
        Do(FormattableString.Invariant($"seek {at.TotalSeconds:0.##}"), () => _atS = at.TotalSeconds);

    public Task NudgeAsync(double factor, CancellationToken ct) =>
        Do(FormattableString.Invariant($"nudge {factor}"), () => _speed = factor);

    public void Detach()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private double PositionS() => _playing && !_starved ? _atS + clock.GetElapsedTime(_since).TotalSeconds * _speed : _atS;

    private Task Do(string command, Action change)
    {
        lock (_gate)
        {
            Change(change);
            _commands.Add(command);
        }

        return Taking?.Invoke() ?? Task.CompletedTask;
    }

    private void Change(Action change)
    {
        lock (_gate)
        {
            _atS = PositionS();
            _since = clock.GetTimestamp();
            change();
        }
    }
}
