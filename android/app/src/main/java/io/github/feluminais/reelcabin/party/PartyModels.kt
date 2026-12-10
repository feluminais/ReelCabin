package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.net.PartyCommand

/** What a player does, as the follower reads it. */
public data class PlayerSnapshot(val playing: Boolean, val positionS: Double)

/** What to tell the person. The screen picks the words. */
public enum class PartyNotice {
    /** A guest moved the player under Host only, and it was put back. */
    HostOnly,
    PlaybackRestricted,
}

/** What following a room asks of this app: something to do to the player, a command for the room, or a notice. */
public sealed interface PartyAction {
    public data object Play : PartyAction

    public data object Pause : PartyAction

    public data class Seek(val positionS: Double) : PartyAction

    /** A person moved their own player and may: the room hears it. */
    public data class Send(val command: PartyCommand) : PartyAction

    public data class Notice(val notice: PartyNotice) : PartyAction
}
