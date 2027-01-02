package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.Routes
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.net.httpsServer
import io.github.feluminais.reelcabin.net.testApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.time.LocalDate
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals
import kotlin.test.assertNull
import kotlin.test.assertSame

class LibraryCacheTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val servers = mutableListOf<MockWebServer>()

    @After
    fun stop() {
        servers.forEach(MockWebServer::shutdown)
    }

    @Test
    fun DiskCache_SurvivesARestart_WhenOffline() = runTest {
        val routes = Routes()
            .on("continue") { ok(fixtureList("ContinueItem")) }
            .on("recent") { ok(fixtureList("TitleCard")) }
            .on("upcoming") { ok(fixtureList("UpcomingEpisode")) }
            .on("titles") { ok(fixtureList("TitleCard")) }
            .on("titles/7") { ok(fixture("TitleDetailsView")) }
            .on("collections") { ok(fixtureList("CollectionView")) }
        val server = server(routes)
        val cacheDir = folder.newFolder("cache")

        val online = repository(server, LibraryCache(cacheDir))
        val expectedContinue = (online.continueWatching() as Outcome.Ok).value
        val expectedRecent = (online.recent() as Outcome.Ok).value
        val expectedUpcoming = (online.upcoming(DAY) as Outcome.Ok).value
        val expectedMovies = (online.titles(MediaKind.Movie) as Outcome.Ok).value
        val expectedShows = (online.titles(MediaKind.Show) as Outcome.Ok).value
        val expectedTitle = (online.title(7) as Outcome.Ok).value
        val expectedCollections = (online.collections() as Outcome.Ok).value

        // Simulate process restart while the server is unreachable.
        server.shutdown()
        val offline = repository(server, LibraryCache(cacheDir))

        assertEquals(Outcome.Ok(expectedContinue), offline.continueWatching())
        assertEquals(Outcome.Ok(expectedRecent), offline.recent())
        assertEquals(Outcome.Ok(expectedUpcoming), offline.upcoming(DAY))
        assertEquals(Outcome.Ok(expectedMovies), offline.titles(MediaKind.Movie))
        assertEquals(Outcome.Ok(expectedShows), offline.titles(MediaKind.Show))
        assertEquals(Outcome.Ok(expectedTitle), offline.title(7))
        assertEquals(Outcome.Ok(expectedCollections), offline.collections())
    }

    // A big library's lists are megabytes, and the server tells of every change in it.
    @Test
    fun AnUnchangedList_IsNotSentAgain_AlsoAfterARestart() = runTest {
        val routes = Routes().on("titles") { ok(fixtureList("TitleCard")).setHeader("ETag", TAG) }
        val server = server(routes)
        val cacheDir = folder.newFolder("cache-tag")
        val library = repository(server, LibraryCache(cacheDir))
        val first = (library.titles(MediaKind.Movie) as Outcome.Ok).value
        assertNull(routes.last("titles").getHeader("If-None-Match"))
        routes.replace("titles", { MockResponse().setResponseCode(304) })

        assertSame(first, (library.titles(MediaKind.Movie) as Outcome.Ok).value)
        assertEquals(TAG, routes.last("titles").getHeader("If-None-Match"))

        assertEquals(Outcome.Ok(first), repository(server, LibraryCache(cacheDir)).titles(MediaKind.Movie))
        assertEquals(TAG, routes.last("titles").getHeader("If-None-Match"))
    }

    @Test
    fun AListThatChanged_TakesTheOldOnesPlace_WithItsTag() = runTest {
        val routes = Routes()
            .on("recent") { ok(fixtureList("TitleCard")).setHeader("ETag", TAG) }
            .on("recent") { ok("[]") }
            .on("recent") { ok("[]") }
        val cacheDir = folder.newFolder("cache-newer")
        val server = server(routes)
        val library = repository(server, LibraryCache(cacheDir))
        library.recent()

        assertEquals(Outcome.Ok(emptyList()), library.recent())

        // That server gave the new list no tag, so the old one's would be a lie about it.
        repository(server, LibraryCache(cacheDir)).recent()
        assertNull(routes.last("recent").getHeader("If-None-Match"))
    }

    @Test
    fun OfflineSearch_MatchesCachedMoviesAndShows() = runTest {
        val routes = Routes().on("titles") { ok(fixtureList("TitleCard")) }
        val server = server(routes)
        val cacheDir = folder.newFolder("cache-search")
        val online = repository(server, LibraryCache(cacheDir))
        online.titles(MediaKind.Movie)

        server.shutdown()
        val offline = repository(server, LibraryCache(cacheDir))
        val hits = (offline.search("hea") as Outcome.Ok).value

        assertEquals(listOf("Heat"), hits.map { it.name })
    }

    @Test
    fun OfflineTitle_FallsBackToSavedDownloadDetails() = runTest {
        val server = server(Routes())
        server.shutdown()
        val saved = title(99)
        val offline = repository(server, LibraryCache(folder.newFolder("cache-dl")), savedTitle = { if (it == 99) saved else null })

        assertEquals(Outcome.Ok(saved), offline.title(99))
    }

    @Test
    fun Clear_RemovesPersistedCache() = runTest {
        val routes = Routes().on("recent") { ok(fixtureList("TitleCard")) }
        val server = server(routes)
        val cacheDir = folder.newFolder("cache-clear")
        val cache = LibraryCache(cacheDir)
        repository(server, cache).recent()

        cache.clear()

        assertNull(LibraryCache(cacheDir).recent.read())
    }

    @Test
    fun TitlesOpenedLongAgo_LeaveThePhone_OnceItKeepsTooMany() = runTest {
        val cacheDir = folder.newFolder("cache-many")
        val cache = LibraryCache(cacheDir, mostTitles = 2)
        for (id in 1..2) {
            cache.saveTitle(title(id))
            cacheDir.resolve("titles/$id.json").setLastModified(id * 1000L)
        }
        cache.saveTitle(title(1)) // read again, so title 2 is the one opened longest ago

        cache.saveTitle(title(3))

        val kept = LibraryCache(cacheDir)
        assertEquals(listOf(1, 3), (1..3).filter { kept.title(it) != null })
    }

    @Test
    fun FolderIn_IsScopedPerServerAndAccount() {
        val root = folder.root
        val anna = LibraryCache.folderIn(root, "ab12cd", "Anna")

        assertEquals(anna, LibraryCache.folderIn(root, "AB12CD", "Anna"))
        assertNotEquals(anna, LibraryCache.folderIn(root, "ab12cd", "Ben"))
        assertNotEquals(anna, LibraryCache.folderIn(root, "ab12ce", "Anna"))
    }

    private fun TestScope.repository(
        server: MockWebServer,
        cache: LibraryCache,
        savedTitle: (Int) -> TitleDetailsView? = { null },
    ): LibraryRepository {
        val api = testApi(backgroundScope, server.address, token = "device-token")
        return LibraryRepository(
            api,
            ConnectionMonitor(api, testScheduler.timeSource),
            backgroundScope,
            cache = cache,
            savedTitle = savedTitle,
        )
    }

    private fun server(routes: Routes): MockWebServer = httpsServer().also {
        it.dispatcher = routes
        servers += it
    }

    private fun title(id: Int) = TitleDetailsView(
        titleId = id,
        kind = TitleKind.Movie,
        name = "Film $id",
        offline = false,
        hidden = false,
        missing = false,
        seasons = emptyList(),
        files = emptyList(),
    )

    private fun ok(body: String) = MockResponse().setBody(body)

    private companion object {
        const val TAG = "W/\"5f2c\""
        val DAY: LocalDate = LocalDate.of(2026, 12, 8)
    }
}
