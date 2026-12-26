package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.MeReply
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.test.assertEquals
import kotlin.test.assertNull

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class DownloadsViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private var starts = 0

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

    // The notification asks for its permission once the file is queued, so a refusal can't stop the download.
    @Test
    fun FirstDownload_AsksForNotifications_AfterQueueing() = runTest(main) {
        val test = library()
        val db = FakeDownloadDb()
        val vm = viewModels.add(
            DownloadsViewModel(repository(db), source(test.api), notifications = { true }, io = main),
        )
        val events = events(vm)

        vm.onDownload(TITLE_ID, listOf(7))

        vm.byFile.first { 7 in it }
        eventually { events.isNotEmpty() }
        assertEquals(listOf<DownloadsEvent>(DownloadsEvent.AskNotifications), events)
        assertEquals(DownloadState.Queued, db.now.single().state)
        assertEquals(1, starts)
    }

    @Test
    fun Download_WaitsForItsQuality_AndClosingTheSheetDownloadsNothing() = runTest(main) {
        val test = library()
        test.routes.replace("files/7", { json(fileReply().copy(quality = OFFER)) })
        val db = FakeDownloadDb()
        val vm = viewModels.add(
            DownloadsViewModel(repository(db), source(test.api), notifications = { true }, io = main),
        )
        val events = events(vm)

        vm.onDownload(TITLE_ID, listOf(7))
        val choices = vm.choices.first { it.isNotEmpty() }
        vm.onQualityPicked(null)
        vm.choices.first { it.isEmpty() }
        assertEquals(emptyList(), db.now)

        vm.onDownload(TITLE_ID, listOf(7))
        vm.choices.first { it.isNotEmpty() }
        vm.onQualityPicked(choices.last())

        vm.byFile.first { 7 in it }
        assertEquals("720p", db.now.single().quality)
        eventually { events.isNotEmpty() }
        assertEquals(listOf<DownloadsEvent>(DownloadsEvent.AskNotifications), events)
    }

    @Test
    fun QualityOff_DownloadsTheFileAsItIs() = runTest(main) {
        val test = library()
        test.routes.replace("files/7", { json(fileReply().copy(quality = OFFER)) })
        val db = FakeDownloadDb()
        val vm = viewModels.add(
            DownloadsViewModel(repository(db), source(test.api), notifications = { true }, io = main, offersQuality = { false }),
        )

        vm.onDownload(TITLE_ID, listOf(7))

        vm.byFile.first { 7 in it }
        assertNull(db.now.single().quality)
    }

    @Test
    fun Refused_SaysWhy_AndAsksNothing() = runTest(main) {
        val test = library(canDownload = false)
        val vm = viewModels.add(
            DownloadsViewModel(repository(FakeDownloadDb()), source(test.api), notifications = { true }, io = main),
        )
        val events = events(vm)

        vm.onDownload(TITLE_ID, listOf(7))

        eventually { events.isNotEmpty() }
        assertEquals(listOf<DownloadsEvent>(DownloadsEvent.Refused(DownloadProblem.DownloadsOff)), events)
    }

    private fun TestScope.library(canDownload: Boolean = true): TestLibrary {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("me") { json(MeReply("Anna", "Owner", canDownload)) }
            .on("files/7") { json(fileReply()) }
        return test
    }

    private fun TestScope.repository(db: DownloadDb) =
        DownloadsRepository(db, folder.root.resolve("downloads"), freeBytes = { 1L shl 40 }, start = { starts++ }, scope = backgroundScope)

    private fun TestScope.events(vm: DownloadsViewModel): List<DownloadsEvent> {
        val events = CopyOnWriteArrayList<DownloadsEvent>()
        backgroundScope.launch { vm.events.collect { events += it } }
        return events
    }

    private companion object {
        const val TITLE_ID = 3
    }
}
