package io.github.feluminais.reelcabin.ui

import android.content.Intent
import android.content.pm.PackageManager
import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.party.ClockPlayer
import io.github.feluminais.reelcabin.player.FakeStreams
import io.github.feluminais.reelcabin.player.Player
import io.github.feluminais.reelcabin.player.PlayerViewModel
import io.github.feluminais.reelcabin.player.ProgressOutbox
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import java.time.Instant
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

/**
 * The player as the viewer goes in and out of the floating window, or leaves the app and comes back. The activity goes
 * through the states Android puts it through: paused while it floats, stopped once the window is closed or the app is
 * behind. libmpv is never loaded.
 */
// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class PlayerOutOfSightTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val test = TestLibrary(TestScope(main))
    private val store = ViewModelStore()
    private val streams = FakeStreams()
    private val film = ClockPlayer { 0L }
    private val reopened = mutableListOf<Pair<Double, Boolean>>()
    private val player = object : Player by film {
        override fun reopen(startS: Double, paused: Boolean) {
            reopened += startS to paused
            film.load(startS, playing = !paused)
        }
    }
    private lateinit var playing: PlayerViewModel
    private lateinit var outbox: ProgressOutbox

    @Before
    fun setUp() {
        shadowOf(compose.activity.packageManager).setSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE, true)
        test.routes.on(FILE) { json(fixture("FileReply")) }
            .on("$FILE/extras") { json("[]") }
            // Out of reach, so what the player saved stays where the test reads it.
            .on("$FILE/progress") { MockResponse().setResponseCode(UNAVAILABLE) }
        show()
        compose.waitForText("Heat")
        film.load(AT_S, playing = true)
        compose.waitForIdle()
    }

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun IntoTheFloatingWindow_PlaysOnWithoutControls_AndBackOut_WithThem() {
        float()

        controls(shown = false)
        compose.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        assertEquals(emptyList(), film.commands)

        compose.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        floating(false)

        controls(shown = true)
        assertTrue(film.state.value.playing)
        assertEquals(emptyList(), film.commands)
    }

    @Test
    fun TheFloatingWindowsButton_PausesAndPlays() {
        float()

        tapPlayPause()
        tapPlayPause()

        assertEquals(listOf("pause", "play"), film.commands)
    }

    // Closed with its X, the app opened again long after: the phone let go of the stream meanwhile.
    @Test
    fun TheFloatingWindowClosed_ThenBackMuchLater_WaitsWhereItWas_WithNoError() {
        float()
        compose.activityRule.scenario.moveToState(Lifecycle.State.CREATED)
        floating(false)

        assertEquals(listOf("pause"), film.commands)
        assertEquals(AT_S, outbox.waiting(FILE_ID)?.positionS)

        streams.fail(streams.handedOut.first(), ApiErrorCode.Unreachable)
        compose.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)

        compose.waitFor { reopened == listOf(AT_S to true) }
        noError()
        controls(shown = true)
        compose.onNodeWithContentDescription(text(R.string.player_play)).performClick()
        assertTrue(film.state.value.playing)
    }

    @Test
    fun TheAppBehind_AndBack_WaitsWhereItWas() {
        compose.activityRule.scenario.moveToState(Lifecycle.State.CREATED)

        assertEquals(listOf("pause"), film.commands)
        assertEquals(AT_S, outbox.waiting(FILE_ID)?.positionS)

        compose.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)

        noError()
        compose.onNodeWithContentDescription(text(R.string.player_play)).assertExists()
        assertEquals(listOf("pause"), film.commands)
        assertEquals(emptyList(), reopened)
    }

    // The server is gone for good by the time the viewer is back: that is said, and only then.
    @Test
    fun TheStreamLostBehind_AndTheFileNoLongerShared_SaysSoOnReturn() {
        compose.activityRule.scenario.moveToState(Lifecycle.State.CREATED)
        test.routes.replace(FILE, { MockResponse().setResponseCode(NOT_FOUND).setBody("""{"code":"NotFound"}""") })
        streams.fail(streams.handedOut.first(), ApiErrorCode.Unreachable)
        assertNull(playing.state.value.problem)

        compose.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)

        compose.waitForText(text(R.string.player_not_shared))
    }

    private fun float() {
        compose.onNodeWithContentDescription(text(R.string.player_picture_in_picture)).performClick()
        assertTrue(compose.activity.isInPictureInPictureMode)
        floating(true)
    }

    private fun floating(small: Boolean) {
        val activity = compose.activity
        activity.runOnUiThread { activity.onPictureInPictureModeChanged(small, activity.resources.configuration) }
    }

    private fun tapPlayPause() {
        compose.activity.sendBroadcast(Intent(PLAY_PAUSE).setPackage(compose.activity.packageName))
        compose.waitForIdle()
    }

    private fun controls(shown: Boolean) {
        val back = compose.onNodeWithContentDescription(text(R.string.library_back))
        if (shown) back.assertExists() else back.assertDoesNotExist()
    }

    private fun noError() {
        compose.waitForIdle()
        assertNull(playing.state.value.problem)
        compose.onNodeWithText("S01E02").assertExists()
    }

    private fun show() {
        outbox = ProgressOutbox(test.api, folder.root.resolve("progress.json")) { NOW }
        playing = store.make {
            PlayerViewModel(test.library, streams, outbox, player, TITLE_ID, FILE_ID, LocalDownloads { null }, io = main)
        }
        compose.setContent {
            val state by playing.state.collectAsStateWithLifecycle()
            val playback by playing.playback.collectAsStateWithLifecycle()
            PlayerInSight(playing)
            ReelCabinTheme {
                PlayerScreen(state, playback, output = null, actions = playing, onPlayNext = {}, onOpenElsewhere = null, onBack = {})
            }
        }
    }

    private companion object {
        const val TITLE_ID = 3
        const val FILE_ID = 12
        const val FILE = "files/$FILE_ID"
        const val AT_S = 1_800.0
        const val UNAVAILABLE = 503
        const val NOT_FOUND = 404
        const val PLAY_PAUSE = "io.github.feluminais.reelcabin.PLAY_PAUSE"
        val NOW: Instant = Instant.parse("2026-12-03T18:30:00Z")
    }
}
