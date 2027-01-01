package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.fixture
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Test
import kotlin.test.assertEquals

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class CardEditsViewModelTest {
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
    fun ResetProgress_IsSent_ThenThePagesReadAgain() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7/progress") { MockResponse().setResponseCode(204) }
            .on("titles/7") { json(fixture("TitleDetailsView")) }
        val changed = async { test.library.changed.first() }

        viewModels.add(CardEditsViewModel(test.library)).onResetProgress(7)
        changed.await()

        assertEquals("DELETE", test.routes.last("titles/7/progress").method)
        // The kept copy of the title, which a downloaded file's place comes from, is the server's again.
        assertEquals(1, test.routes.count("titles/7"))
    }

    @Test
    fun RemovedFromRecent_CanBePutBack() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("recent/7/dismiss") { MockResponse().setResponseCode(204) }
        val vm = viewModels.add(CardEditsViewModel(test.library))
        val event = async { vm.events.first() }

        vm.onRemoveFromRecent(7, "Heat")

        assertEquals(CardEvent.RemovedFromRecent(7, "Heat"), event.await())
        assertEquals("POST", test.routes.last("recent/7/dismiss").method)

        vm.onRestoreRecent(7)
        eventually { test.routes.count("recent/7/dismiss") == 2 }
        assertEquals("DELETE", test.routes.last("recent/7/dismiss").method)
    }

    @Test
    fun RemovedFromContinue_CanBePutBack() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue/7/dismiss") { MockResponse().setResponseCode(204) }
        val vm = viewModels.add(CardEditsViewModel(test.library))
        val event = async { vm.events.first() }

        vm.onRemoveFromContinue(7, "Heat")

        assertEquals(CardEvent.RemovedFromContinue(7, "Heat"), event.await())
        assertEquals("POST", test.routes.last("continue/7/dismiss").method)

        vm.onRestoreContinue(7)
        eventually { test.routes.count("continue/7/dismiss") == 2 }
        assertEquals("DELETE", test.routes.last("continue/7/dismiss").method)
    }

    @Test
    fun AFailedEdit_SaysSo() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7/progress") { MockResponse().setResponseCode(500) }
        val vm = viewModels.add(CardEditsViewModel(test.library))
        val event = async { vm.events.first() }

        vm.onResetProgress(7)

        assertEquals(CardEvent.NotSaved, event.await())
    }
}
