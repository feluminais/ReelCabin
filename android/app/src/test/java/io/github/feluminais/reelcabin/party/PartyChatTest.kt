package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.Fixtures
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.PartyLines
import io.github.feluminais.reelcabin.net.PartyMessage
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.Serializable
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

// advanceTimeBy and runCurrent move the test's clock. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class PartyChatTest {
    /** Each case is a room whose chat is [server] when this phone comes in, and what its steps tell the phone. */
    @Serializable
    private data class Case(val name: String, val server: List<PartyMessage>, val steps: List<Step>)

    /** The server pushes [push], with [server] being its chat from then on. [shown] and [asked]: ids, and requests so far. */
    @Serializable
    private data class Step(val push: List<PartyMessage>, val shown: List<Long>, val asked: Int, val server: List<PartyMessage>? = null)

    @Serializable
    private data class Cases(val cases: List<Case>)

    @Test
    fun EverySharedCasePasses() = runTest {
        val all = ApiJson.decodeFromString<Cases>(Fixtures.file("party-chat/catching-up.json").readText()).cases
        for (case in all) {
            val service = Lines(case.server)
            val chat = opened(service, case.server.last().id)
            case.steps.forEachIndexed { i, step ->
                step.server?.let { service.lines = it }
                chat.take(PartyLines(FakeParties.ROOM_ID, step.push))
                runCurrent()
                assertEquals(step.shown, chat.ids(), "${case.name}, step $i")
                assertEquals(step.asked, service.asked, "${case.name}, step $i: requests")
            }
        }
    }

    @Test
    fun LostLines_AreAskedForOnceTheRoomIsAhead_AndAgainAfterAFailure() = runTest {
        val service = Lines(listOf(line(1)))
        val chat = opened(service, 1)
        service.lines = listOf(line(1), line(2))
        service.down = true

        // The line may still be on its way.
        chat.follow(room(2))
        runCurrent()
        assertEquals(1, service.asked)

        advanceTimeBy(1_000)
        chat.follow(room(2))
        runCurrent()
        assertEquals(2 to listOf(1L), service.asked to chat.ids())

        service.down = false
        repeat(12) {
            advanceTimeBy(500)
            chat.follow(room(2))
            runCurrent()
        }
        assertEquals(3 to listOf(1L, 2L), service.asked to chat.ids())
    }

    @Test
    fun OtherRooms_AndOldServers_HaveNoLinesHere() = runTest {
        val service = Lines(emptyList())
        val chat = opened(service, 0)
        assertNull(chat.state.value)
        assertEquals(0, service.asked)

        chat.take(PartyLines("another", listOf(line(1))))
        assertEquals(emptyList(), chat.ids())

        chat.take(PartyLines(FakeParties.ROOM_ID, listOf(line(1))))
        assertEquals(PartyChatState(FakeParties.ROOM_ID, 0, listOf(line(1))), chat.state.value)
        chat.close()
        assertNull(chat.state.value)
    }

    @Test
    fun Say_TellsWhatBecameOfIt() = runTest {
        val service = Lines(emptyList())
        val chat = opened(service, 0)

        assertEquals(SayOutcome.Said, chat.say(FakeParties.ROOM_ID, "Hi"))
        assertEquals(listOf("Hi"), chat.state.value?.lines?.map { it.text })

        val answers = mapOf(
            Outcome.Ok(null) to SayOutcome.NotSeated,
            Outcome.Err(AppError.Api(ApiErrorCode.BadRequest)) to SayOutcome.BadText,
            Outcome.Err(AppError.Api(ApiErrorCode.Busy)) to SayOutcome.TooFast,
            Outcome.Err(AppError.Unreachable()) to SayOutcome.Unreachable,
        )
        for ((answer, outcome) in answers) {
            service.answer = answer
            assertEquals(outcome, chat.say(FakeParties.ROOM_ID, "Hi"))
        }
    }

    private fun TestScope.opened(service: Lines, lastMessageId: Long): PartyChat {
        val chat = PartyChat(service, backgroundScope, monotonicMs = { testScheduler.currentTime })
        chat.open(room(lastMessageId))
        runCurrent()
        return chat
    }

    private fun PartyChat.ids(): List<Long> = state.value?.lines.orEmpty().map { it.id }

    private fun room(lastMessageId: Long) =
        FakeParties { T0 }.apply { openStartedRoom() }.room!!.copy(lastMessageId = lastMessageId)

    private fun line(id: Long) = PartyMessage(id, T0, "line $id")

    private class Lines(var lines: List<PartyMessage>) : PartyChatService {
        var asked = 0
        var down = false
        var answer: Outcome<PartyMessage?>? = null

        override suspend fun say(id: String, text: String): Outcome<PartyMessage?> =
            answer ?: Outcome.Ok(PartyMessage((lines.lastOrNull()?.id ?: 0) + 1, T0, text, ME, "Phone"))

        override suspend fun messages(id: String, after: Long): Outcome<List<PartyMessage>?> {
            asked++
            return if (down) Outcome.Err(AppError.Unreachable()) else Outcome.Ok(lines.filter { it.id > after })
        }
    }
}
