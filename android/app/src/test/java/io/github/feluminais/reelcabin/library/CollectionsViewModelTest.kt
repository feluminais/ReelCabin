package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.CollectionLook
import io.github.feluminais.reelcabin.net.CollectionLookRequest
import io.github.feluminais.reelcabin.net.CollectionOrderRequest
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
import kotlinx.coroutines.launch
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
    fun AnOrder_ShowsAtOnce_AndGoesToItsRoute() = runTest(main) {
        val crime = previewCollection(2, "Crime", noir.titles + previewCard(2, "Dune", 2021))
        val reordered = crime.copy(titles = crime.titles.reversed())
        val test = library({ json(listOf(noir, crime)) }, { json(listOf(crime, noir)) }, { json(listOf(reordered, noir)) })
        test.routes.on("collections/order") { MockResponse().setResponseCode(204) }.on("collections/2/order") { json(reordered) }
        val vm = viewModel(test)

        vm.onReorder(listOf(2, 1))
        assertEquals(listOf(crime, noir), vm.state.value.list)
        eventually { test.routes.count("collections") == 2 }
        assertEquals("PUT", test.routes.last("collections/order").method)
        assertEquals(CollectionOrderRequest(listOf(2, 1)), test.sent("collections/order"))

        vm.onReorderTitles(2, listOf(2, 1))
        assertEquals(listOf(reordered, noir), vm.state.value.list)
        eventually { test.routes.count("collections") == 3 }
        assertEquals(CollectionOrderRequest(listOf(2, 1)), test.sent("collections/2/order"))
    }

    // What the server answers between two quick drops is older than what the viewer made.
    @Test
    fun QuickEdits_AreSentInTurn_AndReadBackOnceAtTheEnd() = runTest(main) {
        val three = List(3) { previewCollection(it + 1, "C$it", emptyList()) }
        val test = library({ json(three) }, { json(three.reversed()) })
        test.routes.on("collections/order") { MockResponse().setResponseCode(204) }
        val vm = viewModel(test)

        vm.onReorder(listOf(2, 1, 3))
        vm.onReorder(listOf(3, 2, 1))

        eventually { test.routes.count("collections") == 2 }
        assertEquals(listOf(3, 2, 1), vm.state.first { it.list?.first()?.id == 3 }.list?.map { it.id })
        val sent = test.routes.requests.filter { it.method == "PUT" }
            .map { ApiJson.decodeFromString<CollectionOrderRequest>(it.body.readUtf8()).ids }
        assertEquals(listOf<List<Int>?>(listOf(2, 1, 3), listOf(3, 2, 1)), sent)
        assertEquals(2, test.routes.count("collections"))
    }

    @Test
    fun AnOrderThatWasNotSaved_GoesBack_AndSaysSo() = runTest(main) {
        val crime = previewCollection(2, "Crime", emptyList())
        val test = library({ json(listOf(noir, crime)) })
        test.routes.on("collections/order") { MockResponse().setResponseCode(500) }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onReorder(listOf(2, 1))

        assertEquals(CollectionEvent.NotSaved, event.await())
        assertEquals(listOf(noir, crime), vm.state.value.list)
    }

    @Test
    fun ATick_AddsAndTakesOut_WithNothingSaid() = runTest(main) {
        val dune = previewCard(2, "Dune", 2021)
        val both = noir.copy(titles = noir.titles + dune, revision = 5)
        val test = library({ json(listOf(noir)) }, { json(listOf(both)) }, { json(listOf(noir)) })
        test.routes.on("collections/1/titles") { json(both) }.on("collections/1/titles/remove") { json(noir) }
        val vm = viewModel(test)
        val said = mutableListOf<CollectionEvent>()
        val listening = launch { vm.events.collect(said::add) }

        vm.onToggle(1, dune)
        assertEquals(both.titles, vm.state.value.list?.single()?.titles)
        vm.state.first { it.list == listOf(both) }
        assertEquals(CollectionTitlesRequest(listOf(2), 4), test.sent("collections/1/titles"))

        vm.onToggle(1, dune)
        assertEquals(noir.titles, vm.state.value.list?.single()?.titles)
        vm.state.first { it.list == listOf(noir) }
        assertEquals(CollectionTitlesRequest(listOf(2), 5), test.sent("collections/1/titles/remove"))
        assertEquals(emptyList(), said)
        listening.cancel()
    }

    @Test
    fun AFoldersColor_ShowsAtOnce_AndGoesToItsRoute() = runTest(main) {
        val red = noir.copy(look = CollectionLook("#C9483F"))
        val test = library({ json(listOf(noir)) }, { json(listOf(red)) })
        test.routes.on("collections/1/look") { json(red) }
        val vm = viewModel(test)

        vm.onColor(1, "#C9483F")

        assertEquals(listOf(red), vm.state.value.list)
        eventually { test.routes.count("collections") == 2 }
        assertEquals("PUT", test.routes.last("collections/1/look").method)
        assertEquals(CollectionLookRequest("#C9483F"), test.sent("collections/1/look"))
    }

    // A server from before folder colors answers as for a collection that isn't there.
    @Test
    fun AServerWithoutTheRoute_IsTooOld_WhileTheCollectionIsStillThere() = runTest(main) {
        val test = library({ json(listOf(noir)) })
        test.routes.on("collections/1/look") { refused(404, "NotFound") }
        val vm = viewModel(test)
        val event = async { vm.events.first() }

        vm.onColor(1, "#C9483F")

        assertEquals(CollectionEvent.ServerBehind, event.await())
        assertEquals(listOf(noir), vm.state.value.list)
    }

    @Test
    fun SortedByName_TheCustomOrderStays() = runTest(main) {
        val ordered = listOf(
            previewCollection(1, "noir", listOf(previewCard(1, "Heat", 1995), previewCard(2, "dune", 2021))),
            previewCollection(2, "Crime", emptyList()),
        )
        val vm = viewModel(library({ json(ordered) }))
        assertEquals(ordered, vm.state.value.sorted)

        vm.onSort(CollectionSort.Name)

        val sorted = vm.state.value.sorted.orEmpty()
        assertEquals(listOf("Crime", "noir"), sorted.map { it.name })
        assertEquals(listOf("dune", "Heat"), sorted.last().titles.map { it.name })
        assertEquals(ordered, vm.state.value.list)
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
