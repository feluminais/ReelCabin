package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.click
import androidx.compose.ui.test.getBoundsInRoot
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasScrollToNodeAction
import androidx.compose.ui.test.hasStateDescription
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.player.PlaybackTuningActions
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.ui.player.TrackPickerContent
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import kotlin.test.assertEquals

/** The sliders of the tracks sheet, which move by the mark. */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w390dp-h844dp")
class TrackPickerTest {
    @get:Rule
    val compose = createComposeRule()

    private var state by mutableStateOf(PlayerScreenState(title = "Heat", loading = false))
    private val tuning = object : PlaybackTuningActions {
        override fun onSubtitleScaleChange(scale: Double) {
            state = state.copy(subtitleScale = scale)
        }

        override fun onSubtitlePosChange(pos: Int) {
            state = state.copy(subtitlePos = pos)
        }

        override fun onVolumeBoostChange(percent: Int) {
            state = state.copy(volumeBoost = percent)
        }
    }

    @Test
    fun ATap_PicksTheMarkUnderIt_AndADragFollows() {
        show()
        val boost = compose.onNodeWithContentDescription(text(R.string.player_volume_boost))
        val before = boost.getBoundsInRoot()

        boost.performTouchInput { click(percentOffset(0.51f, 0.5f)) }
        compose.waitForIdle()
        assertEquals(150, state.volumeBoost)
        compose.onNodeWithText("150%").assertExists()
        // Reset has appeared above it
        assertEquals(before, boost.getBoundsInRoot())

        boost.performTouchInput { swipe(percentOffset(0.5f, 0.5f), percentOffset(1.1f, 0.5f)) }
        compose.waitForIdle()
        assertEquals(200, state.volumeBoost)

        compose.onNodeWithText(text(R.string.player_reset)).performClick()
        compose.waitForIdle()
        assertEquals(100, state.volumeBoost)
    }

    @Test
    fun EverySlider_StopsOnItsMarks() {
        show()

        ask(R.string.player_volume_boost, 133f)
        assertEquals(135, state.volumeBoost)
        ask(R.string.player_subtitle_size, 118f)
        assertEquals(1.2, state.subtitleScale)
        ask(R.string.player_subtitle_position, 91f)
        assertEquals(90, state.subtitlePos)
    }

    // The volume swipe over the film boosts by any percent.
    @Test
    fun AValueBetweenTwoMarks_IsShownAsItIs_AndKept() {
        state = state.copy(volumeBoost = 133)
        show()

        compose.onNodeWithText("133%").assertExists()
        compose.onNodeWithContentDescription(text(R.string.player_volume_boost))
            .assert(hasStateDescription("133%"))
        assertEquals(133, state.volumeBoost)
    }

    private fun ask(label: Int, value: Float) {
        scrollTo(label)
        compose.onNodeWithContentDescription(text(label)).performSemanticsAction(SemanticsActions.SetProgress) { it(value) }
        compose.waitForIdle()
    }

    private fun scrollTo(label: Int) {
        compose.onNode(hasScrollToNodeAction()).performScrollToNode(hasContentDescription(text(label)))
    }

    private fun show() {
        compose.setContent {
            ReelCabinTheme {
                TrackPickerContent(tracks = emptyList(), screen = state, onAudioPick = {}, onSubtitlePick = {}, tuning = tuning)
            }
        }
        compose.waitForIdle()
    }
}
