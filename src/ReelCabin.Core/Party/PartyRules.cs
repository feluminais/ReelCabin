namespace ReelCabin.Core.Party;

/// <summary>Every threshold watching together runs by. Measured on MPC-HC, where echoes came back within 50 ms.</summary>
public static class PartyRules
{
    /// <summary>How far a player may be from the room before it is seeked, and how close counts as caught up.</summary>
    public static TimeSpan DriftLimit { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The least time between two seeks that fix drift, so a slow player isn't seeked again before it lands.</summary>
    public static TimeSpan SeekGap { get; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a member reports buffering before the room waits for them.</summary>
    public static TimeSpan StallAfter { get; } = TimeSpan.FromSeconds(3);

    /// <summary>How long the room waits for a stalled member before it plays on without them.</summary>
    public static TimeSpan HoldLimit { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a member who was waited for, or left behind, plays in step with the room before a stall of theirs holds it
    /// again. Time the room doesn't play doesn't count.
    /// </summary>
    public static TimeSpan SteadyAfter { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a member may send no status before they count as gone.</summary>
    public static TimeSpan SilentAfter { get; } = TimeSpan.FromSeconds(15);

    /// <summary>How often a member sends its status.</summary>
    public static TimeSpan StatusEvery { get; } = TimeSpan.FromSeconds(2);

    /// <summary>How long after the app moves a player its matching events count as the echo of that move.</summary>
    public static TimeSpan EchoWindow { get; } = TimeSpan.FromSeconds(1.5);

    /// <summary>How often the server checks rooms for silent members, stalls and holds that ran out.</summary>
    public static TimeSpan TickEvery { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How close to the end of the file a member's end of playback has to come to end the room.</summary>
    public static TimeSpan EndMargin { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a member's player may say it ended while the room does not end before that end counts as a dropped
    /// stream, and the player is brought back into step. A real end ends the room within a status or two.
    /// </summary>
    public static TimeSpan EndConfirmAfter { get; } = TimeSpan.FromSeconds(10);

    /// <summary>How far back a playing player's position is compared with now, to tell whether it is buffering.</summary>
    public static TimeSpan StallWindow { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The least a playing player's position moves over <see cref="StallWindow"/> while it isn't buffering. MPC-HC can go
    /// on reporting a running position while a stream stalls, which this doesn't catch.
    /// </summary>
    public static TimeSpan StallProgress { get; } = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// The coarsest step a player reports its position in: VLC gives whole seconds. A player within this of where the app
    /// seeked it hasn't moved on from that seek yet.
    /// </summary>
    public static TimeSpan PositionStep { get; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How far a player inside the app may be from the room before it is seeked. Its position is exact, so this is less
    /// than <see cref="DriftLimit"/>.
    /// </summary>
    public static TimeSpan OwnDriftLimit { get; } = TimeSpan.FromSeconds(1.5);

    /// <summary>How near the room counts as in step with it, for a player inside the app.</summary>
    public static TimeSpan InStep { get; } = TimeSpan.FromSeconds(0.15);

    /// <summary>
    /// How near the room a player inside the app has to come before it plays at the normal speed again. Less than
    /// <see cref="InStep"/>, or it would swing to and fro.
    /// </summary>
    public static TimeSpan NudgeUntil { get; } = TimeSpan.FromSeconds(0.04);

    /// <summary>
    /// How long a member whose status is <see cref="PartyStatus.Exact"/> reports buffering before the room waits for them,
    /// and is in place again before it plays on. Any other member's buffering is a guess that takes
    /// <see cref="StallAfter"/> to be sure of.
    /// </summary>
    public static TimeSpan ExactStallAfter { get; } = TimeSpan.FromSeconds(0.5);

    /// <summary>How much video a player inside the app has read ahead when it says that it has caught up.</summary>
    public static TimeSpan ReadyAhead { get; } = TimeSpan.FromSeconds(3);

    /// <summary>How long a player inside the app may take to show a play or pause before it is told again.</summary>
    public static TimeSpan CommandTakes { get; } = TimeSpan.FromSeconds(1);
}
