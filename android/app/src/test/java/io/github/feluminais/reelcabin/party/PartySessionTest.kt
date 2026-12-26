package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.library.PlayerChoice
import io.github.feluminais.reelcabin.library.Preferences
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.math.abs
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertSame
import kotlin.test.assertTrue

// advanceTimeBy and runCurrent move the test's clock, which every tick runs on. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class PartySessionTest {
    @get:Rule
    val folder = TemporaryFolder()

    @Test
    fun LateJoiner_StartsAtTheExpectedPosition() = runTest {
        val world = World(this)
        world.parties.openStartedRoom(startS = 100.0, startedAgoMs = 10_000)

        assertNull(world.session.join(FakeParties.ROOM_ID))

        assertEquals(PartyOpen(TITLE_ID, FILE_ID), world.session.opens.first())
        assertTrue(world.session.attach(FILE_ID, world.player))
        assertEquals(PartyStart(110.0, paused = false), world.session.startFor(world.player))
    }

    // The room's news moves the player by itself: no tick comes, and with the state sent along nothing is asked either.
    @Test
    fun RoomChange_MovesThePlayer_WithoutATick() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(1)
        world.parties.hostPauses()
        world.parties.pushState()
        runCurrent()

        assertEquals(listOf("pause"), world.player.commands)
        assertFalse("get" in world.parties.calls)

        // An older server sends no state. The session asks, and moves the player as soon.
        world.parties.change { it.copy(playing = true, atMs = world.wallMs()) }
        world.parties.raiseChanged()
        runCurrent()

        assertEquals(listOf("pause", "play"), world.player.commands)
        assertTrue("get" in world.parties.calls)
    }

    // What was said before is there, a line that comes by itself needs no request, and one that got lost is caught up with.
    @Test
    fun Chat_ComesWithTheRoom_AndGoesWithIt() = runTest {
        val world = World(this)
        world.parties.openStartedRoom()
        world.parties.write("Anna opened the room")
        assertNull(world.session.join(FakeParties.ROOM_ID))
        runCurrent()

        world.parties.write("Hi", name = "Anna")
        runCurrent()
        assertEquals(SayOutcome.Said, world.session.say("Hello"))
        assertEquals(listOf("Anna opened the room", "Hi", "Hello"), world.said())
        assertEquals(1, world.parties.calls.count { it == "messages" })

        world.parties.write("Can you hear me?", name = "Anna", told = false)
        world.ticks(2 * STATUS_TICKS)
        assertEquals("Can you hear me?", world.said().last())

        world.session.leave()
        assertNull(world.session.chat.state.value)
        assertEquals(SayOutcome.NotSeated, world.session.say("Hello"))
    }

    @Test
    fun Say_OutOfSync_IsUnreachable() = runTest {
        val world = World(this).joinedStartedRoom()
        world.parties.unreachable = true
        world.ticks(STATUS_TICKS)

        assertEquals(SayOutcome.Unreachable, world.session.say("Hello"))
        assertFalse("say" in world.parties.calls)
    }

    @Test
    fun PushedState_OlderThanTheKnownOne_IsIgnored() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(1)
        val before = checkNotNull(world.parties.room)
        world.parties.hostPauses()
        world.parties.pushState()
        runCurrent()

        world.parties.pushState(before)
        runCurrent()

        assertEquals(false, world.session.state.value?.room?.playing)
        assertEquals(listOf("pause"), world.player.commands)
    }

    @Test
    fun RoomGone_EndsTheSession() = runTest {
        val world = World(this).joinedStartedRoom()

        world.parties.room = null
        world.parties.raiseChanged()
        runCurrent()

        assertNull(world.session.state.value)
        assertNull(world.session.followed.value)
        assertFalse("leave" in world.parties.calls)
        assertFalse(world.player.closed)

        // Nothing more goes to the player or the server.
        val calls = world.parties.calls.size
        world.ticks(STATUS_TICKS)
        assertEquals(calls, world.parties.calls.size)
        assertEquals(emptyList(), world.player.commands)
    }

    @Test
    fun Blocked_PausesAndLeavesTheRoom_AndCannotRejoin() = runTest {
        val world = World(this).joinedStartedRoom()
        world.parties.change { it.copy(blocked = true) }
        world.parties.raiseChanged()
        runCurrent()

        assertEquals(listOf("pause"), world.player.commands)
        assertNull(world.session.state.value)
        assertNull(world.session.followed.value)
        assertEquals(Unit, world.session.blocked.first())
        assertEquals(PartyProblem.Blocked, world.session.join(FakeParties.ROOM_ID))
        assertNull(world.session.state.value)
    }

    @Test
    fun Unreachable_IsOutOfSync_ThenRejoins() = runTest {
        val world = World(this).joinedStartedRoom()
        world.parties.unreachable = true

        // The first status finds no server.
        world.ticks(STATUS_TICKS)
        assertEquals(true, world.session.state.value?.outOfSync)

        // Meanwhile the host pauses: the player is left alone, and each tick asks to join again.
        world.parties.hostPauses()
        val joins = world.parties.calls.count { it == "join" }
        world.ticks(4)
        assertEquals(emptyList(), world.player.commands)
        assertEquals(joins + 4, world.parties.calls.count { it == "join" })

        world.parties.unreachable = false
        world.ticks(1)
        assertEquals(false, world.session.state.value?.outOfSync)
        assertEquals(false, world.session.state.value?.room?.playing)

        // The room paused at 112 s. The player ran on alone to 114.5 s, so it goes back there too.
        assertEquals(listOf("seek 112.0", "pause"), world.player.commands)
    }

    @Test
    fun Backgrounded15s_Leaves() = runTest {
        val world = World(this).joinedStartedRoom()

        world.session.onBackground()
        world.ticks(29)
        assertNotNull(world.session.state.value)
        val reports = world.parties.reports.size
        assertTrue(reports > 0)

        world.ticks(1)

        assertNull(world.session.state.value)
        assertTrue("leave" in world.parties.calls)
        // Out of sight, the player waits for the viewer, as it does when the phone is locked alone.
        assertEquals("pause", world.player.commands.last())
        world.ticks(STATUS_TICKS * 2)
        assertEquals(reports, world.parties.reports.size)
    }

    @Test
    fun AsleepPast15s_LeavesOnWaking() = runTest {
        val world = World(this).joinedStartedRoom()

        world.session.onBackground()
        // Deep sleep: the clock moves on, the timer doesn't run.
        world.sleptMs += 20_000
        world.session.onForeground()
        runCurrent()

        assertNull(world.session.state.value)
        assertTrue("leave" in world.parties.calls)
        assertEquals("pause", world.player.commands.last())
    }

    @Test
    fun AsleepBriefly_Stays() = runTest {
        val world = World(this).joinedStartedRoom()

        world.session.onBackground()
        world.sleptMs += 10_000
        world.session.onForeground()
        world.ticks(STATUS_TICKS * 10)

        assertNotNull(world.session.state.value)
        assertFalse("leave" in world.parties.calls)
    }

    @Test
    fun OpenedAtTheEnd_GoesToTheRoom() = runTest {
        val world = World(this)
        assertNull(world.session.start(FILE_ID))
        world.session.opens.first()
        assertTrue(world.session.attach(FILE_ID, world.player))
        world.player.load(HOUR_S - 1, playing = false)
        world.player.ended()

        world.ticks(2)

        assertEquals("seek 0.0", world.player.commands.first())
        assertTrue(world.parties.commands.isEmpty())
    }

    // A stream cut short reads to the player as the end of the file.
    @Test
    fun EndedFarFromTheRoom_GoesBackToTheRoom() = runTest {
        val world = World(this)
        assertNull(world.session.start(FILE_ID))
        world.session.opens.first()
        assertTrue(world.session.attach(FILE_ID, world.player))
        world.player.load(0.0, playing = false)
        world.ticks(2)

        world.player.ended()
        world.ticks(2)

        assertEquals(listOf("seek 0.0"), world.player.commands)
        assertTrue(world.parties.commands.isEmpty())
    }

    // The press moves the player at once. The room, as this phone knows it, still plays, and must not start it again.
    @Test
    fun Press_MovesThePlayer_BeforeTheRoomAnswers() = runTest {
        val world = World(this).joinedStartedRoom()
        val answer = CompletableDeferred<Unit>()
        world.parties.way = answer::await

        world.session.press(PartyCommandKind.Pause)
        assertEquals(listOf("pause"), world.player.commands)
        world.ticks(2)
        assertEquals(listOf("pause"), world.player.commands)
        assertEquals(true, world.parties.room?.playing)

        answer.complete(Unit)
        world.ticks(1)
        assertEquals(false, world.parties.room?.playing)
        assertEquals(listOf("pause"), world.player.commands)
    }

    // Somebody else's pause reached the room first, so it refuses a seek that knew nothing of it.
    @Test
    fun PressThatCameSecond_EndsWhereTheRoomIs() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(1)
        world.parties.way = { world.parties.hostPauses() }

        world.session.press(PartyCommandKind.Seek, 900.0)
        runCurrent()

        assertEquals(listOf("seek 900.0", "seek 110.5", "pause"), world.player.commands)
        assertEquals(false, world.session.state.value?.room?.playing)
    }

    // Dragging along the seek bar: the room gets the first place and the last, not each one between.
    @Test
    fun ManyPressesInARow_SendTheLastPlaceAlone() = runTest {
        val world = World(this).joinedStartedRoom()
        val answer = CompletableDeferred<Unit>()
        world.parties.way = answer::await
        world.session.press(PartyCommandKind.Seek, 100.0)
        runCurrent()

        (2..9).forEach { world.session.press(PartyCommandKind.Seek, it * 100.0) }
        world.session.press(PartyCommandKind.Pause)
        answer.complete(Unit)
        runCurrent()

        assertEquals(listOf(100.0, 900.0, null), world.parties.commands.map { it.positionS })
        assertEquals(PartyCommandKind.Pause, world.parties.commands.last().kind)
        assertEquals(900.0, world.parties.room?.positionS)
    }

    @Test
    fun HostInControl_GuestCantSteer_AndAPressDoesNothing() = runTest {
        val world = World(this).joinedStartedRoom(PartyControl.HostOnly)
        runCurrent()
        assertFalse(world.session.canSteer.value)

        world.session.press(PartyCommandKind.Pause)
        world.session.press(PartyCommandKind.Seek, 900.0)
        runCurrent()

        assertEquals(emptyList(), world.player.commands)
        assertTrue(world.parties.commands.isEmpty())
        assertEquals(PartyNotice.HostOnly, world.session.state.value?.notice)
    }

    // The player is the person's own while the server is out of reach.
    @Test
    fun OutOfReach_APressMovesThePlayerAlone() = runTest {
        val world = World(this).joinedStartedRoom(PartyControl.HostOnly)
        world.parties.unreachable = true
        world.ticks(STATUS_TICKS)
        assertTrue(world.session.canSteer.value)

        world.session.press(PartyCommandKind.Pause)
        world.ticks(2)

        assertEquals(listOf("pause"), world.player.commands)
        assertTrue(world.parties.commands.isEmpty())
    }

    @Test
    fun SmallDrift_IsClosedBySpeedAlone() = runTest {
        val world = World(this).joinedStartedRoom()
        world.player.load(world.player.state.value.positionS - 0.8, playing = true)

        world.ticks(4)
        assertEquals(listOf(1.05), world.player.speeds)

        world.ticks(80)
        assertEquals(listOf(1.05, 1.0), world.player.speeds)
        assertEquals(emptyList(), world.player.commands)
    }

    @Test
    fun LeavingTheRoom_PutsTheSpeedBack() = runTest {
        val world = World(this).joinedStartedRoom()
        world.player.load(world.player.state.value.positionS - 0.8, playing = true)
        world.ticks(4)

        world.session.leave()

        assertEquals(listOf(1.05, 1.0), world.player.speeds)
    }

    @Test
    fun ShortOfData_IsReportedAtOnce() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(1)

        world.player.starve()
        runCurrent()

        assertEquals(MemberState.Buffering, world.parties.reports.last().state)
    }

    @Test
    fun InStep_TheBufferIsNeverRead() = runTest {
        val world = World(this).joinedStartedRoom()

        world.ticks(80)

        assertEquals(0, world.player.statsReads.get())
    }

    // The room waits until this player has read some way ahead, which only the player can say.
    @Test
    fun ARoomThatWaitsForThisPhone_GoesOnOnceItHasReadAhead() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(1)
        world.player.bufferedS = 0.0
        world.player.starve()
        runCurrent()
        world.parties.change { it.copy(playing = false, waitingFor = "Phone") }
        world.parties.raiseChanged()

        world.player.bufferedS = 1.0
        world.ticks(1)
        assertEquals(MemberState.Buffering, world.parties.reports.last().state)

        world.player.bufferedS = 8.0
        world.ticks(1)
        assertEquals(MemberState.Ready, world.parties.reports.last().state)
    }

    @Test
    fun PersonSkipsToTheEnd_MovesTheRoom() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(2)

        world.session.press(PartyCommandKind.Seek, HOUR_S)
        world.player.ended()
        world.ticks(STATUS_TICKS)

        assertEquals(HOUR_S, world.parties.commands.single().positionS)
        assertEquals(listOf("seek $HOUR_S"), world.player.commands)
        assertSame(world.player, world.session.endedWithRoom.value)
    }

    // A stream cut short keeps the place it got to: no jump, and the room nowhere near the end.
    @Test
    fun CutStreamEnd_UnderAnyone_IsRewound() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(2)

        world.player.ended()
        world.ticks(STATUS_TICKS)

        world.assertSentBackToTheRoom()
        assertFalse(world.parties.commands.any { it.kind == PartyCommandKind.Pause }, "${world.parties.commands}")
    }

    // The place seen before the file closed says nothing about where the player opens again: an end there is no person's
    // skip, and the room never hears of it.
    @Test
    fun ReopenedAtTheEnd_GoesBackToTheRoom() = runTest {
        val world = World(this).joinedStartedRoom()
        world.ticks(2)
        world.player.unload()
        world.ticks(2)

        world.player.load(HOUR_S, playing = false)
        world.player.ended()
        world.ticks(STATUS_TICKS)

        world.assertSentBackToTheRoom()
    }

    @Test
    fun PlayerAtTheEnd_WithTheRoom_IsLeftThere() = runTest {
        val world = World(this)
        world.parties.openStartedRoom(startS = HOUR_S - 12, startedAgoMs = 10_000)
        assertNull(world.session.join(FakeParties.ROOM_ID))
        world.session.opens.first()
        assertTrue(world.session.attach(FILE_ID, world.player))
        world.player.load(HOUR_S - 2, playing = true)
        world.ticks(1)
        world.player.ended()

        world.ticks(STATUS_TICKS)

        assertEquals(emptyList(), world.player.commands)
    }

    @Test
    fun BackWithin15s_Stays() = runTest {
        val world = World(this).joinedStartedRoom()

        world.session.onBackground()
        world.ticks(20)
        world.session.onForeground()
        world.ticks(20)

        assertNotNull(world.session.state.value)
        assertFalse("leave" in world.parties.calls)
    }

    @Test
    fun ExternalPlayerSetting_StillUsesTheBuiltInPlayer() = runTest {
        val preferences = Preferences(folder.newFile("preferences.json"), StandardTestDispatcher(testScheduler))
        assertEquals(Outcome.Ok(Unit), preferences.setAnotherPlayer("org.videolan.vlc"))
        val world = World(this)

        assertNull(world.session.start(FILE_ID))

        // The room's file goes to the built-in player, which opens paused at the room's start.
        assertEquals(PartyOpen(TITLE_ID, FILE_ID), world.session.opens.first())
        assertTrue(world.session.attach(FILE_ID, world.player))
        assertEquals(PartyStart(0.0, paused = true), world.session.startFor(world.player))
        assertEquals(Outcome.Ok(PlayerChoice.AnotherPlayer), preferences.player())
    }

    @Test
    fun PlayerClosed_Leaves() = runTest {
        val world = World(this).joinedStartedRoom()

        world.session.detach(world.player)
        runCurrent()

        assertNull(world.session.state.value)
        assertTrue("leave" in world.parties.calls)
    }

    @Test
    fun NextEpisode_OpensTheNewFile_AndTheOldPlayerClosingStays() = runTest {
        val world = World(this).joinedStartedRoom()

        world.parties.change { it.copy(fileId = NEXT_FILE_ID, started = false, playing = false, positionS = 0.0, atMs = world.wallMs()) }
        world.parties.raiseChanged()
        world.ticks(1)

        assertEquals(PartyOpen(TITLE_ID, NEXT_FILE_ID), world.session.opens.first())
        world.session.detach(world.player)
        runCurrent()
        assertNotNull(world.session.state.value)
        val next = ClockPlayer { testScheduler.currentTime }
        assertTrue(world.session.attach(NEXT_FILE_ID, next))
        assertEquals(PartyStart(0.0, paused = true), world.session.startFor(next))
        assertFalse("leave" in world.parties.calls)
    }

    @Test
    fun Status_GoesOutEveryTwoSeconds_AndOnAChange() = runTest {
        val world = World(this).joinedStartedRoom()
        val first = world.parties.reports.size

        world.ticks(STATUS_TICKS)

        assertEquals(first + 1, world.parties.reports.size)
        assertEquals(MemberState.Playing, world.parties.reports.last().state)
    }

    private inner class World(val scope: TestScope) {
        /** Time the phone spent in deep sleep: its clock counts it, timers don't. */
        var sleptMs = 0L
        val parties = FakeParties(::wallMs)
        val player = ClockPlayer { scope.testScheduler.currentTime }
        val session = PartySession(
            parties,
            scope.backgroundScope,
            monotonicMs = { scope.testScheduler.currentTime + sleptMs },
            wallMs = ::wallMs,
            main = StandardTestDispatcher(scope.testScheduler),
        )

        init {
            // The session starts listening for changes.
            scope.runCurrent()
        }

        fun wallMs(): Long = T0 + scope.testScheduler.currentTime

        /** Joins a room the host started 10 s ago at 100 s, so it is at 110 s now, with the player playing from there. */
        suspend fun joinedStartedRoom(control: PartyControl = PartyControl.Anyone): World {
            parties.openStartedRoom(control = control)
            assertNull(session.join(FakeParties.ROOM_ID))
            session.opens.first()
            assertTrue(session.attach(FILE_ID, player))
            val start = checkNotNull(session.startFor(player))
            player.load(start.startS, playing = !start.paused)
            return this
        }

        fun said(): List<String> = session.chat.state.value?.lines.orEmpty().map { it.text }

        /** The player was sought back to where the room is, and the room stayed there. */
        fun assertSentBackToTheRoom() {
            val roomS = parties.expectedS(checkNotNull(parties.room))
            val seeks = player.commands.filter { it.startsWith("seek ") }.map { it.removePrefix("seek ").toDouble() }
            assertTrue(seeks.any { abs(it - roomS) < SEEK_SLACK_S }, "room at $roomS, player: ${player.commands}")
            assertFalse(parties.commands.any { it.kind == PartyCommandKind.Seek }, "${parties.commands}")
        }

        /** Lets [count] ticks run, the player running on with the clock up to each. */
        fun ticks(count: Int) {
            repeat(count) {
                player.runTo(scope.testScheduler.currentTime + TICK_MS)
                scope.advanceTimeBy(TICK_MS)
                scope.runCurrent()
            }
        }
    }

    private companion object {
        const val TICK_MS = 500L
        const val STATUS_TICKS = 4

        // How far the room runs on over the ticks after the player is sent back.
        const val SEEK_SLACK_S = 3.0
        const val NEXT_FILE_ID = 13
    }
}
