package io.github.feluminais.reelcabin.library

import java.util.Locale
import kotlin.math.max
import kotlin.math.roundToInt

/** How Media info writes sizes, rates and lengths. Keep in step with MediaInfoViewModel.cs. */
internal object MediaFacts {
    private const val KB = 1024.0
    private const val MB = KB * 1024
    private const val GB = MB * 1024
    private const val MEGA = 1_000_000.0
    private const val KILO = 1_000.0
    private const val MINUTE_S = 60.0
    private const val HOUR_MIN = 60

    fun size(bytes: Long): String = when {
        bytes >= GB -> "%.2f GB".form(bytes / GB)
        bytes >= MB -> "%.1f MB".form(bytes / MB)
        bytes >= KB -> "${short(bytes / KB, places = 1)} KB"
        else -> "${max(bytes, 0)} B"
    }

    fun bitRate(bps: Long): String = when {
        bps >= MEGA -> "%.1f Mbps".form(bps / MEGA)
        bps >= KILO -> "%.0f kbps".form(bps / KILO)
        else -> "$bps bps"
    }

    fun duration(seconds: Double): String {
        val minutes = max(1, (seconds / MINUTE_S).roundToInt())
        val hours = minutes / HOUR_MIN
        val rest = minutes % HOUR_MIN
        return when {
            hours == 0 -> "$minutes min"
            rest == 0 -> "$hours h"
            else -> "$hours h $rest min"
        }
    }

    fun frameRate(fps: Double): String = "${short(fps, places = 2)} fps"

    /** Null when neither says anything. */
    fun channels(channels: Int?, layout: String?): String? = when {
        channels == 1 -> "Mono"
        channels == 2 -> "Stereo"
        channels == 6 -> "5.1"
        channels == 8 -> "7.1"
        channels != null && channels > 0 -> "$channels ch"
        else -> layout?.takeIf { it.isNotBlank() }
    }

    // Without the zeros at the end.
    private fun short(value: Double, places: Int) = "%.${places}f".form(value).trimEnd('0').trimEnd('.')

    private fun String.form(value: Double) = String.format(Locale.ROOT, this, value)
}
