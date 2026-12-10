package io.github.feluminais.reelcabin.external

import android.app.Activity
import android.content.Intent
import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.downloads.LocalVideo
import io.github.feluminais.reelcabin.library.PlayerChoice
import io.github.feluminais.reelcabin.library.Preferences
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ExtraKind
import io.github.feluminais.reelcabin.net.ExtraReply
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.Progress
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.player.PlayerProblem
import io.github.feluminais.reelcabin.player.ProgressOutbox
import io.github.feluminais.reelcabin.player.StreamProxy
import io.github.feluminais.reelcabin.player.StreamUrls
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.yield
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class ExternalPlaybackViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val streams = FakeStreams()
    private val installed = FakeInstalled(VLC, MPV, OTHER)
    private val preferences by lazy { Preferences(folder.root.resolve("preferences.json"), main) }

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

    // Review focus: the token reaching another app.
    @Test
    fun Intent_HoldsNoToken() = runTest(main) {
        val world = world(saved = progress(600.0))
        // The real proxy, on its own threads: it accepts on a loop.
        val proxy = StreamProxy(world.test.api)
        preferences.setAnotherPlayer(VLC.packageName)
        val vm = world.viewModel(proxy)
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        val start = started(events)
        listOf(VLC, MPV, MX, OTHER).forEach { player ->
            val launch = externalLaunch(player, start.url, start.title, start.startS, start.subtitleUrls)
            val handed = listOf(launch.uri) + launch.extras.values.flatMap { if (it is List<*>) it else listOf(it) }.map { it.toString() }
            handed.forEach { value ->
                assertFalse(TestLibrary.TOKEN in value, value)
                assertFalse(TestCertificate.fingerprint in value, value)
                assertFalse(world.test.server.address in value, value)
                assertFalse("files/" in value, value)
            }
            assertTrue(launch.uri.startsWith("http://127.0.0.1:"), launch.uri)
        }
        vm.onReturned(Activity.RESULT_CANCELED, null)
    }

    @Test
    fun Play_StartsAtTheSavedPlace_WithTheSubtitles_AndHoldsTheUrlsUntilTheAnswer() = runTest(main) {
        val world = world(saved = progress(600.0))
        preferences.setAnotherPlayer(MPV.packageName)
        val vm = world.viewModel()
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        val start = started(events)
        assertEquals(MPV, start.player)
        assertEquals(600.0, start.startS)
        assertEquals("The Wire S01E02", start.title)
        assertEquals(streams.handedOut, listOf(start.url) + start.subtitleUrls)
        assertEquals(1, start.subtitleUrls.size)
        assertEquals(emptyList(), streams.released)

        vm.onReturned(Activity.RESULT_OK, null)

        assertEquals(streams.handedOut, streams.released)
    }

    @Test
    fun Unknown_Asks_AndSavesTheAnswer() = runTest(main) {
        val world = world(saved = progress(600.0))
        preferences.setAnotherPlayer(OTHER.packageName)
        val vm = world.viewModel()
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)
        started(events)
        vm.onReturned(Activity.RESULT_CANCELED, null)

        assertEquals(OTHER.label, vm.state.value.asking)
        assertNull(world.outbox.waiting(FILE_ID))

        vm.onFinishedAnswered(true)

        assertNull(vm.state.value.asking)
        assertEquals(true, world.outbox.waiting(FILE_ID)?.watched)
    }

    // The question is state: a page that comes into view after the answer still finds it, until Yes or No.
    @Test
    fun Unknown_AskIsInState_BeforeThePageWatches_AndStaysUntilYesOrNo() = runTest(main) {
        val world = world(saved = progress(600.0))
        preferences.setAnotherPlayer(OTHER.packageName)
        val vm = world.viewModel()
        val events = events(vm)
        vm.onPlay(TITLE_ID, FILE_ID)
        started(events)

        // Nothing collects the state while the other player is in front.
        vm.onReturned(Activity.RESULT_CANCELED, null)

        assertEquals(OTHER.label, vm.state.value.asking)
        vm.onPickerDismissed()
        vm.onReturned(Activity.RESULT_OK, null)
        vm.onNotOpened()
        assertEquals(OTHER.label, vm.state.first().asking)
        assertEquals(streams.handedOut, streams.released)
        assertNull(world.outbox.waiting(FILE_ID))

        vm.onFinishedAnswered(false)

        assertNull(vm.state.value.asking)
    }

    // mpv-android and MX Player answer RESULT_CANCELED when the film never started playing.
    @Test
    fun Cancelled_BeforePlaying_AsksNothing_AndSavesNothing() = runTest(main) {
        val world = world(saved = progress(600.0))
        installed.players = listOf(VLC, MPV, MX, OTHER)
        val vm = world.viewModel()
        val events = events(vm)

        listOf(MPV, MX).forEachIndexed { index, player ->
            preferences.setAnotherPlayer(player.packageName)
            vm.onPlay(TITLE_ID, FILE_ID)
            assertEquals(player, started(events, count = index + 1).player)

            vm.onReturned(Activity.RESULT_CANCELED, null)

            assertNull(vm.state.value.asking, player.label)
            assertEquals(streams.handedOut, streams.released, player.label)
        }
        assertNull(world.outbox.waiting(FILE_ID))
        assertTrue(events.all { it is ExternalEvent.Start }, events.toString())
    }

    @Test
    fun Unknown_AnsweredNo_KeepsWhatTheServerHas() = runTest(main) {
        val world = world(saved = progress(600.0))
        preferences.setAnotherPlayer(OTHER.packageName)
        val vm = world.viewModel()
        val events = events(vm)
        vm.onPlay(TITLE_ID, FILE_ID)
        started(events)
        vm.onReturned(Activity.RESULT_CANCELED, null)

        vm.onFinishedAnswered(false)

        assertNull(vm.state.value.asking)
        assertNull(world.outbox.waiting(FILE_ID))
    }

    @Test
    fun Position_Past90Percent_MarksWatched() = runTest(main) {
        val world = world(saved = null)
        preferences.setAnotherPlayer(VLC.packageName)
        val vm = world.viewModel(results = { _, _, _ -> ExternalResult.Position(DURATION * 0.95, DURATION) })
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)
        started(events)
        vm.onReturned(Activity.RESULT_OK, null)

        assertEquals(DURATION * 0.95, world.outbox.waiting(FILE_ID)?.positionS)
        assertEquals(true, world.outbox.waiting(FILE_ID)?.watched)
    }

    @Test
    fun Position_BeforeTheEnd_SavesThePlaceOnly() = runTest(main) {
        val world = world(saved = null)
        preferences.setAnotherPlayer(VLC.packageName)
        // The player gave no duration: the file's stands in.
        val vm = world.viewModel(results = { _, _, _ -> ExternalResult.Position(1234.0, null) })
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)
        started(events)
        vm.onReturned(Activity.RESULT_OK, null)

        assertEquals(1234.0, world.outbox.waiting(FILE_ID)?.positionS)
        assertEquals(DURATION, world.outbox.waiting(FILE_ID)?.durationS)
        assertNull(world.outbox.waiting(FILE_ID)?.watched)
    }

    @Test
    fun StreamFailure_IsShown_AndAFinishIsNotTakenAsWatched() = runTest(main) {
        val world = world(saved = null)
        preferences.setAnotherPlayer(MPV.packageName)
        val vm = world.viewModel()
        val events = events(vm)
        vm.onPlay(TITLE_ID, FILE_ID)
        val start = started(events)

        streams.fail(start.url, ApiErrorCode.DriveUnavailable)
        // The failure arrives while the other player is in front, long before its answer.
        yield()
        vm.onReturned(Activity.RESULT_OK, null)

        eventually { events.size == 2 }
        assertEquals(ExternalEvent.Problem(PlayerProblem.DriveOff), events.last())
        assertNotEquals(true, world.outbox.waiting(FILE_ID)?.watched)
        assertNull(vm.state.value.asking)
    }

    @Test
    fun Setting_Ask_ShowsThePicker() = runTest(main) {
        val world = world(saved = null)
        preferences.setPlayer(PlayerChoice.Ask)
        val vm = world.viewModel()
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        assertEquals(PlayerPick(listOf(VLC, MPV, OTHER), builtIn = true), vm.state.value.picker)
        assertEquals(emptyList(), events)

        vm.onPicked(null)

        assertNull(vm.state.value.picker)
        assertEquals(listOf<ExternalEvent>(ExternalEvent.PlayHere(TITLE_ID, FILE_ID)), events)
    }

    @Test
    fun Setting_BuiltIn_PlaysHere() = runTest(main) {
        val world = world(saved = null)
        val vm = world.viewModel()
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        assertNull(vm.state.value.picker)
        assertEquals(listOf<ExternalEvent>(ExternalEvent.PlayHere(TITLE_ID, FILE_ID)), events)
    }

    @Test
    fun Setting_AnotherPlayer_UsesTheChosenOne_OrAsksWhenItIsGone() = runTest(main) {
        val world = world(saved = null)
        preferences.setAnotherPlayer(VLC.packageName)
        val vm = world.viewModel()
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        assertNull(vm.state.value.picker)
        assertEquals(VLC, started(events).player)
        vm.onReturned(Activity.RESULT_CANCELED, null)
        vm.onFinishedAnswered(false)

        installed.players = listOf(MPV, OTHER)
        vm.onPlay(TITLE_ID, FILE_ID)

        assertEquals(PlayerPick(listOf(MPV, OTHER), builtIn = true), vm.state.first { it.picker != null }.picker)
        vm.onPicked(MPV)

        assertEquals(MPV, started(events, count = 2).player)
        // The one picked stands in for the one that's gone from now on.
        assertEquals(MPV.packageName, (preferences.anotherPlayer() as Outcome.Ok).value)
    }

    @Test
    fun OpenElsewhere_FromThePlayer_ListsOnlyOtherPlayers_AndStartsWhereItWas() = runTest(main) {
        val world = world(saved = progress(600.0))
        val vm = world.viewModel()
        val events = events(vm)

        vm.onOpenElsewhere(TITLE_ID, FILE_ID, startS = 1500.0)

        assertEquals(PlayerPick(listOf(VLC, MPV, OTHER), builtIn = false), vm.state.value.picker)
        vm.onPicked(VLC)

        val start = started(events)
        assertEquals(1500.0, start.startS)
        assertEquals(PlayerChoice.BuiltIn, (preferences.player() as Outcome.Ok).value)
    }

    @Test
    fun NotOpened_LetsTheUrlsGo_AndSaysSo() = runTest(main) {
        val world = world(saved = null)
        preferences.setAnotherPlayer(VLC.packageName)
        val vm = world.viewModel()
        val events = events(vm)
        vm.onPlay(TITLE_ID, FILE_ID)
        started(events)

        vm.onNotOpened()

        eventually { events.size == 2 }
        assertEquals(ExternalEvent.NotOpened(VLC.label), events.last())
        assertEquals(streams.handedOut, streams.released)
        assertNull(vm.state.value.asking)
    }

    // A downloaded file goes over as a content URI that grants reading it for this one start. No stream is handed out.
    @Test
    fun DownloadedFile_GoesToTheOtherPlayerAsAContentUri() = runTest(main) {
        val world = world(saved = progress(600.0))
        preferences.setAnotherPlayer(MPV.packageName)
        val video = folder.newFile("7.mkv")
        val subtitle = folder.newFile("7-0.srt")
        val local = LocalDownloads { if (it == FILE_ID) LocalVideo(video, "The Wire", "S01E02", listOf(subtitle)) else null }
        val vm = world.viewModel(local = local)
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        val start = started(events)
        assertEquals("content://files/7.mkv", start.url)
        assertEquals(listOf("content://files/7-0.srt"), start.subtitleUrls)
        assertEquals("The Wire S01E02", start.title)
        assertEquals(emptyList(), streams.handedOut)
        assertEquals(0, world.test.routes.count("files/$FILE_ID"))

        vm.onReturned(Activity.RESULT_OK, null)
    }

    // The same place as the built-in player: the outbox's when it has one, else the one saved with the download.
    @Test
    fun DownloadedFile_StartsAtTheSavedPlace() = runTest(main) {
        val world = world(saved = progress(600.0))
        preferences.setAnotherPlayer(MPV.packageName)
        val video = folder.newFile("7.mkv")
        val saved = LocalVideo(video, "The Wire", "S01E02", emptyList(), positionS = 26.125, durationS = 3600.0, watched = false)
        val local = LocalDownloads { if (it == FILE_ID) saved else null }
        val vm = world.viewModel(local = local)
        val events = events(vm)

        vm.onPlay(TITLE_ID, FILE_ID)

        assertEquals(26.125, started(events).startS)
    }

    // The file is read from the server first, so a start can arrive on another thread.
    private fun TestScope.events(vm: ExternalPlaybackViewModel): List<ExternalEvent> {
        val events = CopyOnWriteArrayList<ExternalEvent>()
        backgroundScope.launch { vm.events.collect { events += it } }
        return events
    }

    private suspend fun started(events: List<ExternalEvent>, count: Int = 1): ExternalEvent.Start {
        eventually { events.count { it is ExternalEvent.Start } >= count }
        return events.filterIsInstance<ExternalEvent.Start>()[count - 1]
    }

    private fun TestScope.world(saved: Progress?): World {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("files/$FILE_ID") { json(file(saved)) }
            .on("files/$FILE_ID/extras") { json(listOf(ExtraReply(0, ExtraKind.Subtitle, "The Wire S01E02.en.srt", 1000))) }
            .on("files/$FILE_ID/progress") { MockResponse().setResponseCode(NO_CONTENT) }
            .on("files/$FILE_ID/watched") { MockResponse().setResponseCode(NO_CONTENT) }
        return World(test, ProgressOutbox(test.api, folder.root.resolve("progress.json")) { NOW })
    }

    private inner class World(val test: TestLibrary, val outbox: ProgressOutbox) {
        fun viewModel(
            urls: StreamUrls = streams,
            results: (String, Int, Intent?) -> ExternalResult = ExternalResults::read,
            local: LocalDownloads = LocalDownloads { null },
        ) = viewModels.add(
            ExternalPlaybackViewModel(
                test.library,
                urls,
                outbox,
                preferences,
                installed,
                local,
                contentUri = { "content://files/${it.name}" },
                results = results,
                io = main,
            ),
        )
    }

    private fun file(saved: Progress?) = FileReply(
        fileId = FILE_ID,
        fileName = "The Wire S01E02.mkv",
        title = "The Wire",
        episodeLabel = "S01E02",
        durationS = DURATION,
        saved = saved,
        missing = false,
        sizeBytes = 1_000_000,
        version = "f4240-8dd31d0f0c4a000",
    )

    private fun progress(positionS: Double) = Progress(FILE_ID, positionS, DURATION, false, lastPlayed = "2026-12-02T18:30:00Z")

    private class FakeInstalled(vararg players: ExternalPlayer) : InstalledPlayers {
        var players: List<ExternalPlayer> = players.toList()

        override fun installed(): List<ExternalPlayer> = players
    }

    private class FakeStreams : StreamUrls {
        private val _failures = MutableSharedFlow<Pair<String, ApiErrorCode>>(extraBufferCapacity = 8)
        override val failures: SharedFlow<Pair<String, ApiErrorCode>> = _failures
        val handedOut = mutableListOf<String>()
        val released = mutableListOf<String>()

        fun fail(url: String, code: ApiErrorCode) {
            _failures.tryEmit(url to code)
        }

        override fun urlFor(fileId: Int, fileName: String): String = handOut("video")

        override fun extraUrlFor(fileId: Int, n: Int, name: String): String = handOut("sub")

        private fun handOut(name: String): String = "http://127.0.0.1:1/${handedOut.size}/$name".also { handedOut += it }

        override fun release(url: String) {
            released += url
        }
    }

    private companion object {
        const val TITLE_ID = 3
        const val FILE_ID = 7
        const val DURATION = 6120.0
        const val NO_CONTENT = 204
        val NOW: Instant = Instant.parse("2026-12-03T18:30:00Z")
        val VLC = ExternalPlayer("org.videolan.vlc", "VLC")
        val MPV = ExternalPlayer("is.xyz.mpv", "mpv")
        val MX = ExternalPlayer("com.mxtech.videoplayer.ad", "MX Player")
        val OTHER = ExternalPlayer("com.example.player", "Example")
    }
}
