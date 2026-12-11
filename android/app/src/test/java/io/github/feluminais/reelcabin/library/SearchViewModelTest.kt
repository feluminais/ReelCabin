package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.currentTime
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Before
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.milliseconds

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class SearchViewModelTest {
    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()

    private val viewModels = TestViewModels()

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        viewModels.clear()
        Dispatchers.resetMain()
        libraries.forEach(TestLibrary::close)
    }

    @Test
    fun Search_DebouncesAndShowsHits() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        var askedAt = 0L
        test.routes.on("search/local") {
            askedAt = currentTime
            json(fixtureList("TitleCard"))
        }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("h")
        advanceTimeBy(100.milliseconds)
        vm.onQueryChanged("he")
        advanceTimeBy(100.milliseconds)
        vm.onQueryChanged("heat")

        assertEquals("heat", vm.query)
        assertEquals(SearchResults.Searching, vm.results.value)
        val hits = vm.results.first { it is SearchResults.Hits } as SearchResults.Hits
        // Asked only once typing had paused: 200 ms of typing, then the pause.
        assertEquals(500, askedAt)
        assertEquals(listOf(SearchHit(7, TitleKind.Movie, "Heat", 1995, "/heat.jpg")), hits.hits)
        assertEquals(1, test.routes.count("search/local"))
        assertEquals("heat", test.routes.last("search/local").requestUrl?.queryParameter("q"))
    }

    @Test
    fun Search_NoHits_SaysSo_AndClearingAsksNothing() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("search/local") { json("[]") }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("zzz")
        vm.results.first { it == SearchResults.NoMatches }

        vm.onQueryChanged(" ")

        assertEquals(SearchResults.Idle, vm.results.value)
        assertEquals(1, test.routes.count("search/local"))
    }

    @Test
    fun ClearingWhileTheOnlineAnswerIsOnItsWay_LeavesNothingShown() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        val answer = CountDownLatch(1)
        test.routes.on("search/local") { json(fixtureList("TitleCard")) }
            .on("search") {
                answer.await(5, TimeUnit.SECONDS)
                json(fixture("SearchResults"))
            }
        val vm = viewModels.add(SearchViewModel(test.library))
        vm.onQueryChanged("heat")
        vm.results.first { it is SearchResults.Hits }
        eventually { test.routes.count("search") == 1 }

        vm.onQueryChanged("")
        answer.countDown()
        // The next search's answer comes after the late one.
        vm.onQueryChanged("heat")
        vm.results.first { it is SearchResults.Hits && !it.lookingOnline }
        vm.onQueryChanged("")

        assertEquals(SearchResults.Idle, vm.results.value)
    }

    @Test
    fun Search_AddsPeopleGenresAndOnlineTitles_OnceTheServerHasThem() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        // The library's card credits Al Pacino. TMDB's answer has his photo, and a title the library doesn't have.
        test.routes.on("titles") { json(fixtureList("TitleCard")) }.on("titles") { json("[]") }
            .on("search/local") { json("[]") }
            .on("search") { json(fixture("SearchResults").replace("\"libraryTitleId\": 7", "\"libraryTitleId\": null")) }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("pacino")
        val first = vm.results.first { it is SearchResults.Hits } as SearchResults.Hits
        assertEquals(listOf(SearchPerson(1158, "Al Pacino", "Acting", inLibrary = 1)), first.people)
        assertTrue(first.lookingOnline)

        val all = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits
        assertEquals(listOf(SearchPerson(1158, "Al Pacino", "Acting", "/al.jpg", inLibrary = 1)), all.people)
        assertEquals(listOf("Heat"), all.online.map { it.name })

        vm.onQueryChanged("cri")
        val genres = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits
        assertEquals(listOf("Crime"), genres.genres)
    }

    // TMDB can know a title by a name the library doesn't show.
    @Test
    fun Search_AnOnlineTitleTheLibraryHas_OpensInTheLibrary() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("search/local") { json("[]") }.on("search") { json(fixture("SearchResults")) }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("hitze")
        val found = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits

        assertEquals(listOf(7), found.hits.map { it.titleId })
        assertTrue(found.online.isEmpty())
    }
}
