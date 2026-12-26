package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommand
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyState
import kotlin.math.abs
import kotlin.time.DurationUnit

/**
 * Keeps one player in step with a room: each [step] compares what the player does with what the room says and returns
 * what to do about it. Has no clock, I/O or locking of its own: time is the serverNowMs argument, and the caller keeps
 * calls from overlapping.
 *
 * A change the player shows since the last step (playing or paused, or a position more than [PartyRules.driftLimit]
 * from where it should have run to) is the echo of this app's own move when one of that kind went out within
 * [PartyRules.echoWindow], and a person's otherwise. A person's move goes to the room, or is undone when they may not
 * make it. Anything else follows the room. A player that sits on this app's seek before it runs on is seeked that much
 * further ahead next time the room is playing.
 *
 * A flip to paused is acted on a tick late: a player at the end of the file shows paused just before it says it ended.
 * From [playerEnded] on, the player is left alone until it plays on or the room moves to another file. A room that has
 * not ended [PartyRules.endConfirmAfter] after the player did plays on without it: that end was a dropped stream, and the
 * player follows the room again.
 *
 * Keep in step with PartyReconciler.cs, rule for rule: tests/fixtures/party holds the scenarios both run, and two
 * followers that differ fight each other in a room.
 */
public class PartyReconciler {
    // Positions since the player last paused or jumped, oldest first: what a stall is judged on.
    private val playingSince = ArrayDeque<Sample>()

    private var fileId: Int? = null
    private var last: PlayerSnapshot? = null
    private var lastAtMs = 0L
    private var playSentMs: Long? = null
    private var pauseSentMs: Long? = null
    private var seekSentMs: Long? = null
    private var guard: SeekGuard? = null
    private var ended = false

    // The step that heard of the player's end.
    private var endedAtMs: Long? = null

    // The first step of the player's present buffering.
    private var bufferingSinceMs: Long? = null

    // playerEnded came since the last step, so the snapshot of this step may still be from before the end.
    private var endedJustNow = false

    // The step that saw the player flip to paused, while that flip waits.
    private var pauseHeldMs: Long? = null

    // How long the player last sat on this app's seek before it ran on, capped at SeekGap. Kept across files: it belongs
    // to the player and the stream it reads.
    private var seekDelayS = 0.0

    /** What the next status says. */
    public var reported: MemberState = MemberState.Loading
        private set

    /**
     * @param state the room as this member last heard it.
     * @param player what the player does now, or null while it can't say.
     * @param serverNowMs the server's time now, in Unix milliseconds.
     */
    public fun step(state: PartyState, player: PlayerSnapshot?, serverNowMs: Long): List<PartyAction> {
        if (state.fileId != fileId) forget(state.fileId)

        val endedNow = endedJustNow
        endedJustNow = false
        if (endedNow) {
            endedAtMs = serverNowMs
        } else if (ended && !state.ended && endedAtMs.let { it != null && serverNowMs - it >= END_CONFIRM_AFTER_MS }) {
            ended = false
            endedAtMs = null
        }

        if (player == null) {
            lost()
            return emptyList()
        }

        val nowS = player.positionS
        val (flipped, jumped, leapt) = last?.let { movesSince(it, player, serverNowMs, endedNow) } ?: Moves()

        reported = report(state, player, nowS, serverNowMs)
        bufferingSinceMs = if (reported == MemberState.Buffering) bufferingSinceMs ?: serverNowMs else null

        if (holds(pausedFlip = flipped && !player.playing, over = ended || state.ended, serverNowMs)) return emptyList()

        last = player
        lastAtMs = serverNowMs

        if (state.ended || ended) return emptyList()

        return if (flipped || jumped) {
            personMoved(state, player, nowS, flipped, jumped, serverNowMs)
        } else {
            follow(state, player, nowS, leapt, serverNowMs)
        }
    }

    // At the end of the file a player shows paused just before it says it ended, so a flip to paused waits for the next
    // tick. Once it is [over], nobody paused it. The wait is counted in time, since a room change takes a step of its own
    // right after another one, and up to half a tick, since a tick can come a little early.
    private fun holds(pausedFlip: Boolean, over: Boolean, nowMs: Long): Boolean {
        val heldMs = pauseHeldMs
        val holds = pausedFlip && !over && (heldMs == null || nowMs - heldMs < PAUSE_HELD_FOR_MS)
        if (holds) pauseHeldMs = heldMs ?: nowMs else if (!pausedFlip) pauseHeldMs = null
        return holds
    }

    // What the player did while it couldn't say is nobody's move.
    private fun lost() {
        last = null
        pauseHeldMs = null
        playingSince.clear()
        bufferingSinceMs = null
        reported = if (ended) MemberState.Ended else MemberState.Loading
    }

