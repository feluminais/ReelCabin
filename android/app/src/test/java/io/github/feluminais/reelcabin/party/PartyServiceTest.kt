package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommand
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyStatus
import io.github.feluminais.reelcabin.net.Routes
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.net.httpsServer
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.net.openEvents
import io.github.feluminais.reelcabin.net.ping
import io.github.feluminais.reelcabin.net.testApi
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Test
import kotlin.test.assertEquals

class PartyServiceTest {
    private val routes = Routes()
    private val server: MockWebServer = httpsServer().also { it.dispatcher = routes }

    @After
    fun stop() {
        server.shutdown()
    }

    @Test
    fun Routes_SendWhatTheServerReads() = runTest {
        val room = MockResponse().setBody(fixture("PartyState"))
        routes.on("parties") { MockResponse().setBody(fixtureList("PartySummary")) }
            .on("parties") { room }
            .on("parties/room-id/join") { room }
            .on("parties/room-id/command") { room }
            .on("parties/room-id/control") { room }
            .on("parties/room-id/status") { room }
            .on("parties/room-id/messages") { MockResponse().setBody(fixture("PartyMessage")) }
            .on("parties/room-id/messages") { MockResponse().setBody(fixtureList("PartyMessage")) }
            .on("parties/room-id/leave") { MockResponse().setResponseCode(NO_CONTENT) }
        val (service, _) = service()

        assertEquals("room-id", (service.list() as Outcome.Ok).value.single().id)
        assertEquals(12, (service.create(12) as Outcome.Ok).value?.fileId)
        service.join("room-id")
        service.command("room-id", PartyCommand(PartyCommandKind.Seek, 640.5, 5))
        service.setControl("room-id", PartyControl.HostOnly)
        service.report("room-id", PartyStatus(MemberState.Buffering, 12.5))
        assertEquals("Anna", (service.say("room-id", "Hi") as Outcome.Ok).value?.name)
        assertEquals(listOf(9L), (service.messages("room-id", 8) as Outcome.Ok).value?.map { it.id })
        assertEquals(Outcome.Ok(Unit), service.leave("room-id"))

        assertEquals("""{"fileId":12}""", routes.requests[1].body.readUtf8())
        assertEquals("POST", routes.last("parties/room-id/join").method)
        assertEquals("""{"kind":"Seek","positionS":640.5,"seq":5}""", routes.last("parties/room-id/command").body.readUtf8())
        assertEquals("PUT", routes.last("parties/room-id/control").method)
        assertEquals("""{"control":"HostOnly"}""", routes.last("parties/room-id/control").body.readUtf8())
        assertEquals("""{"state":"Buffering","positionS":12.5}""", routes.last("parties/room-id/status").body.readUtf8())
        val messages = routes.requests.filter { it.path.orEmpty().contains("/messages") }
        assertEquals("""{"text":"Hi"}""", messages.first().body.readUtf8())
        assertEquals("/api/v1/parties/room-id/messages?after=8", messages.last().path)
        assertEquals("POST", routes.last("parties/room-id/leave").method)
    }

    @Test
    fun NotFound_IsNull() = runTest {
        routes.on("parties/gone") { notFound() }.on("parties/gone/join") { notFound() }
            .on("parties/gone/messages") { notFound() }
        val (service, _) = service()

        assertEquals(Outcome.Ok(null), service.get("gone"))
        assertEquals(Outcome.Ok(null), service.join("gone"))
        assertEquals(Outcome.Ok(null), service.say("gone", "Hi"))
        assertEquals(Outcome.Ok(null), service.messages("gone", 0))
    }

    @Test
    fun PartyChanged_RaisesChanged() = runTest {
        routes.on("ping") { ping() }.on("events") { openEvents("event: party-changed\ndata: \n\n") }
        val (service, monitor) = service()
        val news = async(start = CoroutineStart.UNDISPATCHED) { service.news.first() }

        backgroundScope.launch { monitor.run() }

        assertEquals(PartyNews.Changed, news.await())
    }

    // The server sends a phone in the room its new state along, so no request follows. One this version can't read is
    // asked for instead.
    @Test
    fun PartyChanged_WithTheRoom_BringsItsState() = runTest {
        val state = fixture("PartyState").replace("\n", "").replace("\r", "")
        routes.on("ping") { ping() }
            .on("events") { openEvents("event: party-changed\ndata: $state\n\nevent: party-changed\ndata: {\"id\":7}\n\n") }
        val (service, monitor) = service()
        val news = async(start = CoroutineStart.UNDISPATCHED) { service.news.take(2).toList() }

        backgroundScope.launch { monitor.run() }

        val (first, second) = news.await()
        assertEquals("room-id", (first as PartyNews.State).room.id)
        assertEquals(PartyNews.Changed, second)
    }

    // Lines this version can't read are left out: the room's state says that some are missing.
    @Test
    fun PartyChat_BringsItsLines() = runTest {
        val lines = fixture("PartyLines").replace("\n", "").replace("\r", "")
        routes.on("ping") { ping() }
            .on("events") { openEvents("event: party-chat\ndata: {}\n\nevent: party-chat\ndata: $lines\n\n") }
        val (service, monitor) = service()
        val news = async(start = CoroutineStart.UNDISPATCHED) { service.news.first() }

        backgroundScope.launch { monitor.run() }

        val told = (news.await() as PartyNews.Lines).lines
        assertEquals("room-id" to listOf("Hi"), told.id to told.messages.map { it.text })
    }

    private fun TestScope.service(): Pair<RemotePartyService, ConnectionMonitor> {
        val api = testApi(backgroundScope, server.address, token = "device-token")
        val monitor = ConnectionMonitor(api, testScheduler.timeSource)
        return RemotePartyService(api, monitor, backgroundScope) to monitor
    }

    private companion object {
        const val NO_CONTENT = 204
    }
}
