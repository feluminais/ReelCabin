package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleKind
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Before
import org.junit.Test
import kotlin.test.assertEquals

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class GridViewModelTest {
    private val main = UnconfinedTestDispatcher()

    private val work = CountingDispatcher()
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

    // A library of thousands takes long enough to drop frames.
    @Test
    fun AFilter_IsWorkedOutOffTheMainThread() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles") { json(listOf(card(1, "Dune", 2021), card(2, "Heat", 1995))) }
        val grid = viewModels.add(GridViewModel(test.library, listOf(MediaKind.Movie), work))
        grid.state.first { it.options.decades.isNotEmpty() }
        work.used.set(0)

        grid.onFilter(TitleFilter(decade = 1990))

        assertEquals(1990, grid.state.value.filter.decade)
        assertEquals(listOf("Heat"), grid.state.first { it.titles.size == 1 }.titles.map { it.name })
        assertEquals(1, work.used.get())
    }

    @Test
    fun AFilterTakenOffWhileItIsWorkedOut_ShowsEverything() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles") { json(listOf(card(1, "Dune", 2021), card(2, "Heat", 1995))) }
        val grid = viewModels.add(GridViewModel(test.library, listOf(MediaKind.Movie), work))
        grid.state.first { !it.loading }

        grid.onFilter(TitleFilter(decade = 1990))
        grid.onFilter(TitleFilter())
        realWait()

        assertEquals(listOf("Dune", "Heat"), grid.state.value.titles.map { it.name })
    }

    private fun card(id: Int, name: String, year: Int) = TitleCard(
        titleId = id,
        kind = TitleKind.Movie,
        name = name,
        year = year,
        offline = false,
        hidden = false,
        missing = false,
        dateAdded = "2026-01-01T00:00:00Z",
    )
}