    // What changed since [before], the player at the last step.
    private fun movesSince(before: PlayerSnapshot, player: PlayerSnapshot, serverNowMs: Long, endedNow: Boolean): Moves {
        val nowS = player.positionS
        val predictedS = before.positionS + if (before.playing) (serverNowMs - lastAtMs) / 1000.0 else 0.0
        val moved = abs(nowS - predictedS) > DRIFT_LIMIT_S
        val flipped = before.playing != player.playing &&
            !recent(if (player.playing) playSentMs else pauseSentMs, serverNowMs, ECHO_WINDOW_MS)

        // Further than playing and whole-second positions take it: the player jumped.
        val leapt = abs(nowS - predictedS) > POSITION_STEP_S

        // A player can show this app's seek later than EchoWindow. Jumping onto its target, it is that seek landing.
        val pending = guard
        val landing = pending != null && !pending.landed && leapt && onTarget(pending, nowS)
        val jumped = moved && !landing && !recent(seekSentMs, serverNowMs, ECHO_WINDOW_MS)
        if (moved) playingSince.clear()

        // Playing on from where it was, the player never reached the end. The step that hears of the end may still see
        // the player from just before it.
        if (ended && !endedNow && player.playing && nowS > before.positionS) {
            ended = false
            endedAtMs = null
        }
        return Moves(flipped, jumped, leapt)
    }

    /**
     * The player reached the end of the file. Holds until the room moves to another file or the player plays on, and
     * meanwhile the player is left as it is.
     */
    public fun playerEnded() {
        ended = true
        endedJustNow = true
    }

    private fun personMoved(
        state: PartyState,
        now: PlayerSnapshot,
        nowS: Double,
        flipped: Boolean,
        jumped: Boolean,
        nowMs: Long,
    ): List<PartyAction> {
        // The player left this app's seek by a person's hand, so how long it would have sat there is unknown.
        guard = null
        val member = state.members.firstOrNull { it.id == state.you }
        val restricted = member?.playbackRestricted == true
        val mayControl = member?.isHost == true || state.control == PartyControl.Anyone && !restricted
        if (state.started && mayControl) {
            if (!jumped) {
                val kind = if (now.playing) PartyCommandKind.Play else PartyCommandKind.Pause
                return listOf(PartyAction.Send(PartyCommand(kind, null, state.seq)))
            }

            // Both in one step: the seek goes now and the flip next step, with the Seq the seek leaves behind.
            if (flipped) last = now.copy(playing = !now.playing)
            return listOf(PartyAction.Send(PartyCommand(PartyCommandKind.Seek, nowS, state.seq)))
        }

        val undo = mutableListOf<PartyAction>()
        if (jumped) undo += seekTo(state, nowMs)
        if (flipped) undo += playOrPause(roomPlays(state), nowMs)

        // Before Start nobody steers, so there is nothing to say about who may.
        if (state.started) {
            undo += PartyAction.Notice(if (restricted) PartyNotice.PlaybackRestricted else PartyNotice.HostOnly)
        }
        return undo
    }

    /** @param leapt the player jumped since the last step, by more than playing on explains. */
    private fun follow(state: PartyState, now: PlayerSnapshot, nowS: Double, leapt: Boolean, nowMs: Long): List<PartyAction> {
        val actions = mutableListOf<PartyAction>()
        guard?.let { guard = watch(it, state, now, nowS, leapt, nowMs) }

        // A player still sitting where this app seeked it is on its way, however far the room has run since. A room that
        // runs on while the player sits is met where it will be once the player moves. A stalled player is the room's to
        // wait for: a seek would start its buffering, and the time until the room holds, over. Once the stall outlasts
        // StallAfter and one status more, a room that still plays is not waiting for this member: it held already, or
        // plays on without them, and the player is seeked to it.
        val drift = abs(nowS - expectedS(state, nowMs))
        val stalled = reported == MemberState.Buffering && roomPlays(state) &&
            recent(bufferingSinceMs, nowMs, STALL_AFTER_MS + STATUS_EVERY_MS)
        if (drift > DRIFT_LIMIT_S && guard == null && !stalled && !recent(seekSentMs, nowMs, SEEK_GAP_MS)) {
            actions += seekTo(state, nowMs, if (roomPlays(state)) seekDelayS else 0.0)
        }

        val playing = roomPlays(state)
        if (now.playing != playing && !recent(if (playing) playSentMs else pauseSentMs, nowMs, ECHO_WINDOW_MS)) {
            actions += playOrPause(playing, nowMs)
        }
        return actions
    }

    private fun seekTo(state: PartyState, nowMs: Long, leadS: Double = 0.0): PartyAction.Seek {
        val targetS = expectedS(state, nowMs) + leadS
        seekSentMs = nowMs
        guard = SeekGuard(targetS, anchorOf(state), nowMs, landed = false)
        return PartyAction.Seek(targetS)
    }

