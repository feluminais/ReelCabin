package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyState
import kotlin.math.abs
import kotlin.math.max
import kotlin.time.Duration
import kotlin.time.DurationUnit

/**
 * Keeps the built-in player in step with a room: each [step] says what the player should do next. Has no clock, I/O or
 * locking of its own: time is the nowMs argument, in the server's Unix milliseconds, and the caller keeps calls from
 * overlapping.
 *
 * It guesses nothing. What a person presses comes through [pressed], so whatever else the player does that the room
 * doesn't is put right.
 *
 * From a press until the room has answered it ([settled]) the player does as pressed, and the room isn't followed: what
 * is known of it is from before the press. After that the room's word is final. A play or pause it refused is undone
 * where the player stands, with no seek, so nothing visibly jumps.
 *
 * Keep in step with PartyFollower.cs, rule for rule: tests/fixtures/party-owned holds the scenarios both run.
 */
public class PartyFollower {
    private var room: PartyState? = null

    // The last play or pause the player was given, by a person or from here.
    private var given: Given? = null

    private var seekSentMs: Long? = null
    private var seeking: Seeking? = null

    // How long the player's last seek in a playing room took to play on. Kept across files: it belongs to the player and
    // the stream it reads.
    private var seekDelayS = 0.0

    // The player goes to the room's place, however near it is: somebody moved the room, or a seek pressed here was refused.
    private var place = false

    // Even one that is there already: a seek is what gets a player going again whose stream was cut short.
    private var evenThere = false

    private var pressing = false
    private var answered = false

    private var endedJustNow: Ending? = null
    private var end: End? = null

    // The first step of the player's present wait for data.
    private var bufferingSinceMs: Long? = null

    /** What the next status says. */
    public var reported: MemberState = MemberState.Loading
        private set

    /**
     * @param state the room as this member last heard it.
     * @param player what the player does now, or null while it has no file open.
     * @param feed how the player is being fed.
     * @param nowMs the server's time now, in Unix milliseconds.
     */
    public fun step(state: PartyState, player: PlayerSnapshot?, feed: PlayerFeed, nowMs: Long): List<PartyAction> {
        takeRoom(state)
        if (player == null) {
            seeking = null
            bufferingSinceMs = null
            reported = if (end == null) MemberState.Loading else MemberState.Ended
            return emptyList()
        }

        val expectedS = expectedS(state, nowMs)
        takeEnd(state, player.positionS, expectedS, nowMs)
        takeAnswer(expectedS, nowMs)
        reported = report(state, player, feed)
        bufferingSinceMs = if (reported == MemberState.Buffering) bufferingSinceMs ?: nowMs else null
        if (pressing || state.ended || end != null) return emptyList()

        seeking = seeking?.let { watch(it, state, player, feed, nowMs) }
        return buildList {
            if (needsSeek(abs(player.positionS - expectedS), nowMs)) add(seekTo(state, expectedS, nowMs))
            playOrPause(player, roomPlays(state), nowMs)?.let(::add)
        }
    }

    /** A person pressed play, pause or seek, to [positionS]. The player does it already, and the room is asked. */
    public fun pressed(kind: PartyCommandKind, positionS: Double?, nowMs: Long) {
        pressing = true
        if (kind == PartyCommandKind.Seek && positionS != null) {
            forgetPlace()
            endedJustNow = null
            end = null
            seekSentMs = nowMs
            seeking = Seeking(positionS, nowMs, pressed = true)
        } else {
            given = Given(kind == PartyCommandKind.Play, nowMs)
        }
    }

    /** The room has answered every press, and the state that the next [step] gets has the answer. */
    public fun settled() {
        answered = pressing
        pressing = false
    }

    /**
     * The player reached the end of a file [durationS] long, or null when unknown. Near where the room is, that is the
     * room's end too, and the player is left there until the room moves. Anywhere else the stream was cut short, and the
     * player goes back to the room.
     */
    public fun playerEnded(durationS: Double?) {
        endedJustNow = Ending(durationS)
    }

    // What changed in the room since the last step.
    private fun takeRoom(state: PartyState) {
        val before = room
        room = state
        if (before == null || state.samePlayback(before)) return

        if (state.fileId != before.fileId) {
            given = null
            seekSentMs = null
            seeking = null
            forgetPlace()
            endedJustNow = null
            end = null
            return
        }

        // Playing and pausing leave the room where it was at that moment. Anything else moved it.
        val moved = abs(state.positionS - expectedS(before, state.atMs)) > IN_STEP_S
        val pressedHere = seeking?.let { it.pressed && abs(state.positionS - it.targetS) <= IN_STEP_S } == true
        if (moved && !pressedHere) goToRoom()
    }

    private fun takeEnd(state: PartyState, nowS: Double, expectedS: Double, nowMs: Long) {
        val ending = endedJustNow
        val at = end
        endedJustNow = null
        when {
            ending != null ->
                if (state.ended || pressing || (ending.durationS ?: nowS) - expectedS <= END_MARGIN_S) {
                    end = End(nowS, nowMs)
                } else {
                    goToRoom(evenThere = true)
                }
            at == null -> Unit
            // Playing on from further back, it isn't at the end any more.
            nowS < at.positionS - POSITION_STEP_S -> end = null
            !state.ended && nowMs - at.atMs >= END_CONFIRM_AFTER_MS -> goToRoom(evenThere = true)
        }
    }

