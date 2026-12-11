package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.CollectionTitlesRequest
import io.github.feluminais.reelcabin.net.CreateCollectionRequest
import io.github.feluminais.reelcabin.net.RenameCollectionRequest
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.ui.previewCard
import io.github.feluminais.reelcabin.ui.previewCollection
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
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
class CollectionsViewModelTest {
    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val viewModels = TestViewModels()

    private val noir = previewCollection(1, "Noir", listOf(previewCard(1, "Heat", 1995)), revision = 4)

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
    fun AnEdit_NamesTheRevisionTheViewerSaw_ThenReadsAgain() = runTest(main) {
        val added = noir.copy(titles = noir.titles + previewCard(2, "Dune", 2021), revision = 5)
        val test = library({ json(listOf(noir)) }, { json(listOf(added)) })
        test.routes.on("collections/1/titles") { json(added) }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onAdd(noir, 2)

        assertEquals(CollectionEvent.Added("Noir"), event.await())
        assertEquals(CollectionTitlesRequest(listOf(2), 4), test.sent("collections/1/titles"))
        assertEquals(listOf(added), vm.state.first { it.list == listOf(added) }.list)
    }

    @Test
    fun EveryOtherEdit_GoesToItsRoute() = runTest(main) {
        val test = library({ json(listOf(noir)) })
        test.routes.on("collections/1") { json(noir) }.on("collections/1/titles/remove") { json(noir) }
        val vm = viewModel(test)

        vm.onRename(noir, "Crime")
        eventually { test.routes.count("collections/1") == 1 }
        assertEquals("PUT", test.routes.last("collections/1").method)
        assertEquals(RenameCollectionRequest("Crime", 4), test.sent("collections/1"))

        vm.onRemove(noir, 1)
        eventually { test.routes.count("collections/1/titles/remove") == 1 }
        assertEquals(CollectionTitlesRequest(listOf(1), 4), test.sent("collections/1/titles/remove"))

        val deleted = async { vm.events.first { it is CollectionEvent.Deleted } }
        vm.onDelete(noir)
        assertEquals(CollectionEvent.Deleted(1), deleted.await())
        assertEquals("DELETE", test.routes.last("collections/1").method)
        assertEquals("4", test.routes.last("collections/1").requestUrl?.queryParameter("revision"))

        vm.onCreate("New", titleId = 3)
        eventually { test.routes.requests.any { it.method == "POST" && it.path.orEmpty().endsWith("/collections") } }
        val created = test.routes.requests.last { it.method == "POST" }
        assertEquals(CreateCollectionRequest("New", listOf(3)), ApiJson.decodeFromString(created.body.readUtf8()))
    }

    // Two devices on one account: the other one renamed the collection first.
    @Test
    fun AnEditRefusedAsOutOfDate_ShowsTheCollectionAsItIsNow_AndSaysSo() = runTest(main) {
        val theirs = noir.copy(name = "Crime", revision = 5)
        val test = library({ json(listOf(noir)) }, { json(listOf(theirs)) })
        test.routes.on("collections/1") { refused(409, "CollectionChanged") }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onRename(noir, "Thrillers")

        assertEquals(CollectionEvent.ChangedElsewhere, event.await())
        // The state is the current one by the time the message shows, so trying again is made on it.
        assertEquals(listOf(theirs), vm.state.value.list)
    }

    @Test
    fun AnEditOfADeletedCollection_SaysSo() = runTest(main) {
        val test = library({ json(listOf(noir)) }, { json("[]") })
        test.routes.on("collections/1/titles") { refused(404, "NotFound") }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onAdd(noir, 2)

        assertEquals(CollectionEvent.DeletedElsewhere, event.await())
        assertEquals(emptyList(), vm.state.value.list)
    }

    @Test
    fun WithNoAnswer_TheLastListStays_AndTheEditIsNotSaved() = runTest(main) {
        val test = library({ json(listOf(noir)) }, { MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) })
        test.routes.on("collections/1/titles") { MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST) }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onAdd(noir, 2)

        assertEquals(CollectionEvent.NotSaved, event.await())
        assertEquals(listOf(noir), vm.state.value.list)
        assertFalse(vm.state.value.failed)
    }

    @Test
    fun AnOlderServer_HasNoCollections() = runTest(main) {
        val test = library({ notFound() })
        val state = viewModels.add(CollectionsViewModel(test.library)).state.first { !it.loading }

        assertNull(state.list)
        assertFalse(state.failed)
    }

    @Test
    fun NothingReadYet_AndNoAnswer_Failed() = runTest(main) {
        val test = library({ MockResponse().setResponseCode(500) })

        assertTrue(viewModels.add(CollectionsViewModel(test.library)).state.first { !it.loading }.failed)
    }

    private fun TestScope.library(vararg lists: () -> MockResponse): TestLibrary {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.replace("collections", *lists)
        return test
    }

    private suspend fun viewModel(test: TestLibrary): CollectionsViewModel {
        val vm = viewModels.add(CollectionsViewModel(test.library))
        vm.state.first { it.list != null }
        return vm
    }

    private inline fun <reified T> TestLibrary.sent(path: String): T = ApiJson.decodeFromString(routes.last(path).body.readUtf8())

    private fun refused(status: Int, code: String): MockResponse = MockResponse().setResponseCode(status).setBody("""{"code":"$code"}""")
}