    /**
     * The guard until the player has shown the seek and moved on from it, the room moves elsewhere, or a seek that never
     * showed is [PartyRules.seekGap] old. The seek shows as a jump onto its target: a player running through the target
     * on its own hasn't shown it. A player that landed and then ran on ahead, playing, in a playing room that stayed put,
     * gives its seek delay: the time since the seek less how far it has run, which whole-second positions only round.
     */
    private fun watch(guard: SeekGuard, state: PartyState, now: PlayerSnapshot, nowS: Double, leapt: Boolean, nowMs: Long): SeekGuard? {
        if (guard.room != anchorOf(state)) return null
        if (onTarget(guard, nowS) && (guard.landed || leapt)) return guard.copy(landed = true)
        if (!guard.landed) return if (recent(guard.sentMs, nowMs, SEEK_GAP_MS)) guard else null

        val ranS = nowS - guard.targetS
        if (ranS > 0 && now.playing && roomPlays(state)) {
            seekDelayS = ((nowMs - guard.sentMs) / 1000.0 - ranS).coerceIn(0.0, SEEK_GAP_S)
        }
        return null
    }

    private fun playOrPause(play: Boolean, nowMs: Long): PartyAction {
        if (play) {
            playSentMs = nowMs
            return PartyAction.Play
        }
        pauseSentMs = nowMs
        return PartyAction.Pause
    }

    private fun report(state: PartyState, now: PlayerSnapshot, nowS: Double, nowMs: Long): MemberState {
        if (!now.playing) playingSince.clear() else playingSince.addLast(Sample(nowMs, nowS))

        // Keeps the newest sample at least StallWindow old at the head.
        while (playingSince.size > 1 && nowMs - playingSince[1].atMs >= STALL_WINDOW_MS) playingSince.removeFirst()

        if (ended) return MemberState.Ended
        if (!state.started || !now.playing) return MemberState.Ready

        val then = playingSince.firstOrNull()
        val stalled = then != null && nowMs - then.atMs >= STALL_WINDOW_MS && nowS - then.positionS < STALL_PROGRESS_S
        return if (roomPlays(state) && stalled) MemberState.Buffering else MemberState.Playing
    }

    private fun forget(fileId: Int) {
        this.fileId = fileId
        last = null
        playSentMs = null
        pauseSentMs = null
        seekSentMs = null
        guard = null
        ended = false
        endedAtMs = null
        bufferingSinceMs = null
        endedJustNow = false
        pauseHeldMs = null
        playingSince.clear()
    }

    private data class Sample(val atMs: Long, val positionS: Double)

    /** [flipped]: a person played or paused. [jumped]: a person seeked. [leapt]: the player jumped, by anyone's hand. */
    private data class Moves(val flipped: Boolean = false, val jumped: Boolean = false, val leapt: Boolean = false)

    /** Where the room's playback was anchored: any change to it is a new place to follow. */
    private data class Anchor(val started: Boolean, val playing: Boolean, val positionS: Double, val atMs: Long)

    /** This app's last seek, until the player moves on from it or the room moves elsewhere. [landed]: seen jumping onto it. */
    private data class SeekGuard(val targetS: Double, val room: Anchor, val sentMs: Long, val landed: Boolean)

    public companion object {
        private val DRIFT_LIMIT_S = PartyRules.driftLimit.toDouble(DurationUnit.SECONDS)
        private val POSITION_STEP_S = PartyRules.positionStep.toDouble(DurationUnit.SECONDS)
        private val SEEK_GAP_S = PartyRules.seekGap.toDouble(DurationUnit.SECONDS)
        private val STALL_PROGRESS_S = PartyRules.stallProgress.toDouble(DurationUnit.SECONDS)
        private val ECHO_WINDOW_MS = PartyRules.echoWindow.toDouble(DurationUnit.MILLISECONDS)
        private val SEEK_GAP_MS = PartyRules.seekGap.toDouble(DurationUnit.MILLISECONDS)
        private val STALL_WINDOW_MS = PartyRules.stallWindow.toDouble(DurationUnit.MILLISECONDS)
        private val STALL_AFTER_MS = PartyRules.stallAfter.toDouble(DurationUnit.MILLISECONDS)
        private val STATUS_EVERY_MS = PartyRules.statusEvery.toDouble(DurationUnit.MILLISECONDS)
        private val END_CONFIRM_AFTER_MS = PartyRules.endConfirmAfter.toDouble(DurationUnit.MILLISECONDS)
        private val PAUSE_HELD_FOR_MS = PartyRules.tickEvery.toDouble(DurationUnit.MILLISECONDS) / 2

        /** Where the room's playback is at [nowMs], in seconds. */
        public fun expectedS(state: PartyState, nowMs: Long): Double =
            if (state.playing) state.positionS + (nowMs - state.atMs) / 1000.0 else state.positionS

        private fun recent(sentMs: Long?, nowMs: Long, withinMs: Double): Boolean = sentMs != null && nowMs - sentMs < withinMs

        private fun roomPlays(state: PartyState): Boolean = state.started && state.playing

        private fun anchorOf(state: PartyState): Anchor = Anchor(state.started, state.playing, state.positionS, state.atMs)

        private fun onTarget(guard: SeekGuard, nowS: Double): Boolean = abs(nowS - guard.targetS) <= POSITION_STEP_S
    }
}
