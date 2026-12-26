package io.github.feluminais.reelcabin.ui

import android.provider.Settings
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.assertHasClickAction
import androidx.compose.ui.test.assertHasNoClickAction
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.ui.player.EndsAt
import io.github.feluminais.reelcabin.ui.player.LocalNow
import io.github.feluminais.reelcabin.ui.player.TimeToEnd
import io.github.feluminais.reelcabin.ui.player.timeToEnd
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import java.time.Instant
import java.util.TimeZone
import kotlin.test.assertEquals
import kotlin.test.assertNull

/** When the film ends, on a phone whose clock says 00:03 UTC. */
@RunWith(RobolectricTestRunner::class)
class EndsAtTest {
    @get:Rule
    val compose = createComposeRule()

    private val zone = TimeZone.getDefault()
    private val start = Instant.parse("2026-12-26T00:03:00Z").toEpochMilli()
    private var now = start
    private var playback by mutableStateOf(PlayerState(playing = true, positionS = 0.0, durationS = TWO_HOURS_S))
    private var speed by mutableDoubleStateOf(1.0)
    private var credits by mutableStateOf<Double?>(null)
    private var skipCredits by mutableStateOf(true)

    @Before
    fun setUp() {
        TimeZone.setDefault(TimeZone.getTimeZone("UTC"))
        hours("24")
    }

    @After
    fun tearDown() = TimeZone.setDefault(zone)

    @Test
    fun TheRest_IsDividedByTheSpeed() {
        assertEquals(TimeToEnd(3_600.0, null), timeToEnd(3_600.0, TWO_HOURS_S, 1.0, null, skipCredits = true))
        assertEquals(TimeToEnd(1_800.0, null), timeToEnd(3_600.0, TWO_HOURS_S, 2.0, null, skipCredits = true))
        assertEquals(TimeToEnd(1_500.0, 1_800.0), timeToEnd(3_600.0, TWO_HOURS_S, 2.0, 6_600.0, skipCredits = true))
        assertEquals(TimeToEnd(1_800.0, 1_500.0), timeToEnd(3_600.0, TWO_HOURS_S, 2.0, 6_600.0, skipCredits = false))
        // The credits run.
        assertEquals(TimeToEnd(600.0, null), timeToEnd(6_600.0, TWO_HOURS_S, 1.0, 6_600.0, skipCredits = true))
        // Past the end, as a file replaced since then has.
        assertEquals(TimeToEnd(600.0, null), timeToEnd(6_600.0, TWO_HOURS_S, 1.0, 9_000.0, skipCredits = true))
        assertNull(timeToEnd(0.0, 0.0, 1.0, null, skipCredits = true))
    }

    @Test
    fun IsInThePhonesFormat() {
        show()
        compose.onNodeWithText("Ends at 02:03").assertExists().assertHasNoClickAction()

        hours("12")
        playback = playback.copy(positionS = 3_600.0)
        compose.runOnIdle { reshown = true }

        compose.onNodeWithText("Ends at 1:03 AM").assertExists()
    }

    @Test
    fun ATap_SwitchesBetweenTheTwoTimes() {
        credits = TWO_HOURS_S - 480.0
        show()
        compose.onNodeWithText("Ends at 01:55").assertHasClickAction().performClick()

        assertEquals(false, skipCredits)
        compose.onNodeWithText("Ends at 02:03").performClick()
        compose.onNodeWithText("Ends at 01:55").assertExists()

        // Once they run there is one end left.
        playback = playback.copy(positionS = TWO_HOURS_S - 60.0)
        compose.onNodeWithText("Ends at 00:04").assertExists().assertHasNoClickAction()
    }

    @Test
    fun WhilePlaying_ItStaysPut_AndFollowsASeekAndTheSpeed() {
        now = start + 59_800
        show()
        compose.onNodeWithText("Ends at 02:03").assertExists()

        // The place comes a little later than the clock.
        now += 1_000
        playback = playback.copy(positionS = 0.5)
        compose.onNodeWithText("Ends at 02:03").assertExists()

        playback = playback.copy(positionS = 3_600.0)
        compose.onNodeWithText("Ends at 01:04").assertExists()
        speed = 2.0
        compose.onNodeWithText("Ends at 00:34").assertExists()
    }

    @Test
    fun WhilePaused_ItMovesOn() {
        playback = playback.copy(playing = false)
        show()
        compose.onNodeWithText("Ends at 02:03").assertExists()

        now += 60_000
        compose.mainClock.advanceTimeBy(60_000)

        compose.onNodeWithText("Ends at 02:04").assertExists()
    }

    @Test
    fun WithoutALength_ThereIsNoTime() {
        playback = playback.copy(durationS = 0.0)
        show()

        compose.onNodeWithText("Ends at", substring = true).assertDoesNotExist()
    }

    private var reshown by mutableStateOf(false)

    private fun show() {
        compose.setContent {
            CompositionLocalProvider(LocalNow provides { now }) {
                key(reshown) {
                    EndsAt(playback, speed, credits, skipCredits, onSkipCreditsChange = { skipCredits = it })
                }
            }
        }
        compose.waitForIdle()
    }

    private fun hours(format: String) {
        Settings.System.putString(RuntimeEnvironment.getApplication().contentResolver, Settings.System.TIME_12_24, format)
    }

    private companion object {
        const val TWO_HOURS_S = 7_200.0
    }
}
