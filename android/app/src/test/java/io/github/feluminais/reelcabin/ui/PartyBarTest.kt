package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.ui.test.assertHasNoClickAction
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyMember
import io.github.feluminais.reelcabin.party.FILE_ID
import io.github.feluminais.reelcabin.party.FakeParties
import io.github.feluminais.reelcabin.party.PartyBarViewModel
import io.github.feluminais.reelcabin.party.PartyRules
import io.github.feluminais.reelcabin.party.PartySession
import io.github.feluminais.reelcabin.party.T0
import io.github.feluminais.reelcabin.ui.party.PartyBarView
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.cancelChildren
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** The watch-together bar on a real session, over a room service that answers at once on the test's clock. */
// UnconfinedTestDispatcher, runCurrent and advanceTimeBy are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class PartyBarTest {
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
    private val store = ViewModelStore()
    private val party = store.make { PartyBarViewModel(session, parties) }

    @After
    fun tearDown() {
        store.clear()
        scope.backgroundScope.coroutineContext.cancelChildren()
    }

    @Test
    fun NoRoom_NoBar() {
        show()

        compose.onNodeWithText(text(R.string.party_leave)).assertDoesNotExist()
    }

    @Test
    fun Host_BeforeStart_StartsTheRoom() {
        show()
        party.onWatchTogether(FILE_ID)
        settle()

        compose.onNodeWithText("The Film").assertExists()
        compose.onNodeWithText(text(R.string.party_person, "Phone", text(R.string.party_loading))).assertExists()
        compose.onNodeWithText(text(R.string.party_start)).performClick()
        settle()

        assertEquals(PartyCommandKind.Start, parties.commands.single().kind)
    }

    @Test
    fun Host_SwitchesWhoControlsPlayback() {
        show()
        party.onWatchTogether(FILE_ID)
        settle()

        compose.onNodeWithText(control(R.string.party_anyone)).performClick()
        settle()

        compose.onNodeWithText(control(R.string.party_host_only)).assertExists()
    }

    @Test
    fun Guest_SeesWhoControlsPlayback_WithoutHostButtons() {
        parties.openStartedRoom(control = PartyControl.HostOnly)
        show()
        party.onJoin(FakeParties.ROOM_ID)
        settle()

        compose.onNodeWithText(control(R.string.party_host_only)).assertHasNoClickAction()
        compose.onNodeWithText(text(R.string.party_start)).assertDoesNotExist()
        compose.onNodeWithText(text(R.string.party_continue)).assertDoesNotExist()
    }

    @Test
    fun Host_InAHold_SaysWhoEveryoneWaitsFor_AndContinues() {
        startedRoomHostedHere()
        parties.change { it.copy(playing = false, waitingFor = "Anna") }
        parties.raiseChanged()
        settle()

        compose.onNodeWithText(text(R.string.party_waiting_for, "Anna")).assertExists()
        compose.onNodeWithText(text(R.string.party_continue)).performClick()
        settle()

        assertEquals(PartyCommandKind.Continue, parties.commands.last().kind)
    }

    @Test
    fun OutOfSync_SaysSo_AndHoldsTheRoomsButtons() {
        startedRoomHostedHere()

        // The next status finds no server.
        parties.unreachable = true
        scope.advanceTimeBy(PartyRules.statusEvery.inWholeMilliseconds + TICK_MS)
        settle()

        compose.onNodeWithText(text(R.string.party_out_of_sync)).assertExists()
        compose.onNodeWithText(control(R.string.party_anyone)).assertIsNotEnabled()
    }

    @Test
    fun Leave_TakesTheBarAway() {
        startedRoomHostedHere()

        compose.onNodeWithText(text(R.string.party_leave)).performClick()
        settle()

        compose.onNodeWithText("The Film").assertDoesNotExist()
        assertTrue("leave" in parties.calls)
    }

    private fun startedRoomHostedHere() {
        show()
        party.onWatchTogether(FILE_ID)
        settle()
        parties.change {
            it.copy(started = true, members = it.members + PartyMember(7, "Anna", MemberState.Ready, isHost = false))
        }
        parties.raiseChanged()
        settle()
    }

    private fun control(who: Int) = text(R.string.party_control, text(who))

    // The session's work waits on the test's clock, then the screen draws what changed.
    private fun settle() {
        scope.runCurrent()
        compose.waitForIdle()
    }

    private fun show() {
        compose.setContent {
            val bar by party.bar.collectAsStateWithLifecycle()
            ReelCabinTheme { bar?.let { PartyBarView(it, party) } }
        }
    }

    private companion object {
        const val TICK_MS = 500L
    }
}
