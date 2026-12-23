package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.CollectionPlace
import io.github.feluminais.reelcabin.net.SavedPlaces
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.ui.previewSaved
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.After
import org.junit.Before
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class SavedViewModelTest {
    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val viewModels = TestViewModels()

    private val heat = previewSaved(949, "Heat", 1995, 8.3, libraryTitleId = 7)
    private val dune = previewSaved(438631, "Dune", 2021, 7.8)
    private val lost = previewSaved(4607, "Lost", 2004, 8.0).copy(kind = TitleKind.Show)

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
    fun Saving_TellsTheServer_AndReadsTheListAgain() = runTest(main) {
        val test = library({ json(listOf(lost)) }, { json(listOf(dune, lost)) })
        test.routes.on("saved/movie/438631") { MockResponse().setResponseCode(204) }
        val vm = viewModel(test)
        assertFalse(vm.state.value.holds(dune.key))

        vm.onToggle(dune.key)
        assertEquals(setOf(dune.key), vm.state.value.busy)

        val state = vm.state.first { it.busy.isEmpty() }
        assertTrue(state.holds(dune.key))
        assertNull(state.notSaved)
        assertEquals("PUT", test.routes.last("saved/movie/438631").method)
        assertEquals("{}", test.routes.last("saved/movie/438631").body.readUtf8())
    }

    @Test
    fun ASaveThatFailed_IsSaidForThatTitle_UntilItIsTriedAgain() = runTest(main) {
        val test = library({ json(listOf(lost)) })
        test.routes.on("saved/movie/438631") { MockResponse().setResponseCode(503).setBody("""{"code":"Unavailable"}""") }
            .on("saved/movie/438631") { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }
        val vm = viewModel(test)

        vm.onToggle(dune.key)
        val state = vm.state.first { it.busy.isEmpty() }
        assertEquals(dune.key, state.notSaved)
        assertFalse(state.holds(dune.key))

        vm.onToggle(dune.key)
        assertNull(vm.state.value.notSaved)
    }

    @Test
    fun ARemovedTitle_CanBePutBack_AsItWas() = runTest(main) {
        val places = SavedPlaces("2026-12-01T18:30:00Z", listOf(CollectionPlace(3, 2)))
        val test = library({ json(listOf(lost)) }, { json("[]") }, { json(listOf(lost)) })
        test.routes.on("saved/tv/4607") { json(places) }.on("saved/tv/4607") { MockResponse().setResponseCode(204) }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onRemove(lost.key)

        val removed = event.await()
        assertEquals(SavedEvent.Removed(lost.key, "Lost", places), removed)
        assertEquals("DELETE", test.routes.last("saved/tv/4607").method)
        assertEquals(emptyList(), vm.state.value.list)

        vm.state.first { it.busy.isEmpty() }
        vm.onUndo(removed as SavedEvent.Removed)
        assertEquals(listOf(lost), vm.state.first { it.busy.isEmpty() }.list)
        assertEquals("PUT", test.routes.last("saved/tv/4607").method)
        assertEquals(places, ApiJson.decodeFromString(test.routes.last("saved/tv/4607").body.readUtf8()))
    }

    @Test
    fun ARemovalThatFailed_SaysSo_AndKeepsTheTitle() = runTest(main) {
        val test = library({ json(listOf(lost)) })
        test.routes.on("saved/tv/4607") { MockResponse().setResponseCode(500) }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onRemove(lost.key)

        assertEquals(SavedEvent.NotSaved, event.await())
        assertEquals(listOf(lost), vm.state.value.list)
    }

    @Test
    fun Sorting_AndFiltering_ChangeWhatShows_NotTheList() = runTest(main) {
        val badges = MutableStateFlow(emptyMap<Int, DownloadBadge>())
        val test = library({ json(listOf(heat, dune, lost)) })
        val vm = viewModel(test, badges)
        fun names() = vm.state.value.shown.map { it.name }
        assertEquals(listOf("Heat", "Dune", "Lost"), names())

        vm.onSort(SavedSort.Name)
        assertEquals(listOf("Dune", "Heat", "Lost"), names())
        vm.onSort(SavedSort.Year)
        assertEquals(listOf("Dune", "Lost", "Heat"), names())
        vm.onSort(SavedSort.Rating)
        assertEquals(listOf("Heat", "Lost", "Dune"), names())

        vm.onFilter(TitleFilter(kind = TitleKind.Movie))
        assertEquals(listOf("Heat", "Dune"), names())
        vm.onFilter(TitleFilter(downloadedOnly = true))
        assertEquals(emptyList(), names())
        badges.value = mapOf(7 to DownloadBadge.Full)
        vm.state.first { it.shown.isNotEmpty() }
        assertEquals(listOf("Heat"), names())
        assertEquals(3, vm.state.value.list?.size)
    }

    @Test
    fun AnOlderServer_HasNoList() = runTest(main) {
        val test = library({ notFound() })
        val vm = viewModels.add(SavedViewModel(test.library))

        val state = vm.state.first { !it.loading }

        assertNull(state.list)
        assertFalse(state.failed)
    }

    private fun TestScope.library(vararg lists: () -> MockResponse): TestLibrary {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.replace("saved", *lists)
        return test
    }

    private suspend fun viewModel(
        test: TestLibrary,
        badges: MutableStateFlow<Map<Int, DownloadBadge>> = MutableStateFlow(emptyMap()),
    ): SavedViewModel {
        val vm = viewModels.add(SavedViewModel(test.library, badges))
        vm.state.first { it.list != null }
        return vm
    }
}