    // The room's answer to what was pressed. A seek it took leaves the player on its way. One it refused, or that another
    // member's overtook, is undone.
    private fun takeAnswer(expectedS: Double, nowMs: Long) {
        if (!answered) return
        answered = false
        val pressed = seeking?.takeIf { it.pressed } ?: return

        // A room that took it stands where it was pressed, or has played on from there since.
        val ranS = expectedS - pressed.targetS
        if (ranS < -IN_STEP_S || ranS > (nowMs - pressed.sentMs) / MS_PER_S + IN_STEP_S) goToRoom()
    }

    private fun goToRoom(evenThere: Boolean = false) {
        place = true
        this.evenThere = this.evenThere || evenThere
        seeking = null
        end = null
    }

    private fun forgetPlace() {
        place = false
        evenThere = false
    }

    private fun report(state: PartyState, now: PlayerSnapshot, feed: PlayerFeed): MemberState = when {
        end != null -> MemberState.Ended
        !state.started || !now.playing -> MemberState.Ready
        roomPlays(state) && feed.buffering -> MemberState.Buffering
        else -> MemberState.Playing
    }

    private fun needsSeek(driftS: Double, nowMs: Long): Boolean {
        val sentLately = recent(seekSentMs, nowMs, SEEK_GAP_MS)
        if (place) {
            // A stream that keeps breaking ends again as soon as it is seeked.
            if (evenThere && sentLately) return false

            val needed = evenThere || driftS > IN_STEP_S
            forgetPlace()
            return needed
        }

        // A player short of data is the room's to wait for: a seek would start its wait over. Once the wait outlasts
        // StallAfter and one status more, a room that still plays goes on without this member, and the player is seeked
        // to it.
        val waitedFor = reported == MemberState.Buffering && recent(bufferingSinceMs, nowMs, STALL_AFTER_MS + STATUS_EVERY_MS)
        return driftS > OWN_DRIFT_LIMIT_S && seeking == null && !waitedFor && !sentLately
    }

    // A playing room runs on while the player seeks, so it is met where it will be by then.
    private fun seekTo(state: PartyState, expectedS: Double, nowMs: Long): PartyAction.Seek {
        val targetS = max(0.0, expectedS + if (roomPlays(state)) seekDelayS else 0.0)
        seekSentMs = nowMs
        seeking = Seeking(targetS, nowMs, pressed = false)
        return PartyAction.Seek(targetS)
    }

    private fun playOrPause(now: PlayerSnapshot, play: Boolean, nowMs: Long): PartyAction? {
        val last = given
        if (now.playing == play || last?.playing == play && recent(last.atMs, nowMs, COMMAND_TAKES_MS)) return null
        given = Given(play, nowMs)
        return if (play) PartyAction.Play else PartyAction.Pause
    }

    /**
     * The seek under way, until the player is there and, in a playing room, plays on from there, or the seek is
     * [PartyRules.seekGap] old. The time that took, less what has played since, is what the next one leads by.
     */
    private fun watch(seeking: Seeking, state: PartyState, now: PlayerSnapshot, feed: PlayerFeed, nowMs: Long): Seeking? {
        if (!recent(seeking.sentMs, nowMs, SEEK_GAP_MS)) return null
        val ranS = now.positionS - seeking.targetS
        if (!roomPlays(state) || !now.playing) return seeking.takeIf { abs(ranS) > POSITION_STEP_S }

        val elapsedS = (nowMs - seeking.sentMs) / MS_PER_S
        if (feed.buffering || ranS <= 0 || ranS > elapsedS) return seeking

        // Only in a room that has played on ever since the seek does this tell how long the seek took.
        if (state.atMs - seeking.sentMs <= IN_STEP_S * MS_PER_S) seekDelayS = (elapsedS - ranS).coerceIn(0.0, SEEK_GAP_MS / MS_PER_S)
        return null
    }

    private data class Given(val playing: Boolean, val atMs: Long)

    /** [pressed]: a person asked for it, here. */
    private data class Seeking(val targetS: Double, val sentMs: Long, val pressed: Boolean)

    private data class Ending(val durationS: Double?)

    /** Where the player stands at the end of the file, and since when. */
    private data class End(val positionS: Double, val atMs: Long)

    public companion object {
        private const val MS_PER_S = 1000.0
        private val IN_STEP_S = seconds(PartyRules.inStep)
        private val OWN_DRIFT_LIMIT_S = seconds(PartyRules.ownDriftLimit)
        private val POSITION_STEP_S = seconds(PartyRules.positionStep)
        private val END_MARGIN_S = seconds(PartyRules.endMargin)
        private val SEEK_GAP_MS = millis(PartyRules.seekGap)
        private val STALL_AFTER_MS = millis(PartyRules.stallAfter)
        private val STATUS_EVERY_MS = millis(PartyRules.statusEvery)
        private val COMMAND_TAKES_MS = millis(PartyRules.commandTakes)
        private val END_CONFIRM_AFTER_MS = millis(PartyRules.endConfirmAfter)

        /** Where the room's playback is at [nowMs], in seconds. */
        public fun expectedS(state: PartyState, nowMs: Long): Double =
            if (state.playing) state.positionS + (nowMs - state.atMs) / MS_PER_S else state.positionS

        private fun seconds(rule: Duration): Double = rule.toDouble(DurationUnit.SECONDS)

        private fun millis(rule: Duration): Double = rule.toDouble(DurationUnit.MILLISECONDS)

        private fun recent(sentMs: Long?, nowMs: Long, withinMs: Double): Boolean = sentMs != null && nowMs - sentMs < withinMs

        private fun roomPlays(state: PartyState): Boolean = state.started && state.playing
    }
}
