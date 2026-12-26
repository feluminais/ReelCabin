package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.getBoundsInRoot
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performTextInput
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.library.Gestures
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.party.BYTES_PER_S
import io.github.feluminais.reelcabin.party.FakeParties
import io.github.feluminais.reelcabin.party.HOST_SEAT
import io.github.feluminais.reelcabin.party.PartyBarViewModel
import io.github.feluminais.reelcabin.party.PartyChatLine
import io.github.feluminais.reelcabin.party.PartyChatViewModel
import io.github.feluminais.reelcabin.party.PartySession
import io.github.feluminais.reelcabin.party.T0
import io.github.feluminais.reelcabin.player.ConnectionReader
import io.github.feluminais.reelcabin.player.ConnectionStats
import io.github.feluminais.reelcabin.player.PlaybackActions
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.player.VideoFit
import io.github.feluminais.reelcabin.ui.player.ChatBubbles
import io.github.feluminais.reelcabin.ui.player.PartyChatOverlay
import io.github.feluminais.reelcabin.ui.player.PartyOverlay
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.cancelChildren
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runCurrent
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** The room's chat in the player, on a real session over a room service that answers at once on the test's clock. */
// UnconfinedTestDispatcher and runCurrent are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class PartyChatTest {
    @get:Rule
    val compose = createComposeRule()

    private val scope = TestScope(UnconfinedTestDispatcher())
    private val parties = FakeParties { T0 + scope.testScheduler.currentTime }
    private val session = PartySession(
        parties,
        scope.backgroundScope,
        monotonicMs = { scope.testScheduler.currentTime },
        wallMs = { T0 + scope.testScheduler.currentTime },
        main = UnconfinedTestDispatcher(scope.testScheduler),
    )
    private val connection = CountedConnection()
    private val store = ViewModelStore()
    private val party = store.make { PartyBarViewModel(session, parties) }
    private val chat = store.make { PartyChatViewModel(session) }

    @After
    fun tearDown() {
        store.clear()
        scope.backgroundScope.coroutineContext.cancelChildren()
    }

    @Test
    fun Message_AppearsOverTheVideo_IsReadOut_AndOpensTheChat() {
        join()
        hear("Is that the same bridge?")

        val bubble = compose.onNodeWithContentDescription("Anna: Is that the same bridge?")
        bubble.assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))
        compose.onNodeWithContentDescription(plural(R.plurals.player_party_details_unread, 1)).assertExists()

        bubble.performClick()
        settle()

        compose.onNode(hasSetTextAction()).assertExists()
        compose.onNodeWithContentDescription("Anna opened the room").assertExists()
        compose.onNodeWithText(text(R.string.party_chat)).assertExists()
        assertEquals(0, chat.view.value?.unread)
    }

    @Test
    fun BubblesOff_LeaveTheUnreadCount() {
        join(Gestures(chatBubbles = false))
        hear("Is that the same bridge?")

        compose.onNodeWithContentDescription("Anna: Is that the same bridge?").assertDoesNotExist()
        compose.onNodeWithContentDescription(plural(R.plurals.player_party_details_unread, 1)).performClick()
        settle()

        // The chip opens the chat when something is unread, and the people otherwise.
        compose.onNodeWithContentDescription("Anna: Is that the same bridge?").assertExists()
    }

    @Test
    fun Events_AreOnlyInTheChat_WhileTheChipSaysThem() {
        join()
        parties.write("Anna went to 42:10", from = HOST_SEAT)
        settle()
        compose.onNodeWithContentDescription("Anna went to 42:10").assertDoesNotExist()

        openRoom()
        compose.onNodeWithText(text(R.string.party_chat)).performClick()
        settle()
        compose.onNodeWithContentDescription("Anna went to 42:10")
            .assert(SemanticsMatcher.keyNotDefined(SemanticsProperties.LiveRegion))
    }

    @Test
    fun Send_ByButtonOrKeyboard() {
        join()
        openRoom()
        compose.onNodeWithText(text(R.string.party_chat)).performClick()
        settle()
        val send = compose.onNode(hasContentDescription(text(R.string.party_send)) and hasClickAction())
        send.assertIsNotEnabled()

        compose.onNode(hasSetTextAction()).performTextInput("Hello")
        send.assertIsEnabled().performClick()
        settle()
        compose.onNodeWithContentDescription("Phone: Hello").assertExists()

        compose.onNode(hasSetTextAction()).performTextInput("Again")
        compose.onNode(hasSetTextAction()).performImeAction()
        settle()
        compose.onNodeWithContentDescription("Phone: Again").assertExists()

        parties.refusal = AppError.Api(ApiErrorCode.Busy)
        compose.onNode(hasSetTextAction()).performTextInput("And again")
        send.performClick()
        settle()
        compose.onNodeWithText(text(R.string.party_chat_too_fast)).assertExists()
        compose.onNodeWithText("And again").assertExists()
    }

    // With the controls gone the room's chip floats over the video too.
    @Test
    fun Bubble_KeepsClearOfTheRoomsChip() {
        join(playing = true)
        parties.change { it.copy(playing = false, waitingFor = "Anna") }
        parties.raiseChanged()
        hear("My wifi is acting up again, give me a minute please, or two")
        compose.mainClock.advanceTimeBy(CONTROLS_GONE_MS)
        compose.onNodeWithContentDescription(text(R.string.player_more)).assertDoesNotExist()

        val chip = compose.onNodeWithContentDescription(plural(R.plurals.player_party_details_unread, 1)).getBoundsInRoot()
        val bubble = compose.onNodeWithContentDescription("Anna: My wifi", substring = true).getBoundsInRoot()
        assertTrue(bubble.top >= chip.bottom, "The bubble at ${bubble.top} is over the chip that ends at ${chip.bottom}")
    }

    // A low screen has room for the newest alone while the controls are up.
    @Test
    fun Bubble_ThatComesBack_IsAboveTheNewerOne() {
        var lines by mutableStateOf(listOf(NEWER))
        compose.setContent { ReelCabinTheme { ChatBubbles(lines, onClick = null) } }

        lines = listOf(OLDER, NEWER)
        settle()

        val older = compose.onNodeWithContentDescription(OLDER.spoken).getBoundsInRoot()
        val newer = compose.onNodeWithContentDescription(NEWER.spoken).getBoundsInRoot()
        assertTrue(older.bottom <= newer.top, "The older bubble ends at ${older.bottom}, the newer starts at ${newer.top}")
    }

    @Test
    fun Bubble_ThatComesBackWhileItFades_Stays() {
        var lines by mutableStateOf(listOf(OLDER, NEWER))
        compose.setContent { ReelCabinTheme { ChatBubbles(lines, onClick = null) } }
        compose.mainClock.autoAdvance = false

        // With the clock held, a change reaches the screen only after a wait.
        lines = listOf(NEWER)
        compose.waitForIdle()
        compose.mainClock.advanceTimeBy(HALF_FADED_MS)
        lines = listOf(OLDER, NEWER)
        compose.waitForIdle()
        compose.mainClock.advanceTimeBy(CONTROLS_GONE_MS)

        compose.onNodeWithContentDescription(OLDER.spoken).assertExists()
    }

    // A server from before the chat: the sheet is as it was.
    @Test
    fun NoChat_NoTabs() {
        join(withChat = false)
        openRoom()

        compose.onNodeWithText("${text(R.string.party_watch_together)} (2)").assertExists()
        compose.onNodeWithText(text(R.string.party_chat)).assertDoesNotExist()
    }

    // Asked once a second while the room's people show, and by nothing before or after.
    @Test
    fun TheConnection_IsReadOnlyWhileThePeopleShow() {
        join()
        passTime()
        assertEquals(0, connection.reads)

        openRoom()
        compose.onNodeWithText("Speed 1.4 MB/s · Buffer 34 s", substring = true).assertExists()
        passTime()
        val shown = connection.reads
        assertTrue(shown in 3..5, "$shown reads")

        compose.onNodeWithText(text(R.string.party_chat)).performClick()
        settle()
        val hidden = connection.reads
        passTime()
        assertEquals(hidden, connection.reads)
    }

    private fun passTime() {
        compose.mainClock.advanceTimeBy(THREE_SECONDS_MS)
        settle()
    }

    private fun openRoom() {
        compose.onNodeWithContentDescription(text(R.string.player_party_details)).performClick()
        settle()
    }

    private fun hear(text: String) {
        parties.write(text, name = "Anna")
        settle()
    }

    private fun join(gestures: Gestures = Gestures(), withChat: Boolean = true, playing: Boolean = false) {
        parties.openStartedRoom()
        if (withChat) parties.write("Anna opened the room", from = HOST_SEAT)
        compose.setContent {
            val bar by party.bar.collectAsStateWithLifecycle()
            val view by chat.view.collectAsStateWithLifecycle()
            ReelCabinTheme {
                PlayerScreen(
                    // While it is paused the controls stay.
                    state = PlayerScreenState(title = "The Film", loading = false),
                    playback = PlayerState(playing = playing, positionS = 10.0, durationS = 100.0),
                    output = null,
                    actions = NoActions,
                    onPlayNext = {},
                    onOpenElsewhere = null,
                    onBack = {},
                    party = bar?.let { shown -> PartyOverlay(shown, party, view?.let { PartyChatOverlay(it, chat) }) },
                    gestures = gestures,
                    connection = connection,
                )
            }
        }
        party.onJoin(FakeParties.ROOM_ID)
        settle()
    }

    // The session's work waits on the test's clock, then the screen draws what changed.
    private fun settle() {
        scope.runCurrent()
        compose.waitForIdle()
    }

    private companion object {
        const val CONTROLS_GONE_MS = 4_000L
        const val HALF_FADED_MS = 150L
        const val THREE_SECONDS_MS = 3_100L
        val OLDER = PartyChatLine(1, "Anna", "Ready when you are")
        val NEWER = PartyChatLine(2, "Sam", "The lamps are different")
    }

    private class CountedConnection : ConnectionReader {
        var reads = 0

        override suspend fun readConnectionStats(): ConnectionStats {
            reads++
            return ConnectionStats(BYTES_PER_S, bufferedS = 34.0)
        }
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
}
