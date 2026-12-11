package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.PersonCredits
import io.github.feluminais.reelcabin.net.PersonRef
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleFacts
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.ui.previewCard
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.withContext
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Test
import java.util.concurrent.Executors
import kotlin.test.assertEquals
import kotlin.test.assertTrue

// The two requests of a person's page end on threads of their own. One thread for Main brings both back to it, as on a
// phone. setMain is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class BrowseViewModelTest {
    private val main = Executors.newSingleThreadExecutor().asCoroutineDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val viewModels = TestViewModels()

    private val heat = previewCard(1, "Heat", 1995)
        .copy(tmdbId = 949, facts = TitleFacts(listOf("Crime"), listOf(PersonRef(1158, "Al Pacino")), emptyList()))
    private val insomnia = previewCard(2, "Insomnia", 2002).copy(tmdbId = 320)
    private val dune = previewCard(3, "Dune", 2021).copy(tmdbId = 438)

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        viewModels.clear()
        Dispatchers.resetMain()
        main.close()
        libraries.forEach(TestLibrary::close)
    }

    @Test
    fun APersonsPage_ListsLibraryTitlesByFactsAndCredits_AndTheRestOnline() = runTest {
        val test = library()
        test.routes.on("search/people/1158") {
            val acted = listOf(candidate(949, "Heat", "Vincent"), candidate(320, "Insomnia", "Will"), candidate(111, "Scarface", "Tony"))
            json(PersonCredits(acted, emptyList()))
        }.on("search/people/1158/details") { json(fixture("PersonDetails")) }

        val vm = open(test.library, BrowseTarget.Person(1158, "Al Pacino"))
        val state = vm.state.first { !it.lookingOnline && !it.loading && it.person != null }

        assertEquals(listOf("Insomnia" to "Will", "Heat" to "Vincent"), state.library.map { it.card.name to it.role })
        assertEquals(listOf("Scarface"), state.online.map { it.name })
        assertEquals("New York City", state.person?.birthplace)
    }

    // An older server has no details route, and one without TMDB has no credits: the library's titles stay.
    @Test
    fun WithoutAnOnlineAnswer_TheLibrarysTitlesStay_AndRetryAsksAgain() = runTest {
        val test = library()
        test.routes.on("search/people/1158") { MockResponse().setResponseCode(503).setBody("""{"code":"Unreachable"}""") }
            .on("search/people/1158") { json(PersonCredits(listOf(candidate(111, "Scarface", "Tony")), emptyList())) }

        val vm = open(test.library, BrowseTarget.Person(1158, "Al Pacino"))
        val failed = vm.state.first { it.onlineFailed && !it.loading }
        assertEquals(listOf("Heat"), failed.library.map { it.card.name })

        withContext(main) { vm.onRetry() }

        val state = vm.state.first { !it.lookingOnline && !it.onlineFailed }
        assertEquals(listOf("Scarface"), state.online.map { it.name })
    }

    @Test
    fun SomeoneKnownOnlyByName_AsksNothingOnline() = runTest {
        val test = library()

        val vm = open(test.library, BrowseTarget.Person(-4, "Al Pacino"))
        val state = vm.state.first { !it.loading }

        assertEquals(listOf("Heat"), state.library.map { it.card.name })
        assertEquals(false, state.lookingOnline)
        assertTrue(test.routes.requests.none { it.path.orEmpty().contains("people") })
    }

    @Test
    fun AGenresPage_ListsItsLibraryTitles_AndTheRestOnline() = runTest {
        val test = library()
        test.routes.on("search/discover") { json(listOf(candidate(949, "Heat", null), candidate(5, "Ronin", null))) }

        val vm = open(test.library, BrowseTarget.Genre("Crime"))
        val state = vm.state.first { !it.loading && !it.lookingOnline }

        assertEquals(listOf("Heat"), state.library.map { it.card.name })
        assertEquals(listOf("Ronin"), state.online.map { it.name })
        assertEquals("Crime", test.routes.last("search/discover").requestUrl?.queryParameter("genre"))
    }

    private suspend fun open(library: LibraryRepository, target: BrowseTarget): BrowseViewModel =
        withContext(main) { viewModels.add(BrowseViewModel(library, target)) }

    private fun TestScope.library(): TestLibrary {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles") { json(listOf(heat, insomnia, dune)) }.on("titles") { json("[]") }
        return test
    }

    private fun candidate(id: Int, name: String, role: String?) =
        SearchCandidate(id, TitleKind.Movie, name, popularity = 1.0, voteCount = 1000 - id, role = role)
}
