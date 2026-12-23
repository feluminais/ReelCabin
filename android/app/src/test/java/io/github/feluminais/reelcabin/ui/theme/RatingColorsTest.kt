package io.github.feluminais.reelcabin.ui.theme

import androidx.compose.ui.graphics.Color
import org.junit.Test
import kotlin.test.assertEquals

/** The same colors as the desktop's graph (RatingColorsTests.cs). */
class RatingColorsTest {
    @Test
    fun ABandsMiddle_HasItsOwnColor_AndTheEndsHold() {
        assertEquals(Color(0xFFF29B1D), RatingColors.fill(6.5))
        assertEquals(Color(0xFF6B3FA0), RatingColors.fill(1.0))
        assertEquals(Color(0xFF1E96F0), RatingColors.fill(10.0))
        assertEquals(Color(0xFFC9C6C0), RatingColors.fill(null))
    }

    @Test
    fun BetweenTwoBands_TheColorsBlend() {
        assertEquals(Color(0xFFE96431), RatingColors.fill(5.5))
    }

    @Test
    fun LightFills_TakeDarkText() {
        assertEquals(Color.Black, RatingColors.text(RatingColors.fill(7.5)))
        assertEquals(Color.Black, RatingColors.text(RatingColors.fill(null)))
        assertEquals(Color.White, RatingColors.text(RatingColors.fill(3.0)))
        assertEquals(Color.White, RatingColors.text(RatingColors.fill(9.4)))
    }
}
