package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.downloads.LocalVideo
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ApiException
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ConnectionSpeed
import io.github.feluminais.reelcabin.net.ConnectionTest
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.MediaAudioTrack
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.OpenQualityReply
import io.github.feluminais.reelcabin.net.OpenQualityRequest
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.QualityOffer
import io.github.feluminais.reelcabin.net.QualityOption
import io.github.feluminais.reelcabin.net.QualitySubtitleFile
import io.github.feluminais.reelcabin.party.PartySeat
import io.github.feluminais.reelcabin.party.PartyStart
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.test.TestScope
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
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** The quality of the film that plays: the view model over a server that converts nothing and a player that only opens. */
// setMain and UnconfinedTestDispatcher are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class PlayerQualityTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val viewModels = TestViewModels()
    private val player = OpeningPlayer()
    private val streams = FakeStreams()
    private val connection = FakeConnection()
    private val sessions = AtomicInteger()

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        connection.answer.complete(null)
        viewModels.clear()
        Dispatchers.resetMain()
        libraries.forEach(TestLibrary::close)
    }

    // ---- What it starts with ----

    @Test
    fun AtHome_StartsAsTheFileItself_AndMeasuresNothing() = runTest(main) {
        val world = world()

        val state = world.viewModel(QualitySettings(atHome = QualityPick.AUTO)).awaitOpen()

        assertEquals(listOf(Load(FilmSource(film), START_S, paused = false)), player.loads)
        assertEquals(QualityPick.AUTO to QualityPick.ORIGINAL, state.quality?.run { picked to playing })
        assertEquals(0, connection.measured)
        assertEquals(0, world.asked())
    }

    @Test
    fun AwayFromHome_StartsWithWhatTheConnectionCarries() = runTest(main) {
        connection.nearby = false
        connection.answer.complete(ConnectionSpeed(7_000_000, 30))
        val world = world()

        val state = world.viewModel().awaitOpen()

        assertEquals(listOf(Load(lower(1), START_S, paused = false)), player.loads)
        assertEquals(OpenQualityRequest("720p", START_S), world.request())
        assertEquals(QualityPick.AUTO to "720p", state.quality?.run { picked to playing })
        assertEquals(720, state.quality?.height)
        assertEquals("720p", state.quality?.recommended)
        assertEquals(1, connection.measured)
    }

    @Test
    fun AQualityTheFileDoesNotHave_IsTheFileItself() = runTest(main) {
        val state = world().viewModel(QualitySettings(atHome = "240p")).awaitOpen()

        assertEquals(film, player.loads.single().source.url)
        assertEquals(QualityPick.ORIGINAL, state.quality?.picked)
    }

    @Test
    fun NoPlaceToConvertAtTheStart_PlaysTheFileItself() = runTest(main) {
        val world = world()
        world.refuse(ApiErrorCode.QualityBusy)

        val state = world.viewModel(QualitySettings(atHome = "720p")).awaitOpen()

        assertEquals(listOf(film), player.loads.map { it.source.url })
        assertEquals(QualityPick.ORIGINAL to QualityProblem.Busy, state.quality?.run { picked to problem })
        assertNull(state.problem)
    }

    @Test
    fun SwitchedOff_ShowsNothing_AndAsksNothing() = runTest(main) {
        connection.nearby = false
        val world = world()

        val state = world.viewModel(QualitySettings(shown = false, atHome = "720p", away = "720p")).awaitOpen()

        assertNull(state.quality)
        assertEquals(film, player.loads.single().source.url)
        assertEquals(0 to 0, connection.measured to connection.asked)
        assertEquals(0, world.asked())
    }

    @Test
    fun AFileWithoutLowerQualities_ShowsNothing() = runTest(main) {
        assertNull(world(offer = null).viewModel().awaitOpen().quality)
        assertEquals(0 to 0, connection.measured to connection.asked)
    }

    @Test
    fun ADownload_ShowsNothing() = runTest(main) {
        val local = LocalVideo(folder.root.resolve("7.mkv"), "Heat", null, emptyList(), 0.0, DURATION_S, watched = false)

        assertNull(world().viewModel(downloads = { local }).awaitOpen().quality)
        assertEquals(0 to 0, connection.measured to connection.asked)
    }

    // The server takes its time, and the phone is locked meanwhile.
    @Test
    fun LeftBeforeItStarts_WaitsForTheViewer() = runTest(main) {
        connection.nearby = false
        val vm = world().viewModel()
        vm.state.first { it.quality?.changing == true }

        vm.onLeft()
        connection.answer.complete(ConnectionSpeed(7_000_000, 30))
        vm.awaitOpen()

        assertTrue(player.loads.single().paused)
    }

    // ---- Changing it ----

    @Test
    fun Pick_KeepsThePlaceAndTheAudio_AndBringsTheSubtitles() = runTest(main) {
        val world = world()
        val vm = world.viewModel()
        vm.awaitOpen()
        player.runTo(600.5)
        player.selectAudio(2)

        vm.onQualityPicked("720p")
        val state = vm.awaitQuality("720p")

        assertEquals(OpenQualityRequest("720p", 600.5, audioTrack = 1), world.request())
        assertEquals(Load(lower(1), 600.5, paused = false), player.loads.last())
        assertEquals(listOf(1 to false, 2 to true), state.ownAudio?.map { it.id to it.selected })
        assertEquals(emptyList(), streams.released)
        assertFalse(state.loading)
    }

    @Test
    fun Pick_WhilePaused_StaysPaused() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()
        vm.onPlayPause()

        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")

        assertTrue(player.loads.last().paused)
    }

    @Test
    fun PickAgainAndBack_LeavesNothingOpen() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()

        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")
        vm.onQualityPicked("1080p")
        vm.awaitQuality("1080p")
        assertEquals(listOf(folder(1)), streams.released)
        vm.onQualityPicked(QualityPick.ORIGINAL)
        val state = vm.awaitQuality(QualityPick.ORIGINAL)

        assertEquals(listOf(film, lower(1).url, lower(2).url, film), player.loads.map { it.source.url })
        assertEquals(emptyList(), streams.folders)
        assertNull(state.ownAudio)
    }

    @Test
    fun ARefusedPick_ChangesNothing() = runTest(main) {
        val world = world()
        val vm = world.viewModel()
        vm.awaitOpen()
        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")
        val before = player.loads.size
        world.refuse(ApiErrorCode.QualityBusy)

        vm.onQualityPicked("1080p")
        val menu = vm.state.first { it.quality?.problem != null }.quality

        assertEquals(QualityProblem.Busy, menu?.problem)
        assertEquals(Triple("720p", "720p", false), menu?.run { Triple(picked, playing, changing) })
        assertEquals(before, player.loads.size)
        assertEquals(listOf(folder(1)), streams.folders)
    }

    // The stream of the new quality breaks before the player has it.
    @Test
    fun APickThatDoesNotOpen_GoesBack() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()
        player.runTo(600.0)
        player.selectAudio(2)
        player.opens = { it.url == film }

        vm.onQualityPicked("720p")
        eventually { player.loads.size == 2 }
        streams.fail(film, ApiErrorCode.NotFound)
        val state = vm.state.first { it.quality?.problem != null }

        assertEquals(Load(FilmSource(film, audio = 2), 600.0, paused = false), player.loads.last())
        assertEquals(QualityPick.ORIGINAL to QualityPick.ORIGINAL, state.quality?.run { picked to playing })
        assertEquals(emptyList(), streams.folders)
        assertNull(state.problem)
        assertFalse(player.closed)
    }

    @Test
    fun ALaterPick_Overtakes() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()
        player.opens = { it.url != lower(1).url }

        vm.onQualityPicked("720p")
        eventually { player.loads.size == 2 }
        vm.onQualityPicked("1080p")
        val state = vm.awaitQuality("1080p")

        assertEquals("1080p", state.quality?.picked)
        assertEquals(listOf(folder(2)), streams.folders)
    }

    @Test
    fun AudioAtALowerQuality_IsAnotherPlayback() = runTest(main) {
        val world = world()
        val vm = world.viewModel()
        vm.awaitOpen()
        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")

        vm.onAudioPicked(2)
        vm.state.first { state -> state.quality?.changing == false && state.ownAudio?.any { it.id == 2 && it.selected } == true }

        assertEquals(OpenQualityRequest("720p", START_S, audioTrack = 1), world.request())
        assertEquals(emptyList(), player.audioPicks)
        vm.onQualityPicked(QualityPick.ORIGINAL)
        vm.awaitQuality(QualityPick.ORIGINAL)
        assertEquals(FilmSource(film, audio = 2), player.loads.last().source)
    }

    // The language is the one asked for, though the player never had the file to look in.
    @Test
    fun StartingLower_FindsTheAudioByItsLanguage() = runTest(main) {
        val world = world()

        val vm = world.viewModel(QualitySettings(atHome = "720p"), tracks = PlaybackTracks(audioLanguage = "uk"))
        vm.awaitOpen()

        assertEquals(1, world.request().audioTrack)
        val audio = vm.state.first { it.ownAudio != null }.ownAudio
        assertEquals(listOf(1 to false, 2 to true), audio?.map { it.id to it.selected })
    }

    @Test
    fun InARoom_GoesOnWhereTheRoomIs_AndTellsItNothing() = runTest(main) {
        val seat = Seat(PartyStart(1500.0, paused = true))
        val vm = world().viewModel(party = seat)
        vm.awaitOpen()

        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")

        assertEquals(Load(lower(1), 1500.0, paused = true), player.loads.last())
        assertEquals(emptyList(), seat.presses)
    }

    // ---- A stream that breaks ----

    @Test
    fun AfterADropout_GoesOnAtTheSameQuality() = runTest(main) {
        val world = world()
        val vm = world.viewModel()
        vm.awaitOpen()
        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")

        streams.fail(film, ApiErrorCode.Unreachable)
        eventually { player.reopened == 1 }

        assertEquals(1, world.asked())
        assertEquals(lower(1).url, player.state.value.open)
        assertEquals("720p", vm.state.first { !it.loading }.quality?.playing)
    }

    @Test
    fun AfterTheServerRestarted_OpensTheSameQualityAgain() = runTest(main) {
        val world = world()
        val vm = world.viewModel()
        vm.awaitOpen()
        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")
        player.runTo(700.0)

        streams.fail(film, ApiErrorCode.NotFound)
        // What the player makes of it.
        player.end()
        eventually { player.loads.size == 3 }
        val state = vm.state.first { !it.loading }

        assertEquals(OpenQualityRequest("720p", 700.0, audioTrack = 0), world.request())
        assertEquals(Load(lower(2), 700.0, paused = false), player.loads.last())
        assertEquals("720p" to "720p", state.quality?.run { picked to playing })
        assertEquals(listOf(folder(2)), streams.folders)
        assertNull(state.problem)
        assertFalse(state.ended)
    }

    @Test
    fun AfterTheServerRestarted_WithNoPlaceToConvert_PlaysTheFileItself() = runTest(main) {
        val world = world()
        val vm = world.viewModel()
        vm.awaitOpen()
        vm.onQualityPicked("720p")
        vm.awaitQuality("720p")
        world.refuse(ApiErrorCode.QualityBusy)

        streams.fail(film, ApiErrorCode.NotFound)
        val state = vm.awaitQuality(QualityPick.ORIGINAL)

        assertEquals(film, player.loads.last().source.url)
        assertEquals(QualityProblem.Busy, state.quality?.problem)
        assertNull(vm.state.first { !it.loading }.problem)
    }

    // The file itself is gone, so its quality is no way out.
    @Test
    fun AFileNoLongerShared_ClosesThePlayer() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()

        streams.fail(film, ApiErrorCode.NotFound)

        assertEquals(PlayerProblem.NotShared, vm.state.first { it.problem != null }.problem)
    }

    // ---- The connection ----

    @Test
    fun Test_ShowsTheSpeed_AndChangesNoStream() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()
        vm.onQualityShown(true)
        assertEquals(QualityPick.ORIGINAL, vm.state.first { it.quality?.recommended != null }.quality?.recommended)

        vm.onSpeedTest()
        vm.state.first { it.quality?.testing == true }
        connection.answer.complete(ConnectionSpeed(12_000_000, 4))
        val menu = vm.state.first { it.quality?.testing == false }.quality

        assertEquals(ConnectionSpeed(12_000_000, 4), menu?.speed)
        assertEquals("1080p", menu?.recommended)
        assertEquals(1, player.loads.size)
    }

    @Test
    fun ClosingTheSheet_EndsTheTest() = runTest(main) {
        val vm = world().viewModel()
        vm.awaitOpen()
        vm.onQualityShown(true)
        vm.onSpeedTest()
        vm.state.first { it.quality?.testing == true }

        vm.onQualityShown(false)

        assertEquals(false, vm.state.first { it.quality?.testing == false }.quality?.testing)
        assertTrue(connection.cancelled)
        assertNull(vm.state.value.quality?.speed)
    }

    @Test
    fun Test_TooOften_SaysSoUntilTheSheetCloses() = runTest(main) {
        connection.answer.completeExceptionally(ApiException(ApiErrorCode.Busy))
        val vm = world().viewModel()
        vm.awaitOpen()
        vm.onQualityShown(true)

        vm.onSpeedTest()
        assertEquals(QualityProblem.TestedTooOften, vm.state.first { it.quality?.problem != null }.quality?.problem)

        vm.onQualityShown(false)
        vm.state.first { it.quality?.problem == null }
    }

    @Test
    fun BestFor_LeavesAThirdToSpare() {
        mapOf(
            30_000_000L to QualityPick.ORIGINAL,
            20_000_000L to "1080p",
            10_000_000L to "720p",
            2_100_000L to "480p",
            // Below every one of them the smallest is still the best there is.
            500_000L to "480p",
        ).forEach { (speed, best) -> assertEquals(best, PlaybackQuality.bestFor(OFFER, speed), "$speed") }
    }

    private val film: String get() = streams.handedOut.first()

    private fun folder(session: Int) = "http://127.0.0.1:1/session$session/"

    private fun lower(session: Int) = FilmSource(
        folder(session) + "index.m3u8",
        inside = listOf(InsideSubtitle(folder(session) + "0.ass", "eng", "Signs", isDefault = true)),
    )

    private suspend fun PlayerViewModel.awaitOpen(): PlayerScreenState {
        player.state.first { it.open != null }
        return state.first { !it.loading && it.quality?.changing != true }
    }

    private suspend fun PlayerViewModel.awaitQuality(playing: String): PlayerScreenState =
        state.first { it.quality?.playing == playing && it.quality.changing == false }

    private fun TestScope.world(offer: QualityOffer? = OFFER): World {
        val test = TestLibrary(this).also(libraries::add)
        val file = FileReply(
            fileId = FILE_ID,
            fileName = "Heat.mkv",
            title = "Heat",
            durationS = DURATION_S,
            missing = false,
            sizeBytes = 1000,
            version = "1",
            quality = offer,
        )
        test.routes.on("files/$FILE_ID") { json(file) }
            .on("files/$FILE_ID/extras") { json("[]") }
            .on("files/$FILE_ID/media-info") { json(MEDIA_INFO) }
            .on("files/$FILE_ID/progress") { MockResponse().setResponseCode(NO_CONTENT) }
            .on(QUALITY) {
                val name = "session${sessions.incrementAndGet()}"
                val signs = QualitySubtitleFile("0.ass", "eng", "Signs", default = true, forced = false)
                json(OpenQualityReply(name, "quality/$name/index.m3u8", listOf(signs)))
            }
        return World(test)
    }

    private inner class World(private val test: TestLibrary) {
        private val outbox = ProgressOutbox(test.api, folder.root.resolve("progress.json")) { Instant.parse("2026-12-26T18:30:00Z") }

        fun viewModel(
            settings: QualitySettings = QualitySettings(),
            tracks: PlaybackTracks = PlaybackTracks(),
            downloads: LocalDownloads = LocalDownloads { null },
            party: PartySeat? = null,
        ) = PlayerViewModel(
            test.library, streams, outbox, player, titleId = 3, FILE_ID, downloads,
            io = main, party = party, trackDefaults = { tracks }, quality = QualityChoices(connection, streams) { settings },
        ).also { viewModels.add(it) }

        fun asked(): Int = test.routes.count(QUALITY)

        fun request(): OpenQualityRequest = ApiJson.decodeFromString(test.routes.last(QUALITY).body.clone().readUtf8())

        fun refuse(code: ApiErrorCode) =
            test.routes.replace(QUALITY, { MockResponse().setResponseCode(UNAVAILABLE).setBody("""{"code":"$code"}""") })
    }

    /** Opens what it is given at once, unless [opens] says that it can't. Its files have two audio tracks. */
    private class OpeningPlayer : Player {
        override val state = MutableStateFlow(PlayerState())
        val loads = mutableListOf<Load>()
        val audioPicks = mutableListOf<Int>()
        var reopened = 0
        var closed = false
        var opens: (FilmSource) -> Boolean = { true }

        fun runTo(positionS: Double) = state.update { it.copy(positionS = positionS) }

        fun end() = state.update { it.copy(ended = true, playing = false) }

        override fun open(source: FilmSource, startS: Double, paused: Boolean, subtitleUrls: List<String>, tracks: PlaybackTracks) =
            load(source, startS, paused)

        override fun change(source: FilmSource, startS: Double, paused: Boolean) = load(source, startS, paused)

        override fun reopen(startS: Double, paused: Boolean) {
            reopened++
            show(loads.last().copy(startS = startS, paused = paused))
        }

        private fun load(source: FilmSource, startS: Double, paused: Boolean) {
            val load = Load(source, startS, paused)
            loads += load
            state.update { it.copy(open = null, ended = false, failed = false) }
            if (opens(source)) show(load)
        }

        private fun show(load: Load) {
            val audio = if (load.source.inside.isEmpty()) listOf(1, 2) else listOf(1)
            state.value = PlayerState(
                open = load.source.url,
                playing = !load.paused,
                positionS = load.startS,
                durationS = DURATION_S,
                tracks = audio.map { Track(it, TrackKind.Audio, selected = it == (load.source.audio ?: 1)) },
            )
        }

        override fun play() = state.update { it.copy(playing = true) }

        override fun pause() = state.update { it.copy(playing = false) }

        override fun seek(positionS: Double) = runTo(positionS)

        override fun selectAudio(id: Int) {
            audioPicks += id
            state.update { now -> now.copy(tracks = now.tracks.map { it.copy(selected = it.id == id) }) }
        }

        override fun selectSubtitle(id: Int?) = Unit

        override fun setSpeed(speed: Double) = Unit

        override fun setFit(fit: VideoFit) = Unit

        override suspend fun readConnectionStats(): ConnectionStats? = null

        override fun close() {
            closed = true
        }
    }

    private data class Load(val source: FilmSource, val startS: Double, val paused: Boolean)

    /** Answers a test with [answer], once that is there. */
    private class FakeConnection : ConnectionTest {
        var nearby = true
        var asked = 0
        var measured = 0
        var cancelled = false
        val answer = CompletableDeferred<ConnectionSpeed?>()
        private var last: ConnectionSpeed? = null

        override suspend fun latest(): ConnectionSpeed? = last.also { asked++ }

        override suspend fun isNearby(): Boolean = nearby.also { asked++ }

        override suspend fun measure(): ConnectionSpeed? {
            measured++
            var done = false
            try {
                return answer.await().also {
                    last = it
                    done = true
                }
            } finally {
                cancelled = !done
            }
        }
    }

    private class Seat(private val start: PartyStart) : PartySeat {
        override val followed = MutableStateFlow<Player?>(null)
        override val endedWithRoom = MutableStateFlow<Player?>(null)
        override val canSteer = MutableStateFlow(true)
        val presses = mutableListOf<PartyCommandKind>()

        override fun press(kind: PartyCommandKind, atS: Double?) {
            presses += kind
        }

        override fun attach(fileId: Int, player: Player): Boolean {
            followed.value = player
            return true
        }

        override fun startFor(player: Player): PartyStart = start

        override fun isRoomsEnd(durationS: Double): Boolean = false

        override fun detach(player: Player) = Unit
    }

    private companion object {
        const val FILE_ID = 7
        const val QUALITY = "files/$FILE_ID/quality"
        const val DURATION_S = 6_000.0
        const val START_S = 0.0
        const val NO_CONTENT = 204
        const val UNAVAILABLE = 503
        val OFFER = QualityOffer(
            sourceHeight = 2160,
            sourceBitsPerSecond = 18_400_000,
            choices = listOf(
                QualityOption("1080p", 1080, 8_000_000),
                QualityOption("720p", 720, 4_000_000),
                QualityOption("480p", 480, 1_500_000),
            ),
        )
        val MEDIA_INFO = MediaInfoReply(
            fileName = "Heat.mkv",
            sizeBytes = 1000,
            videoTracks = emptyList(),
            audioTracks = listOf(
                MediaAudioTrack(1, "en", isDefault = true, isExternal = false),
                MediaAudioTrack(2, "uk", isDefault = false, isExternal = false),
            ),
            subtitleTracks = emptyList(),
            probedWithFfprobe = true,
        )
    }
}
