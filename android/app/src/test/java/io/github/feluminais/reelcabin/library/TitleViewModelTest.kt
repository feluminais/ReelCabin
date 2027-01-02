package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.FileView
import io.github.feluminais.reelcabin.net.NextReply
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.player.ProgressOutbox
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.time.Instant
import java.util.concurrent.atomic.AtomicReference
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class TitleViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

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
    fun Title_PicksTheSeasonOfTheNextEpisode() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        val title = show(
            season(1, episode(1, 1, fileId = 11)),
            season(2, episode(2, 1, fileId = 21), episode(2, 2, fileId = 22)),
        )
        test.routes.on("titles/7") { json(title) }
            .on("titles/7/next") { json(NextReply(22)) }

        val vm = viewModels.add(TitleViewModel(test.library, 7))
        val state = vm.state.first { !it.loading }

        assertEquals(2, state.season)
        assertEquals(listOf(21, 22), state.episodes.map { it.fileId })

        vm.onSeasonPicked(1)
        assertEquals(listOf(11), vm.state.value.episodes.map { it.fileId })
    }

    // The season the page lists with no next episode: the first that has a file, else the first.
    @Test
    fun Title_WithNoNextEpisode_PicksTheFirstSeasonWithAFile() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7") { json(show(season(0, episode(0, 1, fileId = null)), season(1, episode(1, 1, fileId = 11)))) }
            .on("titles/7/next") { json(NextReply(null)) }

        assertEquals(1, viewModels.add(TitleViewModel(test.library, 7)).state.first { !it.loading }.season)
    }

    @Test
    fun Watched_IsSent_AndShownAtOnce() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7") { json(show(season(1, episode(1, 1, fileId = 11)))) }
            .on("titles/7/next") { json(NextReply(11)) }
            .on("files/11/watched") { MockResponse().setResponseCode(204) }
        val vm = viewModels.add(TitleViewModel(test.library, 7))
        vm.state.first { !it.loading }

        vm.onWatchedChanged(11, watched = true)

        assertTrue(vm.state.value.episodes.single().watched)
        eventually { test.routes.count("files/11/watched") == 1 }
        assertEquals("""{"watched":true}""", test.routes.last("files/11/watched").body.readUtf8())
    }

    // Back from the player, the page shows where it stopped before the server has it, and reads the server again once
    // the outbox has sent it.
    @Test
    fun BackFromThePlayer_ShowsThePositionJustSaved() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        val onServer = AtomicReference(1.0)
        test.routes.on("titles/7") { json(show(season(1, episode(1, 1, fileId = 11).copy(positionS = onServer.get())))) }
            .on("titles/7/next") { json(NextReply(11)) }
            .on("files/11/progress") { MockResponse().setResponseCode(204) }
        val outbox = ProgressOutbox(test.api, folder.root.resolve("progress.json")) { Instant.parse("2026-12-03T18:30:00Z") }
        val vm = viewModels.add(TitleViewModel(test.library, 7, outbox.pending))
        vm.state.first { !it.loading }
        vm.onShown()
        vm.onHidden() // the player opens over the page

        outbox.save(11, positionS = 26.0, durationS = 3600.0) // as the player closes
        vm.onShown()

        assertEquals(26.0, vm.state.value.episodes.single().positionS)
        eventually { test.routes.count("titles/7") == 2 }
        assertEquals(26.0, vm.state.value.episodes.single().positionS)

        onServer.set(26.0)
        outbox.flush()

        eventually {
            test.routes.count("titles/7") == 3 &&
                outbox.waiting(11) == null &&
                vm.state.value.episodes.single().positionS == 26.0
        }
        assertEquals(null, outbox.waiting(11))
        assertEquals(26.0, vm.state.value.episodes.single().positionS)
    }

    // The title carries names only. The parts and photos come with the cast, which is asked for once.
    @Test
    fun People_AreTheTitlesOwn_UntilTheCastArrives() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7") { json(fixture("TitleDetailsView")) }
            .on("titles/7/next") { json(NextReply(null)) }
            .on("online/tv/1438") { json(fixture("TitleDetails")) }

        val vm = viewModels.add(TitleViewModel(test.library, 7))
        val people = vm.state.first { state -> state.people.any { it.role != null } }.people

        val known = listOf(TitlePerson(10, "Michael Mann", director = true), TitlePerson(1158, "Al Pacino", "Vincent Hanna", "/al.jpg"))
        assertEquals(known, people)
        vm.onRetry()
        eventually { test.routes.count("titles/7") == 2 }
        assertEquals(1, test.routes.count("online/tv/1438"))
        assertEquals("true", test.routes.last("online/tv/1438").requestUrl?.queryParameter("cast"))
    }

    @Test
    fun Similar_IsAskedForWithEveryLoad_AndStaysWhenThereIsNoAnswer() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7") { json(show(season(1, episode(1, 1, fileId = 11)))) }
            .on("titles/7/next") { json(NextReply(null)) }
            .on("titles/7/similar") { json(fixtureList("TitleCard")) }
            .on("titles/7/similar") { MockResponse().setResponseCode(500) }
        val vm = viewModels.add(TitleViewModel(test.library, 7))
        assertEquals("Heat", vm.state.first { it.similar.isNotEmpty() }.similar.single().name)

        vm.onRetry()

        eventually { test.routes.count("titles/7/similar") == 2 }
        assertEquals("Heat", vm.state.value.similar.single().name)
    }

    @Test
    fun TitleThatIsGone_SaysSo() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7") { notFound() }

        assertTrue(viewModels.add(TitleViewModel(test.library, 7)).state.first { !it.loading }.gone)
    }

    @Test
    fun Status_ReadsEachState() {
        assertEquals(FileStatus.NoFile, statusOf(fileId = null, missing = false, watched = false, positionS = 0.0))
        assertEquals(FileStatus.Missing, statusOf(fileId = 1, missing = true, watched = true, positionS = 10.0))
        assertEquals(FileStatus.Watched, statusOf(fileId = 1, missing = false, watched = true, positionS = 10.0))
        assertEquals(FileStatus.StoppedAt("23:10"), statusOf(fileId = 1, missing = false, watched = false, positionS = 1390.9))
        assertEquals(FileStatus.Unwatched, statusOf(fileId = 1, missing = false, watched = false, positionS = 0.0))
    }

    @Test
    fun Time_IsMinutesThenHours() {
        assertEquals("0:00", timeText(0.0))
        assertEquals("0:00", timeText(-5.0))
        assertEquals("23:10", timeText(1390.9))
        assertEquals("1:02:10", timeText(3730.0))
        assertEquals("240:00:00", timeText(1e12))
    }

    @Test
    fun PlayTarget_IsTheNextEpisode_ThenTheStarted_ThenTheFirstUnwatched() {
        val started = episode(1, 2, fileId = 12).copy(positionS = 600.0)
        val title = show(season(1, episode(1, 1, fileId = 11).copy(watched = true), started, episode(1, 3, fileId = 13)))

        assertEquals(PlayTarget(13, "S01E03", 0.0), playTarget(title, nextFileId = 13))
        assertEquals(PlayTarget(12, "S01E02", 600.0), playTarget(title, nextFileId = null))
        assertEquals(PlayTarget(13, "S01E03", 0.0), playTarget(title.copy(seasons = listOf(season(1, episode(1, 3, fileId = 13)))), null))
    }

    @Test
    fun PlayTarget_OfAMovie_HasNoLabel_AndNothingToPlayIsNull() {
        val movie = show().copy(
            kind = TitleKind.Movie,
            files = listOf(
                FileView(
                    fileId = 21,
                    name = "Heat.mkv",
                    relPath = "Heat.mkv",
                    hidden = false,
                    watched = false,
                    positionS = 90.0,
                    durationS = 9000.0,
                    missing = false,
                ),
            ),
        )

        assertEquals(PlayTarget(21, null, 90.0), playTarget(movie, nextFileId = null))
        assertNull(playTarget(show(season(1, episode(1, 1, fileId = null))), nextFileId = null))
    }

    @Test
    fun PlayTarget_Offline_PicksOnlyDownloadedEpisodes() {
        val title = show(
            season(
                1,
                episode(1, 1, fileId = 11),
                episode(1, 2, fileId = 12).copy(positionS = 300.0),
                episode(1, 3, fileId = 13),
            ),
        )

        assertEquals(PlayTarget(12, "S01E02", 300.0), playTarget(title, nextFileId = 11, downloadedFileIds = setOf(12, 13)))
        assertNull(playTarget(title, nextFileId = 11, downloadedFileIds = emptySet()))
    }

    @Test
    fun WatchedOffline_QueuesInOutboxWithTimestamp_AndResetsFinishedPosition() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        val finished = episode(1, 1, fileId = 11).copy(watched = true, positionS = 3500.0, durationS = 3600.0)
        test.routes.on("titles/7") { json(show(season(1, finished))) }
            .on("titles/7/next") { json(NextReply(11)) }
        val at = Instant.parse("2026-12-03T18:30:00Z")
        val outbox = ProgressOutbox(test.api, folder.root.resolve("offline-watched.json")) { at }
        val vm = viewModels.add(TitleViewModel(test.library, 7, outbox.pending, outbox))
        vm.state.first { !it.loading }

        test.server.shutdown()
        vm.onWatchedChanged(11, watched = false)

        val ep = vm.state.value.episodes.single()
        assertEquals(false, ep.watched)
        assertEquals(0.0, ep.positionS)
        assertEquals(at, outbox.waiting(11)?.at)
        assertEquals(false, outbox.waiting(11)?.watched)
    }

    private fun show(vararg seasons: SeasonView) = TitleDetailsView(
        titleId = 7,
        kind = TitleKind.Show,
        name = "The Wire",
        offline = false,
        hidden = false,
        missing = false,
        seasons = seasons.toList(),
        files = emptyList(),
    )

    private fun season(number: Int, vararg episodes: EpisodeRow) =
        SeasonView(id = 7000 + number, number = number, name = "Season $number", hidden = false, episodes = episodes.toList())

    private fun episode(season: Int, number: Int, fileId: Int?) = EpisodeRow(
        episodeId = season * 100 + number,
        season = season,
        number = number,
        name = "Episode $number",
        hidden = false,
        fileId = fileId,
        watched = false,
        positionS = 0.0,
        durationS = 3600.0,
        missing = false,
    )
}
