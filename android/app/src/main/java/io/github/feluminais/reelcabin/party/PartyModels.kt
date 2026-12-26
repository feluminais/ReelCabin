package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyState

/** What a player does, as the follower reads it. */
public data class PlayerSnapshot(val playing: Boolean, val positionS: Double)

/** How well a player is being fed: whether it wants to play and waits for data, and the seconds of video read ahead. */
public data class PlayerFeed(val buffering: Boolean, val aheadS: Double)

/** What to tell the person. The screen picks the words. */
public enum class PartyNotice {
    /** A guest pressed something under Host only, and nothing moved. */
    HostOnly,
    PlaybackRestricted,
}

/** What following a room asks of the player. */
public sealed interface PartyAction {
    public data object Play : PartyAction

    public data object Pause : PartyAction

    public data class Seek(val positionS: Double) : PartyAction

    /** Plays at [factor] times the speed, to fall in step. 1 ends that. */
    public data class Nudge(val factor: Double) : PartyAction
}

/** Whether [other] asks the same of a player: it differs in who is in the room at most. */
internal fun PartyState.samePlayback(other: PartyState): Boolean =
    id == other.id && fileId == other.fileId && started == other.started && playing == other.playing &&
        positionS == other.positionS && atMs == other.atMs && ended == other.ended

/** Whether member [id] may play, pause and seek. */
internal fun PartyState.canSteer(id: Int): Boolean =
    members.any { it.id == id && (it.isHost || control == PartyControl.Anyone && !it.playbackRestricted) }
