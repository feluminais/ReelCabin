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
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals
import kotlin.test.assertNull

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
            .on("titles") { ok(fixtureList("TitleCard")) }
            .on("titles/7") { ok(fixture("TitleDetailsView")) }
            .on("collections") { ok(fixtureList("CollectionView")) }
        val server = server(routes)
        val cacheDir = folder.newFolder("cache")

        val online = repository(server, LibraryCache(cacheDir))
        val expectedContinue = (online.continueWatching() as Outcome.Ok).value
        val expectedRecent = (online.recent() as Outcome.Ok).value
        val expectedMovies = (online.titles(MediaKind.Movie) as Outcome.Ok).value
        val expectedShows = (online.titles(MediaKind.Show) as Outcome.Ok).value
        val expectedTitle = (online.title(7) as Outcome.Ok).value
        val expectedCollections = (online.collections() as Outcome.Ok).value

        // Simulate process restart while the server is unreachable.
        server.shutdown()
        val offline = repository(server, LibraryCache(cacheDir))

        assertEquals(Outcome.Ok(expectedContinue), offline.continueWatching())
        assertEquals(Outcome.Ok(expectedRecent), offline.recent())
        assertEquals(Outcome.Ok(expectedMovies), offline.titles(MediaKind.Movie))
        assertEquals(Outcome.Ok(expectedShows), offline.titles(MediaKind.Show))
        assertEquals(Outcome.Ok(expectedTitle), offline.title(7))
        assertEquals(Outcome.Ok(expectedCollections), offline.collections())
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
        val saved = TitleDetailsView(
            titleId = 99,
            kind = TitleKind.Movie,
            name = "Downloaded Film",
            offline = false,
            hidden = false,
            missing = false,
            seasons = emptyList(),
            files = emptyList(),
        )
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

        assertNull(LibraryCache(cacheDir).recent())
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

    private fun ok(body: String) = MockResponse().setBody(body)
}
