using System.Globalization;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;

namespace ReelCabin.Server.Tests;

/// <summary>Opens every file in a <see cref="PretendPlayer"/> and says so, as the playback service does.</summary>
/// <param name="inside">The player is one inside the app, a <see cref="PretendOwnedPlayer"/>.</param>
internal sealed class PretendPlayback(Action<string> log, bool inside = false) : IPlaybackService
{
    public event Action<int, string>? AskFinished { add { } remove { } }

    public event Action? ProgressChanged { add { } remove { } }

    public event Action<int?>? NowPlayingChanged;

    /// <summary>The player it opened last.</summary>
    public PretendPlayer? Player { get; private set; }

    public string? CurrentPlayer => "Pretend";

    public bool CanControlChosenPlayer => true;

    public Task PlayAsync(int fileId, bool fromStart, CancellationToken ct, string? playerId = null, PlaybackTracks? tracks = null) =>
        Task.CompletedTask;

    public Task PreviewAsync(int fileId, CancellationToken ct) => Task.CompletedTask;

    public Task WaitUntilOpenAsync(CancellationToken ct) => Task.CompletedTask;

    public void AnswerFinished(int fileId, bool finished)
    {
    }

    public Task SavePositionAsync(CancellationToken ct) => Task.CompletedTask;

    public Task StopAsync(bool closePlayer, CancellationToken ct) => Task.CompletedTask;

    public Task<IControllablePlayer?> PlayControlledAsync(int fileId, TimeSpan startAt, bool paused, CancellationToken ct)
    {
        log(string.Create(CultureInfo.InvariantCulture, $"player opens file {fileId} at {startAt.TotalSeconds:0.0}s paused={paused}"));
        NowPlayingChanged?.Invoke(fileId);
        Player = inside ? new PretendOwnedPlayer(startAt, playing: !paused, log) : new PretendPlayer(startAt, playing: !paused, log);
        return Task.FromResult<IControllablePlayer?>(Player);
    }
}

/// <summary>A player that keeps time the way a real one would, and writes down what it was told.</summary>
internal class PretendPlayer(TimeSpan start, bool playing, Action<string> log) : IControllablePlayer
{
    private readonly Lock _gate = new();
    private TimeSpan _at = start;
    private DateTime _since = DateTime.UtcNow;
    private bool _playing = playing;

    public bool TracksProgress => true;

    public event Action<PlaybackEvent>? Event;

    public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => Task.CompletedTask;

    public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct) => Task.CompletedTask;

    public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult<TimeSpan?>(Look().Position);

    public Task PlayAsync(CancellationToken ct) => Set(true, null, "play");

    public Task PauseAsync(CancellationToken ct) => Set(false, null, "pause");

    public Task SeekAsync(TimeSpan at, CancellationToken ct) =>
        Set(null, at, string.Create(CultureInfo.InvariantCulture, $"seek {at.TotalSeconds:0.0}s"));

    public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct) => Task.FromResult<PlayerSnapshot?>(Look());

    /// <summary>A person presses play or pause in the player itself.</summary>
    public void Press(bool playing) => Change(playing, null);

    public void Detach()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    protected PlayerSnapshot Look()
    {
        lock (_gate)
            return new PlayerSnapshot(_playing, _playing ? _at + (DateTime.UtcNow - _since) : _at);
    }

    private Task Set(bool? playing, TimeSpan? at, string what)
    {
        log($"player {what}");
        Change(playing, at);
        return Task.CompletedTask;
    }

    private void Change(bool? playing, TimeSpan? at)
    {
        lock (_gate)
        {
            _at = at ?? Look().Position;
            _since = DateTime.UtcNow;
            if (playing is { } now) _playing = now;
        }

        if (playing is { } raised) Event?.Invoke(raised ? new PlaybackEvent.Playing() : new PlaybackEvent.Paused());
    }
}

/// <summary>A <see cref="PretendPlayer"/> inside the app, with data to spare.</summary>
internal sealed class PretendOwnedPlayer(TimeSpan start, bool playing, Action<string> log)
    : PretendPlayer(start, playing, log), IOwnedPlayer
{
    public event Action? FeedChanged { add { } remove { } }

    public PlayerSnapshot? Now => Look();

    public PlayerFeed Feed => new(Buffering: false, AheadS: 60, BytesPerSecond: 0);

    public Task NudgeAsync(double factor, CancellationToken ct) => Task.CompletedTask;
}
