package io.github.feluminais.reelcabin.ui.theme

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import kotlin.math.roundToInt

/**
 * The colors of the cells on the episode ratings page. Each band's color sits at the middle of its range and the colors
 * blend between them, so 7.9 and 8.0 look nearly alike while 7.0 and 9.0 stay far apart. The same in every theme.
 * Keep in step with RatingColors.cs.
 */
internal object RatingColors {
    private class Stop(val rating: Double, val color: Color)

    private val stops = listOf(
        Stop(3.0, Color(0xFF6B3FA0)),
        Stop(5.0, Color(0xFFE5483B)),
        Stop(6.5, Color(0xFFF29B1D)),
        Stop(7.5, Color(0xFFF4CF40)),
        Stop(8.5, Color(0xFF2BB567)),
        Stop(9.35, Color(0xFF17753D)),
        Stop(9.85, Color(0xFF1E96F0)),
    )

    private val unrated = Color(0xFFC9C6C0)

    // Black and white text read equally well on a fill of this luminance. Lighter fills take black.
    private const val EVEN_LUMINANCE = 0.179f

    /** The fill of a rating as drawn, to one decimal. Null is unrated. */
    fun fill(rating: Double?): Color {
        if (rating == null) return unrated
        val next = stops.indexOfFirst { rating <= it.rating }
        return when (next) {
            -1 -> stops.last().color
            0 -> stops.first().color
            else -> blend(stops[next - 1], stops[next], rating)
        }
    }

    /** Dark text on the light fills, white on the dark ones. */
    fun text(fill: Color): Color = if (fill.luminance() > EVEN_LUMINANCE) Color.Black else Color.White

    // In plain sRGB, channel by channel. Compose's own lerp goes through another color space and gives other colors.
    private fun blend(low: Stop, high: Stop, rating: Double): Color {
        val part = (rating - low.rating) / (high.rating - low.rating)
        fun mix(from: Float, to: Float) = ((from + (to - from) * part) * MOST).roundToInt()
        return Color(mix(low.color.red, high.color.red), mix(low.color.green, high.color.green), mix(low.color.blue, high.color.blue))
    }

    private const val MOST = 255
}
