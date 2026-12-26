package io.github.feluminais.reelcabin.party

import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds

/**
 * Every threshold watching together runs by. Keep in step with PartyRules.cs: the server judges members by the same
 * values, and PartyRulesTest fails when one differs.
 */
public object PartyRules {
    /** How far a player may be from the room before it is seeked, and how close counts as caught up. */
    public val driftLimit: Duration = 2.seconds

    /** The least time between two seeks that fix drift, so a slow player isn't seeked again before it lands. */
    public val seekGap: Duration = 5.seconds

    /** How long a member reports buffering before the room waits for them. */
    public val stallAfter: Duration = 3.seconds

    /** How long the room waits for a stalled member before it plays on without them. */
    public val holdLimit: Duration = 30.seconds

    /** How long a member who was waited for, or left behind, plays in step before a stall of theirs holds the room again. */
    public val steadyAfter: Duration = 30.seconds

    /** How long a member may send no status before they count as gone. */
    public val silentAfter: Duration = 15.seconds

    /** How often a member sends its status. */
    public val statusEvery: Duration = 2.seconds

    /** How long after the app moves a player its matching events count as the echo of that move. */
    public val echoWindow: Duration = 1.5.seconds

    /** How often the server checks rooms, and how often this app compares its player with the room. */
    public val tickEvery: Duration = 500.milliseconds

    /** How close to the end of the file a member's end of playback has to come to end the room. */
    public val endMargin: Duration = 30.seconds

    /**
     * How long a member's player may say it ended while the room does not end before that end counts as a dropped stream,
     * and the player is brought back into step. A real end ends the room within a status or two.
     */
    public val endConfirmAfter: Duration = 10.seconds

    /** How far back a playing player's position is compared with now, to tell whether it is buffering. */
    public val stallWindow: Duration = 1.seconds

    /** The least a playing player's position moves over [stallWindow] while it isn't buffering. */
    public val stallProgress: Duration = 0.5.seconds

    /** The coarsest step a player reports its position in. A player within this of where it was seeked hasn't moved on yet. */
    public val positionStep: Duration = 1.seconds

    /** How far a player inside the app may be from the room before it is seeked. Its position is exact, so this is less than [driftLimit]. */
    public val ownDriftLimit: Duration = 1.5.seconds

    /** How near the room counts as in step with it, for a player inside the app. */
    public val inStep: Duration = 0.15.seconds

    /**
     * How near the room a player inside the app has to come before it plays at the normal speed again. Less than [inStep],
     * or it would swing to and fro.
     */
    public val nudgeUntil: Duration = 0.04.seconds

    /**
     * How long a member whose status is exact reports buffering before the room waits for them, and is in place again
     * before it plays on. Any other member's buffering is a guess that takes [stallAfter] to be sure of.
     */
    public val exactStallAfter: Duration = 0.5.seconds

    /** How much video a player inside the app has read ahead when it says that it has caught up. */
    public val readyAhead: Duration = 3.seconds

    /** How long a player inside the app may take to show a play or pause before it is told again. */
    public val commandTakes: Duration = 1.seconds

    /** Each rule by its name in PartyRules.cs. */
    internal val byName: Map<String, Duration> = mapOf(
        "DriftLimit" to driftLimit,
        "SeekGap" to seekGap,
        "StallAfter" to stallAfter,
        "HoldLimit" to holdLimit,
        "SteadyAfter" to steadyAfter,
        "SilentAfter" to silentAfter,
        "StatusEvery" to statusEvery,
        "EchoWindow" to echoWindow,
        "TickEvery" to tickEvery,
        "EndMargin" to endMargin,
        "EndConfirmAfter" to endConfirmAfter,
        "StallWindow" to stallWindow,
        "StallProgress" to stallProgress,
        "PositionStep" to positionStep,
        "OwnDriftLimit" to ownDriftLimit,
        "InStep" to inStep,
        "NudgeUntil" to nudgeUntil,
        "ExactStallAfter" to exactStallAfter,
        "ReadyAhead" to readyAhead,
        "CommandTakes" to commandTakes,
    )
}
