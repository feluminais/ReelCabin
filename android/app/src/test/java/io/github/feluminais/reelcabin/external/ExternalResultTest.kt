package io.github.feluminais.reelcabin.external

import android.app.Activity
import org.junit.Test
import kotlin.test.assertEquals

/** What each player's answer says about where the viewer stopped. */
class ExternalResultTest {
    @Test
    fun VlcResult_ReadsPosition() {
        val result = read(VLC, Activity.RESULT_OK, "extra_position" to 3_000_500L, "extra_duration" to 6_120_000L)

        assertEquals(ExternalResult.Position(3000.5, 6120.0), result)
    }

    // VLC falls back on its own saved place when it lost the time, so a zero says nothing.
    @Test
    fun VlcResult_NoPosition_IsUnknown() {
        assertEquals(ExternalResult.Unknown, read(VLC, Activity.RESULT_OK, "extra_position" to 0L, "extra_duration" to 6_120_000L))
        assertEquals(ExternalResult.Unknown, ExternalResults.read(VLC, Activity.RESULT_CANCELED, null))
    }

    @Test
    fun MpvResult_ReadsPosition() {
        val result = read(MPV, Activity.RESULT_OK, "position" to 61_250, "duration" to 120_000)

        assertEquals(ExternalResult.Position(61.25, 120.0), result)
    }

    // Each player picks the type: an int where a long is known, or a long where an int is, reads the same.
    @Test
    fun Position_ReadsAsIntOrLong() {
        val mpv = read(MPV, Activity.RESULT_OK, "position" to 61_250L, "duration" to 120_000L)
        val mx = read(MX, Activity.RESULT_OK, "end_by" to "user", "position" to 90_000L)
        val vlc = read(VLC, Activity.RESULT_OK, "extra_position" to 3_000_500, "extra_duration" to 6_120_000)

        assertEquals(ExternalResult.Position(61.25, 120.0), mpv)
        assertEquals(ExternalResult.Position(90.0, null), mx)
        assertEquals(ExternalResult.Position(3000.5, 6120.0), vlc)
    }

    @Test
    fun MpvResult_NoExtras_IsFinished() {
        assertEquals(ExternalResult.Finished, read(MPV, Activity.RESULT_OK))
        assertEquals(ExternalResult.Finished, ExternalResults.read(MPV, Activity.RESULT_OK, null))
    }

    // mpv-android answers RESULT_CANCELED when playback did not start, and so does Android when it stops the launch.
    @Test
    fun MpvResult_Cancelled_DidNotStart() {
        assertEquals(ExternalResult.NotStarted, read(MPV, Activity.RESULT_CANCELED))
        assertEquals(ExternalResult.NotStarted, ExternalResults.read(MPV, Activity.RESULT_CANCELED, null))
    }

    @Test
    fun MxResult_Completion_IsFinished_AndAnExitGivesThePosition() {
        assertEquals(ExternalResult.Finished, read(MX, Activity.RESULT_OK, "end_by" to "playback_completion"))
        assertEquals(
            ExternalResult.Position(90.0, null),
            read(MX, Activity.RESULT_OK, "end_by" to "user", "position" to 90_000),
        )
    }

    // MX Player answers RESULT_CANCELED when it closed before playback started. Just Player and Next Player copy it.
    @Test
    fun MxResult_Cancelled_DidNotStart() {
        assertEquals(ExternalResult.NotStarted, read(MX, Activity.RESULT_CANCELED))
        assertEquals(ExternalResult.NotStarted, ExternalResults.read("com.brouken.player", Activity.RESULT_CANCELED, null))
    }

    @Test
    fun OtherResult_IsUnknown() {
        assertEquals(ExternalResult.Unknown, read(OTHER, Activity.RESULT_OK, "position" to 61_250, "duration" to 120_000))
        assertEquals(ExternalResult.Unknown, ExternalResults.read(OTHER, Activity.RESULT_CANCELED, null))
    }

    private fun read(packageName: String, resultCode: Int, vararg extras: Pair<String, Any>): ExternalResult =
        ExternalResults.fromExtras(packageName, resultCode, MapExtras(extras.toMap()))

    private class MapExtras(private val values: Map<String, Any>) : ResultExtras {
        override fun number(name: String): Number? = values[name] as? Number

        override fun text(name: String): String? = values[name] as? String
    }

    private companion object {
        const val VLC = "org.videolan.vlc"
        const val MPV = "is.xyz.mpv"
        const val MX = "com.mxtech.videoplayer.ad"
        const val OTHER = "com.example.player"
    }
}
