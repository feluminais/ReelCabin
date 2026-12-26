package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.net.ConnectionSpeed
import io.github.feluminais.reelcabin.net.QualityOffer
import io.github.feluminais.reelcabin.net.QualityOption
import io.github.feluminais.reelcabin.player.ConnectionReader
import io.github.feluminais.reelcabin.player.ConnectionStats
import io.github.feluminais.reelcabin.player.EpisodeChoice
import io.github.feluminais.reelcabin.player.PlaybackActions
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.player.QualityActions
import io.github.feluminais.reelcabin.player.QualityMenu
import io.github.feluminais.reelcabin.player.QualityPick
import io.github.feluminais.reelcabin.player.QualityProblem
import io.github.feluminais.reelcabin.player.VideoFit
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** The quality button and its sheet over a paused film, whose controls stay up. */
@RunWith(RobolectricTestRunner::class)
class QualitySheetTest {
    @get:Rule
    val compose = createComposeRule()

    private val asked = mutableListOf<String>()
    private var reads = 0
    private val connection = ConnectionReader {
        reads++
        ConnectionStats(bytesPerS = 1_012_500, bufferedS = 34.0)
    }
    private val actions = object : QualityActions {
        override fun onQualityShown(shown: Boolean) {
            asked += if (shown) "shown" else "hidden"
        }

        override fun onQualityPicked(pick: String) {
            asked += pick
        }

        override fun onSpeedTest() {
            asked += "test"
        }

        override fun onSpeedTestCancelled() {
            asked += "cancel"
        }
    }
    private var state by mutableStateOf(PlayerScreenState(title = "Heat", loading = false, quality = QualityMenu(OFFER)))

    // Nothing reads the player, and nothing on the screen changes, for as long as the sheet is closed.
    @Test
    fun WithTheSheetClosed_NothingIsReadOrDrawnAgain() {
        show()
        val changes = AtomicInteger()
        val observer = Snapshot.registerApplyObserver { _, _ -> changes.incrementAndGet() }

        try {
            passTime()
            assertEquals(0 to 0, reads to changes.get())

            open()
            passTime()
            assertTrue(reads in 3..6, "$reads reads")

            dismiss()
            val before = reads
            changes.set(0)
            passTime()
            assertEquals(before to 0, reads to changes.get())
        } finally {
            observer.dispose()
        }
        assertEquals(listOf("shown", "hidden"), asked)
    }

    @Test
    fun WithoutQualities_ThereIsNoButton() {
        state = state.copy(quality = null)
        show()

        compose.onNodeWithContentDescription(text(R.string.player_quality)).assertDoesNotExist()
        passTime()
        assertEquals(0, reads)
    }

    @Test
    fun TheSheet_SaysHowTheFilmArrives_AndWhatThereIs() {
        state = state.copy(quality = QualityMenu(OFFER, picked = QualityPick.AUTO, playing = "720p", recommended = "720p"))
        show()
        compose.onNodeWithContentDescription(text(R.string.player_quality)).assertExists()
        compose.onNodeWithText("720p").assertExists()

        open()

        compose.onNodeWithText("8.1 Mbps · Buffer 34 s").assertExists()
        compose.onNode(hasText("Auto (720p)")).assertIsSelected()
        compose.onNode(hasText("Original") and hasText("18.4 Mbps")).assertExists()
        compose.onNode(hasText("1080p") and hasText("8 Mbps")).assertExists()
        compose.onNode(hasText("720p") and hasText("4 Mbps") and hasText("Recommended")).performClick()
        assertEquals(listOf("shown", "720p"), asked)
    }

    @Test
    fun TheTest_CanBeCancelled_AndShowsItsResult() {
        show()
        open()

        compose.onNodeWithText(text(R.string.player_quality_test)).performClick()
        state = state.copy(quality = QualityMenu(OFFER, testing = true))
        compose.waitForIdle()
        compose.onNodeWithText("Testing…").assertExists()
        compose.onNodeWithText(text(R.string.player_quality_cancel)).performClick()
        assertEquals(listOf("shown", "test", "cancel"), asked)

        state = state.copy(quality = QualityMenu(OFFER, speed = ConnectionSpeed(42_500_000, 4)))
        compose.waitForIdle()
        compose.onNodeWithText("42.5 Mbps · 4 ms").assertExists()
    }

    @Test
    fun ARefusal_IsSaid() {
        state = state.copy(quality = QualityMenu(OFFER, problem = QualityProblem.Busy))
        show()
        open()

        compose.onNodeWithText("Too many videos are being converted. Try again later.").assertExists()
    }

    // The row has no room for every button on a phone held upright.
    @Test
    @Config(qualifiers = "w390dp-h844dp")
    fun Upright_TheEpisodesMoveToMore() {
        state = state.copy(episodes = EPISODES)
        show()

        compose.onNodeWithContentDescription(text(R.string.player_more)).performClick()

        compose.onNodeWithText(text(R.string.player_episodes)).assertExists()
    }

    @Test
    @Config(qualifiers = "w844dp-h390dp-land")
    fun OnItsSide_TheEpisodesStayInTheRow() {
        state = state.copy(episodes = EPISODES)
        show()

        compose.onNodeWithContentDescription(text(R.string.player_more)).performClick()

        compose.onNodeWithText(text(R.string.player_episodes)).assertDoesNotExist()
        compose.onNodeWithContentDescription(text(R.string.player_episodes)).assertExists()
    }

    private fun show() {
        compose.setContent {
            ReelCabinTheme {
                PlayerScreen(
                    state = state,
                    playback = PlayerState(positionS = 10.0, durationS = 100.0),
                    output = null,
                    actions = NoActions,
                    onPlayNext = {},
                    onOpenElsewhere = null,
                    onBack = {},
                    connection = connection,
                    quality = actions,
                )
            }
        }
        compose.waitForIdle()
    }

    private fun open() {
        compose.onNodeWithContentDescription(text(R.string.player_quality)).performClick()
        compose.waitForIdle()
    }

    private fun dismiss() {
        compose.onNode(SemanticsMatcher.keyIsDefined(SemanticsActions.Dismiss)).performSemanticsAction(SemanticsActions.Dismiss)
        compose.waitForIdle()
    }

    private fun passTime() {
        compose.mainClock.advanceTimeBy(THREE_SECONDS_MS)
        compose.waitForIdle()
    }

    private object NoActions : PlaybackActions {
        override fun onPlayPause() = Unit

        override fun onSeek(positionS: Double) = Unit

        override fun onSkip(deltaS: Double) = Unit

        override fun onAudioPicked(id: Int) = Unit

        override fun onSubtitlePicked(id: Int?) = Unit

        override fun onSpeedPicked(speed: Double) = Unit

        override fun onFitPicked(fit: VideoFit) = Unit
    }

    private companion object {
        const val THREE_SECONDS_MS = 3_100L
        val OFFER = QualityOffer(
            sourceHeight = 2160,
            sourceBitsPerSecond = 18_400_000,
            choices = listOf(QualityOption("1080p", 1080, 8_000_000), QualityOption("720p", 720, 4_000_000)),
        )
        val EPISODES = listOf(EpisodeChoice(1, "S01E01", "The Target", true), EpisodeChoice(2, "S01E02", "The Detail", false))
    }
}
