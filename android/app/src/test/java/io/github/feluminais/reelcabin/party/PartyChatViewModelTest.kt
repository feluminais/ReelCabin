package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.net.ApiErrorCode
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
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
import kotlin.test.assertNull

// setMain, UnconfinedTestDispatcher, runCurrent and advanceTimeBy are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class PartyChatViewModelTest {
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
    fun Lines_AreTheRooms_AndGoWithIt() = runTest(main) {
        val world = World(this)
        assertNull(world.chat.view.value)
        world.join("Hi", "Back in a minute")
        world.hear("Anna paused", name = null)
        world.hear("Back")

        assertEquals(
            listOf("Anna opened the room", "Anna: Hi", "Anna: Back in a minute", "Anna paused", "Anna: Back"),
            world.view.lines.map { it.spoken },
        )
        assertEquals(listOf(false, true, false, false, true), world.view.lines.map { it.showsName })
        assertEquals(listOf(true, false, false, true, false), world.view.lines.map { it.isEvent })

        world.session.leave()
        runCurrent()
        assertNull(world.chat.view.value)
    }

    // A server from before the chat numbers no lines.
    @Test
    fun OlderServer_HasNoChat() = runTest(main) {
        val world = World(this)
        world.parties.openStartedRoom()
        world.session.join(FakeParties.ROOM_ID)
        runCurrent()

        assertNull(world.chat.view.value)
    }

    @Test
    fun Unread_CountsWhatOthersWrote_SinceTheChatWasInView() = runTest(main) {
        val world = World(this)
        world.join("Hi")
        assertEquals(0, world.view.unread)

        world.hear("Anna paused", name = null)
        world.hear("Back in a minute")
        world.hear("Mine from before", name = "Phone", from = ME)
        world.hear("Back")
        assertEquals(2, world.view.unread)

        world.chat.onChatShown(true)
        assertEquals(0, world.view.unread)
        world.hear("Ready?")
        assertEquals(0, world.view.unread)

        world.chat.onChatShown(false)
        assertEquals(0, world.view.unread)
        world.hear("Go")
        assertEquals(1, world.view.unread)
    }

    @Test
    fun Bubbles_AreTheNewestThree_ForAFewSeconds() = runTest(main) {
        val world = World(this)
        world.join("Hi")
        assertEquals(emptyList(), world.bubbles)

        world.hear("One")
        world.hear("Two")
        world.hear("Anna paused", name = null)
        world.hear("Phone resumed", name = null, from = ME)
        assertEquals(listOf("One", "Two", "Anna paused"), world.bubbles)

        advanceTimeBy(4_000)
        world.hear("Four")
        assertEquals(listOf("Two", "Anna paused", "Four"), world.bubbles)
        advanceTimeBy(3_000)
        assertEquals(listOf("Four"), world.bubbles)
        advanceTimeBy(4_000)
        assertEquals(emptyList(), world.bubbles)
    }

    @Test
    fun Bubbles_FollowTheLines_AndStayAwayWhileTheChatIsInView() = runTest(main) {
        val world = World(this)
        world.join()
        world.hear("Anna went to 10:00", name = null)
        world.hear("Anna went to 10:10", name = null, replaces = world.view.lines.last().id)
        assertEquals(listOf("Anna went to 10:10"), world.bubbles)

        world.chat.onChatShown(true)
        assertEquals(emptyList(), world.bubbles)
        world.hear("One")
        assertEquals(emptyList(), world.bubbles)
        world.chat.onChatShown(false)
        world.hear("Two")
        assertEquals(listOf("Two"), world.bubbles)
    }

    @Test
    fun Send_EmptiesTheBox_AndTheLineIsThere() = runTest(main) {
        val world = World(this)
        world.join()
        world.chat.onSend()
        world.chat.onDraftChange("  ")
        world.chat.onSend()
        assertEquals(0, world.parties.calls.count { it == "say" })

        world.chat.onDraftChange("Hello")
        world.chat.onSend()
        runCurrent()

        assertEquals("", world.view.draft)
        assertEquals(PartyChatLine(2, "Phone", "Hello", mine = true), world.view.lines.last())
        assertEquals(0 to emptyList(), world.view.unread to world.bubbles)
    }

    @Test
    fun Refused_TheTextComesBack_WithTheReason() = runTest(main) {
        val world = World(this)
        world.join()
        val reasons = mapOf(
            AppError.Api(ApiErrorCode.Busy) to SayOutcome.TooFast,
            AppError.Api(ApiErrorCode.BadRequest) to SayOutcome.BadText,
            AppError.Unreachable() to SayOutcome.Unreachable,
        )
        for ((refusal, reason) in reasons) {
            world.parties.refusal = refusal
            world.chat.onDraftChange("Hello")
            world.chat.onSend()
            runCurrent()
            assertEquals("Hello" to reason, world.view.draft to world.view.problem)
        }

        world.chat.onDraftChange("Hello!")
        assertNull(world.view.problem)
        world.chat.onDraftChange("a".repeat(600))
        assertEquals(500, world.view.draft.length)
    }

    private class World(val scope: TestScope) {
        val parties = FakeParties(::nowMs)
        val session = PartySession(
            parties,
            scope.backgroundScope,
            monotonicMs = { scope.testScheduler.currentTime },
            wallMs = ::nowMs,
            main = UnconfinedTestDispatcher(scope.testScheduler),
        )
        val chat = PartyChatViewModel(session)
        val view: PartyChatView get() = checkNotNull(chat.view.value)
        val bubbles: List<String> get() = view.bubbles.map { it.text }

        fun nowMs(): Long = T0 + scope.testScheduler.currentTime

        /** Joins Anna's room, where [saidBefore] was written before. */
        suspend fun join(vararg saidBefore: String) {
            parties.openStartedRoom()
            parties.write("Anna opened the room", from = HOST_SEAT)
            saidBefore.forEach { parties.write(it, name = "Anna") }
            assertNull(session.join(FakeParties.ROOM_ID))
            scope.runCurrent()
        }

        fun hear(text: String, name: String? = "Anna", from: Int = HOST_SEAT, replaces: Long? = null) {
            parties.write(text, name, from, replaces)
            scope.runCurrent()
        }
    }
}
