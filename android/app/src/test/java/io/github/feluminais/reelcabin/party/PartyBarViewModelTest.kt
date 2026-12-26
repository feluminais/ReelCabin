package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyMember
import io.github.feluminais.reelcabin.net.PartySummary
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Before
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class PartyBarViewModelTest {
    private val main = UnconfinedTestDispatcher()

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        Dispatchers.resetMain()
    }

    @Test
    fun NoSession_NoBar() = runTest(main) {
        val world = World(this)

        assertNull(world.viewModel.bar.value)
    }

    @Test
    fun Host_BeforeStart_HasStart_AndTheControlButton() = runTest(main) {
        val world = World(this)

        world.viewModel.onWatchTogether(FILE_ID)
        runCurrent()

        val bar = checkNotNull(world.viewModel.bar.value)
        assertEquals("The Film", bar.title)
        assertTrue(bar.showStart)
        assertTrue(bar.canChangeControl)
        assertEquals(PartyControl.Anyone, bar.control)
        assertFalse(bar.showContinue)
        assertFalse(bar.showNextEpisode)
        assertEquals(listOf(PartyPerson("Phone", MemberState.Loading, isHost = true)), bar.people)
    }

    @Test
    fun Host_Start_SendsStart() = runTest(main) {
        val world = World(this)
        world.viewModel.onWatchTogether(FILE_ID)
        runCurrent()

        world.viewModel.onStart()
        runCurrent()

        assertEquals(PartyCommandKind.Start, world.parties.commands.single().kind)
    }

    @Test
    fun Host_ToggleControl_SwitchesToHostOnly() = runTest(main) {
        val world = World(this)
        world.viewModel.onWatchTogether(FILE_ID)
        runCurrent()

        world.viewModel.onToggleControl()
        runCurrent()

        assertEquals(PartyControl.HostOnly, world.viewModel.bar.value?.control)
    }

    @Test
    fun Guest_SeesTheControlAsText_AndNoHostButtons() = runTest(main) {
        val world = World(this)
        world.parties.openStartedRoom(control = PartyControl.HostOnly)

        world.viewModel.onJoin(FakeParties.ROOM_ID)
        runCurrent()

        val bar = checkNotNull(world.viewModel.bar.value)
        assertFalse(bar.canChangeControl)
        assertEquals(PartyControl.HostOnly, bar.control)
        assertFalse(bar.showStart)
        assertFalse(bar.showContinue)
        assertFalse(bar.showNextEpisode)
        assertEquals(listOf("Anna", "Phone"), bar.people.map { it.name })
    }

    @Test
    fun Guest_InAHold_SaysWhoEveryoneWaitsFor_WithoutContinue() = runTest(main) {
        val world = World(this)
        world.parties.openStartedRoom()
        world.viewModel.onJoin(FakeParties.ROOM_ID)
        runCurrent()

        world.parties.change { it.copy(playing = false, waitingFor = "Sam") }
        world.parties.raiseChanged()
        runCurrent()

        val bar = checkNotNull(world.viewModel.bar.value)
        assertEquals(PartyLine.WaitingFor("Sam"), bar.line)
        assertFalse(bar.showContinue)
    }

    @Test
    fun Host_InAHold_HasContinue() = runTest(main) {
        val world = World(this).hostOfAStartedRoom()

        world.parties.change { it.copy(playing = false, waitingFor = "Anna") }
        world.parties.raiseChanged()
        runCurrent()

        val bar = checkNotNull(world.viewModel.bar.value)
        assertTrue(bar.showContinue)
        assertEquals(PartyLine.WaitingFor("Anna"), bar.line)
        assertFalse(bar.showStart)
    }

    @Test
    fun Host_AtTheEnd_HasNextEpisode_OnlyWhenTheRoomCanMoveOn() = runTest(main) {
        val world = World(this).hostOfAStartedRoom()

        world.parties.change { it.copy(playing = false, ended = true, canMoveOn = false) }
        world.parties.raiseChanged()
        runCurrent()
        assertEquals(false, world.viewModel.bar.value?.showNextEpisode)

        world.parties.change { it.copy(canMoveOn = true) }
        world.parties.raiseChanged()
        runCurrent()
        assertEquals(true, world.viewModel.bar.value?.showNextEpisode)
    }

    @Test
    fun OutOfSync_SaysSo_AndHoldsTheRoomsButtons() = runTest(main) {
        val world = World(this).hostOfAStartedRoom()

        // The next status finds no server.
        world.parties.unreachable = true
        advanceTimeBy(PartyRules.statusEvery.inWholeMilliseconds + TICK_MS)
        runCurrent()

        val bar = checkNotNull(world.viewModel.bar.value)
        assertEquals(PartyLine.OutOfSync, bar.line)
        assertFalse(bar.inStep)
    }

    @Test
    fun Leave_EndsTheBar() = runTest(main) {
        val world = World(this).hostOfAStartedRoom()

        world.viewModel.onLeave()
        runCurrent()

        assertNull(world.viewModel.bar.value)
        assertTrue("leave" in world.parties.calls)
    }

    @Test
    fun Rooms_ListsOthersRooms_ButNotTheOneThisPhoneIsIn() = runTest(main) {
        val world = World(this)
        world.viewModel.showRooms(true)
        world.parties.others = listOf(PartySummary("r2", 40, 41, "Dune", "Sam", 2))
        world.parties.openStartedRoom()
        world.parties.raiseChanged()
        runCurrent()
        assertEquals(listOf("r2", FakeParties.ROOM_ID), world.viewModel.rooms.value.map { it.id })

        world.viewModel.onJoin(FakeParties.ROOM_ID)
        runCurrent()

        assertEquals(listOf(PartyRoomRow("r2", "Sam", "Dune", 2)), world.viewModel.rooms.value)
    }

    @Test
    fun Rooms_FetchOnlyWhileHomeIsVisible_AndRefreshOnReturn() = runTest(main) {
        val world = World(this)
        world.parties.openStartedRoom()
        world.parties.raiseChanged()
        runCurrent()
        assertFalse("list" in world.parties.calls)

        world.viewModel.showRooms(true)
        runCurrent()
        assertEquals(1, world.parties.calls.count { it == "list" })
        world.viewModel.showRooms(false)
        runCurrent()
        world.parties.raiseChanged()
        runCurrent()
        assertEquals(1, world.parties.calls.count { it == "list" })

        world.viewModel.showRooms(true)
        runCurrent()
        assertEquals(2, world.parties.calls.count { it == "list" })
    }

    @Test
    fun JoinOfARoomThatIsGone_SaysSo() = runTest(main) {
        val world = World(this)
        val event = async(start = CoroutineStart.UNDISPATCHED) { world.viewModel.events.first() }

        world.viewModel.onJoin("gone")
        runCurrent()

        assertEquals(PartyBarEvent.NotEntered(PartyProblem.Gone), event.await())
        assertNull(world.viewModel.bar.value)
    }

    private class World(val scope: TestScope) {
        val parties = FakeParties { T0 + scope.testScheduler.currentTime }
        val session = PartySession(
            parties,
            scope.backgroundScope,
            monotonicMs = { scope.testScheduler.currentTime },
            wallMs = { T0 + scope.testScheduler.currentTime },
            main = UnconfinedTestDispatcher(scope.testScheduler),
        )
        val viewModel = PartyBarViewModel(session, parties)

        /** This phone hosts a room it has started. */
        fun hostOfAStartedRoom(): World {
            viewModel.onWatchTogether(FILE_ID)
            scope.runCurrent()
            parties.change {
                it.copy(started = true, members = it.members + PartyMember(7, "Anna", MemberState.Ready, isHost = false))
            }
            parties.raiseChanged()
            scope.runCurrent()
            assertNotNull(viewModel.bar.value)
            return this
        }
    }

    private companion object {
        const val TICK_MS = 500L
    }
}
