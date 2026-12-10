package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.TitleKind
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
import kotlin.test.assertEquals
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
        test.routes.on("search/local") { json(fixtureList("TitleCard")) }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("h")
        advanceTimeBy(100.milliseconds)
        vm.onQueryChanged("he")
        advanceTimeBy(100.milliseconds)
        vm.onQueryChanged("heat")

        assertEquals("heat", vm.query.value)
        assertEquals(SearchResults.Searching, vm.results.value)
        val hits = vm.results.first { it is SearchResults.Hits } as SearchResults.Hits
        // Asked only once typing had paused: 200 ms of typing, then the pause.
        assertEquals(500, currentTime)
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
}
