namespace ReelCabin.Core.Players;

/// <summary>What a player is doing at one moment: playing or not, and where.</summary>
public readonly record struct PlayerSnapshot(bool Playing, TimeSpan Position);

/// <summary>
/// A player session the app can also drive: play, pause and seek it, and ask what it is doing, to keep several
/// players in step.
/// </summary>
/// <remarks>
/// A command sent before the player has connected, or after it has gone, does nothing. A command the player cannot
/// be reached for is traced and dropped. None of them throws, except when <c>ct</c> is cancelled.
/// </remarks>
public interface IControllablePlayer : IPlayerSession
{
    /// <summary>
    /// Launches the player, like <see cref="IPlayerSession.StartAsync"/>. With <paramref name="paused"/> the file
    /// opens without starting to play.
    /// </summary>
    Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct);

    Task PlayAsync(CancellationToken ct);

    Task PauseAsync(CancellationToken ct);

    Task SeekAsync(TimeSpan at, CancellationToken ct);

    /// <summary>
    /// Whether the player is playing and its position. Null before <see cref="PlaybackEvent.Loaded"/>, after
    /// <see cref="PlaybackEvent.Closed"/> or <see cref="PlaybackEvent.Failed"/>, and when the player cannot tell right now.
    /// </summary>
    Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct);
}
