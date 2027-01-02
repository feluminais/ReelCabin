package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.Routes
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.net.httpsServer
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.net.openEvents
import io.github.feluminais.reelcabin.net.ping
import io.github.feluminais.reelcabin.net.testApi
import io.github.feluminais.reelcabin.net.unauthorized
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse

class LibraryRepositoryTest {
    private val servers = mutableListOf<MockWebServer>()
    private val routes = Routes()

    @After
    fun stop() {
        servers.forEach(MockWebServer::shutdown)
    }

    @Test
    fun ContinueWatching_AsksForARow_AndDecodes() = runTest {
        routes.on("continue") { ok(fixtureList("ContinueItem")) }

        val item = repository().continueWatching().value().single()

        assertEquals("/api/v1/continue?limit=20", routes.last("continue").path)
        assertEquals(12, item.fileId)
        assertEquals("The Wire", item.titleName)
        assertEquals("S01E02", item.episodeLabel)
    }

    @Test
    fun Recent_AsksForARow_AndDecodes() = runTest {
        routes.on("recent") { ok(fixtureList("TitleCard")) }

        val card = repository().recent().value().single()

        assertEquals("/api/v1/recent?limit=20", routes.last("recent").path)
        assertEquals("Heat", card.name)
        assertEquals("/heat.jpg", card.posterPath)
    }

    @Test
    fun Titles_AsksForTheKind_AndDecodes() = runTest {
        routes.on("titles") { ok(fixtureList("TitleCard")) }
        val library = repository()

        assertEquals(TitleKind.Movie, library.titles(MediaKind.Movie).value().single().kind)
        assertEquals("/api/v1/titles?kind=Movie", routes.last("titles").path)

        library.titles(MediaKind.Show)
        assertEquals("/api/v1/titles?kind=Show", routes.last("titles").path)
    }

    @Test
    fun Title_ReadsTheTitle_AndOneThatIsGoneIsNull() = runTest {
        routes.on("titles/7") { ok(fixture("TitleDetailsView")) }.on("titles/8") { notFound() }
        val library = repository()

        val title = checkNotNull(library.title(7).value())
        assertEquals("The Wire", title.name)
        assertEquals(12, title.seasons.single().episodes.single().fileId)

        assertEquals(Outcome.Ok(null), library.title(8))
    }

    @Test
    fun Similar_AsksForARow_AndAServerWithoutItHasNone() = runTest {
        routes.on("titles/7/similar") { ok(fixtureList("TitleCard")) }.on("titles/8/similar") { notFound() }
        val library = repository()

        assertEquals("Heat", library.similar(7).value().single().name)
        assertEquals("/api/v1/titles/7/similar?limit=20", routes.last("titles/7/similar").path)
        assertEquals(Outcome.Ok(emptyList()), library.similar(8))
    }

    @Test
    fun Search_AsksTheLibrary_AndBlankAsksNothing() = runTest {
        routes.on("search/local") { ok(fixtureList("TitleCard")) }
        val library = repository()

        assertEquals(listOf(SearchHit(7, TitleKind.Movie, "Heat", 1995, "/heat.jpg")), library.search(" the heat ").value())
        assertEquals("/api/v1/search/local?q=the+heat&limit=50", routes.last("search/local").path)

        assertEquals(Outcome.Ok(emptyList()), library.search("  "))
        assertEquals(1, routes.count("search/local"))
    }

    @Test
    fun Next_ReadsTheFile_AndATitleThatIsGoneHasNone() = runTest {
        routes.on("titles/7/next") { ok(fixture("NextReply")) }.on("titles/8/next") { notFound() }
        val library = repository()

        assertEquals(Outcome.Ok(12), library.next(7))
        assertEquals(Outcome.Ok(null), library.next(8))
    }

    @Test
    fun SetWatched_PutsTheMark() = runTest {
        routes.on("files/12/watched") { MockResponse().setResponseCode(204) }

        assertEquals(Outcome.Ok(Unit), repository().setWatched(12, watched = true))

        val put = routes.last("files/12/watched")
        assertEquals("PUT", put.method)
        assertEquals("""{"watched":true}""", put.body.readUtf8())
    }

    @Test
    fun LibraryChanged_RaisesChanged() = runTest {
        routes.on("ping") { ping() }.on("events") { openEvents("event: library-changed\ndata: \n\n") }
        val (library, monitor) = connected()
        val changed = async(start = CoroutineStart.UNDISPATCHED) { library.changed.first() }

        backgroundScope.launch { monitor.run() }

        changed.await()
    }

    // The place a film saves every 10 s comes back as a change, and the pages under the player would all reload for it.
    @OptIn(ExperimentalCoroutinesApi::class)
    @Test
    fun LibraryChanged_WaitsUntilThePlayerIsClosed() = runTest {
        routes.on("ping") { ping() }.on("events") { openEvents("event: library-changed\ndata: \n\n") }
        val (library, monitor) = connected()
        library.playerOpened()
        library.playerOpened()
        val heard = async(start = CoroutineStart.UNDISPATCHED) { monitor.events.first() }
        val changed = async(start = CoroutineStart.UNDISPATCHED) { library.changed.first() }

        backgroundScope.launch { monitor.run() }
        heard.await()
        library.playerClosed()
        runCurrent()
        assertFalse(changed.isCompleted)

        library.playerClosed()
        changed.await()
    }

    // Whatever changed while the link was down went unheard, even when the drop was tried again at once.
    @Test
    fun ConnectionComesBack_RaisesChanged() = runTest {
        routes.on("ping") { ping() }
            .on("events") { openEvents().setBody("") }
            .on("events") { openEvents() }
        val (library, monitor) = connected()
        val changed = async(start = CoroutineStart.UNDISPATCHED) { library.changed.first() }

        backgroundScope.launch { monitor.run() }

        changed.await()
        assertEquals(2, routes.count("events"))
    }

    @Test
    fun Unreachable_KeepsTheLastAnswer() = runTest {
        val server = server()
        routes.on("recent") { ok(fixtureList("TitleCard")) }
        val library = repository(server)
        val first = library.recent()

        server.shutdown()

        assertEquals(first, library.recent())
        assertEquals(Outcome.Err(AppError.Unreachable(nothingListens = true)), library.continueWatching())
    }

    @Test
    fun SignedOutReply_TellsTheMonitor() = runTest {
        routes.on("recent") { unauthorized() }
        val (library, monitor) = connected()

        assertEquals(Outcome.Err(AppError.SignedOut), library.recent())
        assertEquals(ConnectionState.SignedOut, monitor.state.value)
    }

    private fun TestScope.repository(server: MockWebServer = server()): LibraryRepository {
        val api = testApi(backgroundScope, server.address, token = "device-token")
        return LibraryRepository(api, ConnectionMonitor(api, testScheduler.timeSource), backgroundScope)
    }

    private fun TestScope.connected(): Pair<LibraryRepository, ConnectionMonitor> {
        val api = testApi(backgroundScope, server().address, token = "device-token")
        val monitor = ConnectionMonitor(api, testScheduler.timeSource)
        return LibraryRepository(api, monitor, backgroundScope) to monitor
    }

    private fun server(): MockWebServer = httpsServer().also {
        it.dispatcher = routes
        servers += it
    }

    private fun ok(body: String) = MockResponse().setBody(body)

    private fun <T> Outcome<T>.value(): T = (this as Outcome.Ok).value
}
