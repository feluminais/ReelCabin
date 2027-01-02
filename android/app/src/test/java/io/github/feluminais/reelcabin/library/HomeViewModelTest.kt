package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.player.PendingProgress
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Before
import org.junit.Test
import java.time.Instant
import java.time.LocalDate
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class HomeViewModelTest {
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
    fun Home_ShowsContinueAndRecent() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json(fixtureList("ContinueItem")) }.on("recent") { json(fixtureList("TitleCard")) }

        val state = viewModels.add(HomeViewModel(test.library)).state.first { !it.loading }

        assertEquals(listOf("The Wire"), state.continueWatching.map { it.titleName })
        assertEquals(listOf("Heat"), state.recent.map { it.name })
        assertFalse(state.failed)
        assertFalse(state.isEmpty)
    }

    @Test
    fun Home_NothingShared_IsEmpty_AndAFailureBeforeAnyAnswerIsFailed() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json("[]") }.on("recent") { json("[]") }

        assertTrue(viewModels.add(HomeViewModel(test.library)).state.first { !it.loading }.isEmpty)

        val away = TestLibrary(this).also(libraries::add)
        away.server.shutdown()

        val state = viewModels.add(HomeViewModel(away.library)).state.first { !it.loading }
        assertTrue(state.failed)
        assertFalse(state.isEmpty)
    }

    @Test
    fun Upcoming_IsAskedForFromThePhonesDay_AndFollowsIt() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json("[]") }.on("recent") { json("[]") }.on("upcoming") { json(fixtureList("UpcomingEpisode")) }
        var today = LocalDate.of(2026, 12, 8)
        val home = viewModels.add(HomeViewModel(test.library, today = { today }))

        val state = home.state.first { !it.loading }

        assertEquals("2026-12-08", test.routes.last("upcoming").requestUrl?.queryParameter("from"))
        assertEquals(listOf("S02E01-E03" to 1), state.upcoming.map { it.episode to it.inDays })
        assertFalse(state.isEmpty)

        today = today.plusDays(1)
        home.onShown()
        home.onShown()
        assertEquals(0, home.state.first { it.upcoming.single().inDays == 0 }.upcoming.single().inDays)
    }

    @Test
    fun AnOlderServer_LeavesUpcomingOut_AndTheRestOfHomeWorks() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json("[]") }.on("recent") { json(fixtureList("TitleCard")) }.on("upcoming") { notFound() }

        val state = viewModels.add(HomeViewModel(test.library)).state.first { !it.loading }

        assertEquals(emptyList(), state.upcoming)
        assertEquals(listOf("Heat"), state.recent.map { it.name })
        assertFalse(state.failed)
    }

    // The player closed and its progress reached the server: Continue watching shows the film without waiting for the
    // server's own word, which comes seconds later.
    @Test
    fun ProgressReachingTheServer_ReadsHomeAgain() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json("[]") }.on("continue") { json(fixtureList("ContinueItem")) }.on("recent") { json("[]") }
        val waiting = MutableStateFlow(mapOf(12 to PendingProgress(12, 600.0, 3600.0, null, Instant.EPOCH)))
        val home = viewModels.add(HomeViewModel(test.library, waiting))
        home.state.first { !it.loading }

        waiting.value = emptyMap()

        assertEquals(listOf("The Wire"), home.state.first { it.continueWatching.isNotEmpty() }.continueWatching.map { it.titleName })
    }

    // While a folder is being identified the server tells of a change every 5 seconds.
    @Test
    fun ChangesWhileThePageIsOutOfSight_AreReadOnce_WhenItShowsAgain() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json("[]") }.on("continue") { json(fixtureList("ContinueItem")) }.on("recent") { json("[]") }
        val home = viewModels.add(HomeViewModel(test.library))
        home.state.first { !it.loading }

        repeat(3) { test.library.notifyChanged() }
        realWait()
        assertEquals(1, test.routes.count("continue"))

        home.state.first { it.continueWatching.isNotEmpty() }
        assertEquals(2, test.routes.count("continue"))
    }

    @Test
    fun ComingBackIntoView_ReadsHomeAgain_ButNotTheFirstTime() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("continue") { json("[]") }.on("continue") { json(fixtureList("ContinueItem")) }.on("recent") { json("[]") }
        val home = viewModels.add(HomeViewModel(test.library))
        home.state.first { !it.loading }

        home.onShown()
        assertEquals(1, test.routes.count("continue"))

        home.onShown()
        home.state.first { it.continueWatching.isNotEmpty() }
        assertEquals(2, test.routes.count("continue"))
    }
}
