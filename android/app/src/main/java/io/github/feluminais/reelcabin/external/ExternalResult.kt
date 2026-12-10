package io.github.feluminais.reelcabin.external

import android.app.Activity
import android.content.Intent

/** What another player said about where the viewer stopped when it closed. */
public sealed interface ExternalResult {
    /** It stopped at [positionS]; [durationS] is null when the player didn't say. */
    public data class Position(val positionS: Double, val durationS: Double?) : ExternalResult

    /** It played the file to the end. */
    public data object Finished : ExternalResult

    /** It closed before playback started, or Android stopped it opening: nothing played. */
    public data object NotStarted : ExternalResult

    /** It said nothing that can be trusted: the viewer is asked. */
    public data object Unknown : ExternalResult
}

/** A result's extras by name. A number is read whatever its type: a player may write a time as an int or a long. */
internal interface ResultExtras {
    fun number(name: String): Number?

    fun text(name: String): String?
}

/**
 * Reads a player's answer by what that player is known to send: VLC, mpv-android, and MX Player with the players that
 * copy its API (Just Player, Next Player). Any other player's answer is [ExternalResult.Unknown]: for VLC and the rest,
 * RESULT_CANCELED is also how a viewer backs out of a film they played.
 */
public object ExternalResults {
    public fun read(packageName: String, resultCode: Int, data: Intent?): ExternalResult =
        fromExtras(packageName, resultCode, data?.let(::IntentExtras))

    internal fun fromExtras(packageName: String, resultCode: Int, extras: ResultExtras?): ExternalResult = when (kindOf(packageName)) {
        // VLC always sends a time. It falls back on its own saved place when it lost the playing one, so zero says nothing.
        PlayerKind.Vlc -> extras?.number(VLC_POSITION)?.toLong()?.takeIf { it > 0 }
            ?.let { ExternalResult.Position(seconds(it), extras.number(VLC_DURATION)?.toLong()?.let(::durationOf)) }
            ?: ExternalResult.Unknown
        // RESULT_CANCELED is playback that never started, and also Android stopping the launch. No position after
        // RESULT_OK is a normal finish.
        PlayerKind.Mpv -> when {
            resultCode == Activity.RESULT_CANCELED -> ExternalResult.NotStarted
            else -> positionOf(extras) ?: if (resultCode == Activity.RESULT_OK) ExternalResult.Finished else ExternalResult.Unknown
        }
        PlayerKind.MxFamily -> when {
            resultCode == Activity.RESULT_CANCELED -> ExternalResult.NotStarted
            extras?.text(END_BY) == END_BY_COMPLETION -> ExternalResult.Finished
            else -> positionOf(extras) ?: ExternalResult.Unknown
        }
        PlayerKind.Other -> ExternalResult.Unknown
    }

    private fun positionOf(extras: ResultExtras?): ExternalResult.Position? =
        extras?.number(POSITION)?.toLong()?.takeIf { it >= 0 }?.let {
            ExternalResult.Position(seconds(it), extras.number(DURATION)?.toLong()?.let(::durationOf))
        }

    private fun durationOf(ms: Long): Double? = ms.takeIf { it > 0 }?.let(::seconds)

    private fun seconds(ms: Long): Double = ms / MS_PER_SECOND

    private const val VLC_POSITION = "extra_position"
    private const val VLC_DURATION = "extra_duration"
    private const val POSITION = "position"
    private const val DURATION = "duration"
    private const val END_BY = "end_by"
    private const val END_BY_COMPLETION = "playback_completion"
    private const val MS_PER_SECOND = 1000.0
}

private class IntentExtras(private val data: Intent) : ResultExtras {
    // The typed getters read a value of the other type as 0, which would pass for a real place. Bundle has no getter
    // that takes any number, so the untyped one stays.
    @Suppress("DEPRECATION")
    override fun number(name: String): Number? = data.extras?.get(name) as? Number

    override fun text(name: String): String? = data.getStringExtra(name)
}
