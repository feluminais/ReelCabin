namespace ReelCabin.Core.Players;

/// <summary>How well an owned player is being fed.</summary>
/// <param name="Buffering">It wants to play and waits for data.</param>
/// <param name="AheadS">Seconds of video read ahead of the position.</param>
/// <param name="BytesPerSecond">How fast data arrives now.</param>
public readonly record struct PlayerFeed(bool Buffering, double AheadS, long BytesPerSecond);

/// <summary>
/// A player inside this app. It answers at once, says what a person pressed apart from what the app asked for, and can
/// play a little faster or slower to fall in step with a room.
/// </summary>
public interface IOwnedPlayer : IControllablePlayer
{
    /// <summary>The state now, from memory. Null before the file is open and after it closed.</summary>
    PlayerSnapshot? Now { get; }

    /// <summary>Raised when <see cref="Feed"/> starts or stops buffering, on a background thread.</summary>
    event Action? FeedChanged;

    PlayerFeed Feed { get; }

    /// <summary>
    /// A room's correction on top of the speed the viewer chose, between 0.95 and 1.05. 1 is none. The pitch stays.
    /// </summary>
    Task NudgeAsync(double factor, CancellationToken ct);
}
