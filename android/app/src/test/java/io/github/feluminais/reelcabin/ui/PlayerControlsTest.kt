package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.NextReply
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.party.ClockPlayer
import io.github.feluminais.reelcabin.player.FakeStreams
import io.github.feluminais.reelcabin.player.PlayerViewModel
import io.github.feluminais.reelcabin.player.ProgressOutbox
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.time.Instant
import kotlin.test.assertEquals

/** The built-in player's controls over a player that only keeps what it is told. libmpv is never loaded. */
// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class PlayerControlsTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val test = TestLibrary(TestScope(main))
    private val store = ViewModelStore()

    // Stands still: the controls are checked against where the player was put, not against time passing.
    private val player = ClockPlayer { 0L }
    private val next = mutableListOf<Int>()
    private var backs = 0

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun TheFile_IsNamedAtTheTop() {
        routes()
        show()

        compose.waitForText("Heat")
        compose.onNodeWithText("S01E02").assertExists()
    }

    @Test
    fun PlayPause_TogglesThePlayer() {
        routes()
        show()
        compose.waitForText("Heat")
        player.load(START_S, playing = false)

        compose.onNodeWithContentDescription(text(R.string.player_play)).performClick()

        assertEquals(listOf("play"), player.commands)
        compose.onNodeWithContentDescription(text(R.string.player_pause)).performClick()
        assertEquals(listOf("play", "pause"), player.commands)
    }

    @Test
    fun SkipButtons_SeekByTheSkipLength() {
        routes()
        show()
        compose.waitForText("Heat")
        player.load(START_S, playing = false)

        compose.onNodeWithContentDescription(plural(R.plurals.player_forward_seconds, SKIP_S)).performClick()
        compose.onNodeWithContentDescription(plural(R.plurals.player_back_seconds, SKIP_S)).performClick()

        assertEquals(listOf("seek ${START_S + SKIP_S}", "seek $START_S"), player.commands)
    }

    @Test
    fun AtTheEnd_NextPlaysTheNextEpisode() {
        routes()
        show()
        compose.waitForText("Heat")
        player.load(NEAR_THE_END_S, playing = false)

        player.ended()

        compose.waitForText(text(R.string.player_next))
        compose.onNodeWithText(text(R.string.player_next)).performClick()
        assertEquals(listOf(NEXT_FILE), next)
    }

    @Test
    fun AFileNoLongerShared_SaysSo_AndBackLeaves() {
        test.routes.on(FILE) { notFound() }
        show()

        compose.waitForText(text(R.string.player_not_shared))
        compose.onNodeWithText(text(R.string.library_back)).performClick()

        assertEquals(1, backs)
    }

    @Test
    fun Back_LeavesThePlayer() {
        routes()
        show()
        compose.waitForText("Heat")

        compose.onNodeWithContentDescription(text(R.string.library_back)).performClick()

        assertEquals(1, backs)
    }

    // The desktop's sample file, with nothing beside it, a server that keeps progress and an episode after it.
    private fun routes() {
        test.routes.on(FILE) { json(fixture("FileReply")) }
            .on("$FILE/extras") { json("[]") }
            .on("$FILE/progress") { MockResponse().setResponseCode(NO_CONTENT) }
            .on("$FILE/watched") { MockResponse().setResponseCode(NO_CONTENT) }
            .on("titles/$TITLE_ID/next") { json(NextReply(NEXT_FILE)) }
    }

    private fun show() {
        val outbox = ProgressOutbox(test.api, folder.root.resolve("progress.json")) { NOW }
        val playing = store.make {
            PlayerViewModel(
                test.library,
                FakeStreams(),
                outbox,
                player,
                TITLE_ID,
                FILE_ID,
                LocalDownloads { null },
                io = main,
            )
        }
        compose.setContent {
            val state by playing.state.collectAsStateWithLifecycle()
            val playback by playing.playback.collectAsStateWithLifecycle()
            ReelCabinTheme {
                PlayerScreen(
                    state = state,
                    playback = playback,
                    output = null,
                    actions = playing,
                    onPlayNext = { next += it },
                    onOpenElsewhere = null,
                    onBack = { backs++ },
                    tuning = playing,
                )
            }
        }
    }

    private companion object {
        const val TITLE_ID = 3
        const val FILE_ID = 12
        const val NEXT_FILE = 13
        const val FILE = "files/$FILE_ID"
        const val START_S = 600.0

        // The fake player's files are 6,000 s long. An end this close counts as watched, so the next one is offered.
        const val NEAR_THE_END_S = 5_990.0
        const val SKIP_S = 10
        const val NO_CONTENT = 204
        val NOW: Instant = Instant.parse("2026-12-03T18:30:00Z")
    }
}
