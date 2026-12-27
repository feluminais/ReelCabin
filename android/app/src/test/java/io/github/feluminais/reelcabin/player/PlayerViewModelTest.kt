package io.github.feluminais.reelcabin.player

import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.DownloadsViewModel
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.downloads.LocalVideo
import io.github.feluminais.reelcabin.downloads.bytes
import io.github.feluminais.reelcabin.downloads.source
import io.github.feluminais.reelcabin.library.LibraryRepository
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.FileView
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.NextReply
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.Progress
import io.github.feluminais.reelcabin.net.ProgressEntry
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.openEvents
import io.github.feluminais.reelcabin.net.ping
import io.github.feluminais.reelcabin.party.PartySeat
import io.github.feluminais.reelcabin.party.PartyStart
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.coroutines.yield
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import okio.Buffer
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.time.Instant
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class PlayerViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val player = FakePlayer()
    private val streams = FakeStreams()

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
    fun ResumesAtTheSavedPosition() = runTest(main) {
        val world = world(saved = progress(600.0, watched = false))

        world.viewModel()
        val opened = player.opened.filterNotNull().first()

        assertEquals(600.0, opened.startS)
        assertEquals(streams.handedOut.single(), opened.url)
        assertEquals(false, opened.paused)
    }

    @Test
    fun TheLibrarysChangesWait_WhileThePlayerIsOpen() = runTest(main) {
        val world = world(saved = null)
        val store = ViewModelStore()
        ViewModelProvider.create(store, viewModelFactory { initializer { world.viewModel() } })[PlayerViewModel::class]
        val uncovered = async(start = CoroutineStart.UNDISPATCHED) { world.test.library.awaitNoPlayer() }
        assertFalse(uncovered.isCompleted)

        store.clear()

        uncovered.await()
    }

    @Test
    fun WatchedFile_StartsAtZero() = runTest(main) {
        val world = world(saved = progress(5900.0, watched = true))

        world.viewModel()

        assertEquals(0.0, player.opened.filterNotNull().first().startS)
    }

    @Test
    fun At90Percent_MarksWatched() = runTest(main) {
        val world = world(saved = null)
        world.viewModel()
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = true, positionS = 3000.0, durationS = DURATION))
        eventually { world.outbox.waiting(FILE_ID)?.positionS == 3000.0 }
        assertEquals(null, world.outbox.waiting(FILE_ID)?.watched)

        player.emit(PlayerState(playing = true, positionS = DURATION * 0.9, durationS = DURATION))

        eventually { world.outbox.waiting(FILE_ID)?.watched == true }
        assertEquals(DURATION * 0.9, world.outbox.waiting(FILE_ID)?.positionS)
    }

    @Test
    fun Pause_SavesThePosition() = runTest(main) {
        val world = world(saved = null)
        world.viewModel()
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = true, positionS = 1234.0, durationS = DURATION))
        player.emit(PlayerState(playing = false, positionS = 1236.5, durationS = DURATION))

        eventually { world.outbox.waiting(FILE_ID)?.positionS == 1236.5 }
    }

    @Test
    fun End_OffersTheNextEpisode() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.on("titles/$TITLE_ID/next") { json(NextReply(NEXT_FILE)) }
        val vm = world.viewModel()
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = true, positionS = 6110.0, durationS = DURATION))
        player.emit(PlayerState(playing = false, positionS = 6120.0, durationS = DURATION, ended = true))

        val state = vm.state.first { it.nextFileId != null }
        assertEquals(NEXT_FILE, state.nextFileId)
        assertTrue(state.ended)
        // Sent before the server was asked what comes next, so it doesn't answer with this one.
        val sent = ApiJson.decodeFromString<ProgressEntry>(world.test.routes.last(PROGRESS).body.readUtf8())
        assertEquals(true, sent.watched)
        assertEquals(6120.0, sent.positionS)
    }

    @Test
    fun Speed_Changes() = runTest(main) {
        val viewModel = world(saved = null).viewModel()
        player.opened.filterNotNull().first()

        viewModel.onSpeedPicked(1.5)

        assertEquals(listOf(1.5), player.speeds)
        assertEquals(1.5, viewModel.state.value.speed)
    }

    // The room plays everyone at one speed.
    @Test
    fun InASession_SpeedStaysAtNormal() = runTest(main) {
        val viewModel = world(saved = null).viewModel(party = FakeSeat(PartyStart(0.0, paused = true)))
        player.opened.filterNotNull().first()
        viewModel.state.first { it.inRoom }

        viewModel.onSpeedPicked(2.0)

        assertEquals(emptyList(), player.speeds)
        assertEquals(1.0, viewModel.state.value.speed)
    }

    @Test
    fun InASession_OpensWhereTheRoomIs() = runTest(main) {
        val world = world(saved = progress(600.0, watched = false))

        world.viewModel(party = FakeSeat(PartyStart(1500.0, paused = true)))
        val opened = player.opened.filterNotNull().first()

        assertEquals(1500.0, opened.startS)
        assertEquals(true, opened.paused)
    }

    @Test
    fun InASession_AWatchedFileWithASavedPlace_OpensWhereTheRoomIs() = runTest(main) {
        val world = world(saved = progress(DURATION - 4, watched = true))

        world.viewModel(party = FakeSeat(PartyStart(0.0, paused = true)))
        val opened = player.opened.filterNotNull().first()

        assertEquals(0.0, opened.startS)
        assertEquals(true, opened.paused)
    }

    @Test
    fun InASession_AfterTheEnd_PlaysAgainFromWhereTheRoomSends() = runTest(main) {
        val world = world(saved = null)
        val seat = FakeSeat(PartyStart(0.0, paused = true))
        val vm = world.viewModel(party = seat)
        player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = false, positionS = DURATION, durationS = DURATION, ended = true))
        seat.endedWithRoom.value = player
        vm.state.first { it.ended }
        seat.endedWithRoom.value = null

        player.emit(PlayerState(playing = true, positionS = 0.0, durationS = DURATION))
        player.emit(PlayerState(playing = false, positionS = 42.0, durationS = DURATION))

        assertFalse(vm.state.first { !it.ended }.ended)
        eventually { world.outbox.waiting(FILE_ID)?.positionS == 42.0 }
    }

    // A stream cut short, or a player opened past the end: the session sends it back to the room.
    @Test
    fun InASession_AnEndAwayFromTheRoom_KeepsNothing() = runTest(main) {
        // Nothing leaves the outbox, so all that was saved stays readable there.
        val world = world(saved = null, sends = false)
        val vm = world.viewModel(party = FakeSeat(PartyStart(0.0, paused = true)))
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = false, positionS = DURATION, durationS = DURATION, ended = true))
        // The view model takes the end in before the session's seek moves the player.
        yield()
        player.emit(PlayerState(playing = false, positionS = 30.0, durationS = DURATION))

        eventually { world.outbox.waiting(FILE_ID)?.positionS == 30.0 }
        assertNull(world.outbox.waiting(FILE_ID)?.watched)
        assertFalse(vm.state.value.ended)
    }

    @Test
    fun InASession_AnEndWithTheRoom_IsKeptAsAlone() = runTest(main) {
        val world = world(saved = null)
        val seat = FakeSeat(PartyStart(0.0, paused = true))
        val vm = world.viewModel(party = seat)
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = true, positionS = 6110.0, durationS = DURATION))
        player.emit(PlayerState(playing = false, positionS = 6120.0, durationS = DURATION, ended = true))
        seat.endedWithRoom.value = player

        vm.state.first { it.ended }
        eventually { world.outbox.waiting(FILE_ID)?.positionS == 6120.0 }
        assertEquals(true, world.outbox.waiting(FILE_ID)?.watched)
    }

    // The session moves the player itself, together with telling the room.
    @Test
    fun InASession_WhatIsPressed_GoesToTheSession() = runTest(main) {
        val world = world(saved = null)
        val seat = FakeSeat(PartyStart(0.0, paused = false))
        val vm = world.viewModel(party = seat)
        player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 100.0, durationS = DURATION))
        yield()

        vm.onPlayPause()
        vm.onSkip(10.0)
        vm.onSeek(DURATION + 50)

        val expected = listOf(PartyCommandKind.Pause to null, PartyCommandKind.Seek to 110.0, PartyCommandKind.Seek to DURATION)
        assertEquals(expected, seat.presses)
        assertEquals(0, player.pauses)
    }

    @Test
    fun CanSteer_IsTheRoomsToSay_OnlyInASession() = runTest(main) {
        val world = world(saved = null)
        val seat = FakeSeat(PartyStart(0.0, paused = false))
        val vm = world.viewModel(party = seat)
        assertTrue(vm.state.first { it.inRoom }.canSteer)

        seat.canSteer.value = false
        vm.state.first { !it.canSteer }

        seat.followed.value = null
        vm.state.first { it.canSteer }
    }

    // The player says it ended once. The room reaches the end after.
    @Test
    fun InASession_SkippedToTheEnd_EndsOnceTheRoomIsThere() = runTest(main) {
        val world = world(saved = null, sends = false)
        val seat = FakeSeat(PartyStart(0.0, paused = false))
        val vm = world.viewModel(party = seat)
        player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 100.0, durationS = DURATION))
        yield()

        player.emit(PlayerState(playing = false, positionS = DURATION, durationS = DURATION, ended = true))
        yield()
        assertFalse(vm.state.value.ended)
        assertNull(world.outbox.waiting(FILE_ID)?.watched)

        seat.endedWithRoom.value = player

        assertTrue(vm.state.first { it.ended }.ended)
        eventually { world.outbox.waiting(FILE_ID)?.positionS == DURATION }
        assertEquals(true, world.outbox.waiting(FILE_ID)?.watched)
    }

    @Test
    fun InASession_OutOfSight_PlaysOnUntilTheSessionLetsGo() = runTest(main) {
        val world = world(saved = null)
        val seat = FakeSeat(PartyStart(0.0, paused = false))
        val vm = world.viewModel(party = seat)
        player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 1234.0, durationS = DURATION))

        vm.onLeft()
        assertEquals(0, player.pauses)

        seat.followed.value = null
        eventually { player.pauses == 1 }
    }

    @Test
    fun InASession_End_LeavesTheNextEpisodeToTheRoom() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.on("titles/$TITLE_ID/next") { json(NextReply(NEXT_FILE)) }
        val seat = FakeSeat(PartyStart(0.0, paused = false))
        val vm = world.viewModel(party = seat)
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = true, positionS = 6110.0, durationS = DURATION))
        player.emit(PlayerState(playing = false, positionS = 6120.0, durationS = DURATION, ended = true))
        seat.endedWithRoom.value = player

        val state = vm.state.first { it.ended }
        assertNull(state.nextFileId)
        assertTrue(world.test.routes.requests.none { it.path.orEmpty().endsWith("titles/$TITLE_ID/next") })
    }

    @Test
    fun StreamFailure_ClosesWithTheReason_AndDoesNotMarkWatched() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.on("titles/$TITLE_ID/next") { json(NextReply(NEXT_FILE)) }
        val vm = world.viewModel()
        val opened = player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 3000.0, durationS = DURATION))
        eventually { world.outbox.waiting(FILE_ID)?.positionS == 3000.0 }

        // The proxy raises the failure before it drops the player's connection.
        streams.fail(opened.url, ApiErrorCode.StreamStopped)
        assertEquals(PlayerProblem.Stopped, vm.state.first { it.problem != null }.problem)
        // What a player does with a stream that broke: it reads the end of what it got as the end of the file.
        player.emit(PlayerState(playing = false, positionS = 3010.0, durationS = DURATION, ended = true))

        assertTrue(player.closed)
        assertEquals(false, vm.state.value.ended)
        assertEquals(3000.0, world.outbox.waiting(FILE_ID)?.positionS)
        assertNotEquals(true, world.outbox.waiting(FILE_ID)?.watched)
        assertEquals(0, world.test.routes.count("titles/$TITLE_ID/next"))
        assertEquals(null, vm.state.value.nextFileId)
    }

    // The floating window closed, the phone asleep for an hour: the idle stream is gone by the time the app is opened.
    @Test
    fun ConnectionLostOutOfSight_OpensAgainPausedWhereItStopped_OnReturn() = runTest(main) {
        val world = world(saved = null)
        val vm = world.viewModel()
        val opened = player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 3000.0, durationS = DURATION))
        vm.onLeft()
        player.emit(PlayerState(playing = false, positionS = 3004.0, durationS = DURATION))
        val asked = world.test.routes.count("files/$FILE_ID")

        streams.fail(opened.url, ApiErrorCode.Unreachable)
        // The server isn't asked while nobody is looking.
        yield()
        assertEquals(asked, world.test.routes.count("files/$FILE_ID"))
        assertNull(vm.state.value.problem)
        assertFalse(player.closed)

        vm.onShown()

        assertEquals(Reopened(3004.0, paused = true), player.reopened.filterNotNull().first())
        assertFalse(vm.state.first { !it.loading }.ended)
        assertNull(vm.state.value.problem)
        assertEquals(emptyList(), streams.released)
    }

    @Test
    fun ConnectionLostWhilePlaying_PlaysOnOnceTheServerAnswers() = runTest(main) {
        val world = world(saved = null)
        val vm = world.viewModel()
        val opened = player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 3000.0, durationS = DURATION))
        // Twice out of reach, then back.
        world.test.routes.replace("files/$FILE_ID", ::dropped, ::dropped, { json(file(saved = null)) })

        streams.fail(opened.url, ApiErrorCode.Unreachable)
        // What the player makes of a broken stream: the end of the file, well before it.
        player.emit(PlayerState(playing = false, positionS = 3010.0, durationS = DURATION, ended = true))

        assertEquals(false, player.reopened.filterNotNull().first().paused)
        val state = vm.state.first { !it.loading }
        assertFalse(state.ended)
        assertNull(state.problem)
        assertNotEquals(true, world.outbox.waiting(FILE_ID)?.watched)
    }

    @Test
    fun ConnectionLost_AndTheServerStaysAway_ClosesWithTheReason() = runTest(main) {
        val world = world(saved = null)
        val vm = world.viewModel()
        val opened = player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 3000.0, durationS = DURATION))
        world.test.server.shutdown()

        streams.fail(opened.url, ApiErrorCode.Unreachable)

        assertEquals(PlayerProblem.Unreachable, vm.state.first { it.problem != null }.problem)
        assertTrue(player.closed)
        assertNull(player.reopened.value)
        assertEquals(3000.0, world.outbox.waiting(FILE_ID)?.positionS)
    }

    // The server answers, yet the stream breaks every time: it can't go round for good.
    @Test
    fun AStreamThatKeepsBreaking_ClosesWithTheReason() = runTest(main) {
        val vm = world(saved = null).viewModel()
        val opened = player.opened.filterNotNull().first()
        player.emit(PlayerState(playing = true, positionS = 3000.0, durationS = DURATION))

        repeat(RECONNECTS) {
            player.reopened.value = null
            // Two requests were open: that is one loss.
            streams.fail(opened.url, ApiErrorCode.Unreachable)
            streams.fail(opened.url, ApiErrorCode.Unreachable)
            player.reopened.filterNotNull().first()
        }
        streams.fail(opened.url, ApiErrorCode.Unreachable)

        assertEquals(PlayerProblem.Unreachable, vm.state.first { it.problem != null }.problem)
    }

    // Android ended the app in the background: the player's page is back before the phone's network is.
    @Test
    fun ServerOutOfReachForAMoment_StillOpens() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.replace("files/$FILE_ID", ::dropped, { json(file(progress(600.0, watched = false))) })

        val vm = world.viewModel()

        assertEquals(600.0, player.opened.filterNotNull().first().startS)
        assertNull(vm.state.value.problem)
    }

    @Test
    fun Offline_ListsAndPlaysTheLocalFile() = runTest(main) {
        val world = world(saved = null, extras = SUBTITLE)
        val downloads = downloaded(world)
        // The server is gone: nothing below may need it.
        world.test.server.shutdown()

        val list = viewModels.add(
            DownloadsViewModel(downloads, source(world.test.api), notifications = { false }, io = main),
        )
        val listed = list.state.first { it.titles.isNotEmpty() }.titles.single()
        assertEquals("The Wire", listed.name)
        assertEquals(DownloadState.Done, listed.files.single().state)

        val vm = world.viewModel(downloads)
        val opened = player.opened.filterNotNull().first()

        assertEquals(folder.root.resolve("downloads/$FILE_ID.mkv").path, opened.url)
        assertEquals(listOf(folder.root.resolve("downloads/$FILE_ID-0.srt").path), opened.subtitleUrls)
        assertEquals(emptyList(), streams.handedOut)
        assertEquals("The Wire", vm.state.value.title)
        assertEquals("S01E02", vm.state.value.episode)
    }

    // No connection and nothing in the outbox: the place saved with the download, from when it was watched online.
    @Test
    fun Offline_StartsAtThePlaceSavedWithTheDownload() = runTest(main) {
        val world = world(saved = progress(600.0, watched = false))

        world.viewModel(local(positionS = 26.125))

        assertEquals(26.125, player.opened.filterNotNull().first().startS)
        assertEquals(0, world.test.routes.count("files/$FILE_ID"))
    }

    @Test
    fun Connected_ADownload_StartsAtThePlaceTheServerHas() = runTest(main) {
        val world = world(saved = progress(600.0, watched = false))
        connect(world)

        world.viewModel(local(positionS = 26.125))

        assertEquals(600.0, player.opened.filterNotNull().first().startS)
    }

    // The connection was just lost and nothing has said so yet: a downloaded film doesn't wait for the request to give up.
    @Test
    fun Connected_ToAServerThatStaysSilent_StartsAtThePlaceSavedWithTheDownload() = runTest(main) {
        val world = world(saved = null)
        val late = json(file(progress(600.0, watched = false))).setHeadersDelay(SILENT_S, TimeUnit.SECONDS)
        world.test.routes.replace("files/$FILE_ID", { late })
        connect(world)

        world.viewModel(local(positionS = 26.125))

        assertEquals(26.125, player.opened.filterNotNull().first().startS)
    }

    private suspend fun TestScope.connect(world: World) {
        world.test.routes.on("ping") { ping() }.on("events") { openEvents() }
        backgroundScope.launch { world.test.monitor.run() }
        world.test.monitor.state.first { it == ConnectionState.Connected }
    }

    @Test
    fun Credits_ComeWithTheFile_AndStayWithADownload() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.replace("files/$FILE_ID", { json(file(null).copy(creditsStartS = 3_000.0)) })
        assertEquals(3_000.0, world.viewModel().state.first { !it.loading }.creditsStartS)

        val downloads = downloaded(world)
        world.test.server.shutdown()

        assertEquals(3_000.0, world.viewModel(downloads).state.first { !it.loading }.creditsStartS)
    }

    // A place played offline since is newer than the one saved with the download.
    @Test
    fun Offline_OutboxPlaceWins() = runTest(main) {
        val world = world(saved = null)
        world.outbox.save(FILE_ID, 40.0, DURATION)

        world.viewModel(local(positionS = 26.125))

        assertEquals(40.0, player.opened.filterNotNull().first().startS)
    }

    // Downloaded at one place, watched further online: offline, with the outbox empty, it starts where the server took it.
    @Test
    fun Offline_StartsAtThePlaceTheServerTookAfterTheDownload() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.on("titles/$TITLE_ID") { json(details(positionS = 10.0)) }
        val downloads = downloaded(world)
        val outbox = ProgressOutbox(world.test.api, folder.root.resolve("sent.json"), places = downloads) { NOW }

        outbox.save(FILE_ID, 50.0, DURATION)
        outbox.flush()
        assertNull(outbox.waiting(FILE_ID))
        World(world.test, outbox).viewModel(downloads)

        assertEquals(50.0, player.opened.filterNotNull().first().startS)
    }

    // The title page read online after the download: offline, the file starts at the place it showed.
    @Test
    fun Offline_StartsAtThePlaceOfTheLastTitleRead() = runTest(main) {
        val world = world(saved = null)
        world.test.routes.on("titles/$TITLE_ID") { json(details(positionS = 10.0)) }
            .on("titles/$TITLE_ID") { json(details(positionS = 77.0)) }
        val downloads = downloaded(world)
        val library = LibraryRepository(world.test.api, world.test.monitor, backgroundScope, places = downloads)

        assertEquals(77.0, (library.title(TITLE_ID) as Outcome.Ok).value?.files?.single()?.positionS)
        world.viewModel(downloads)

        assertEquals(77.0, player.opened.filterNotNull().first().startS)
    }

    @Test
    fun OfflineProgress_GoesToTheOutbox() = runTest(main) {
        val world = world(saved = null, sends = false)
        val downloads = downloaded(world)
        // The server can't take the first send, and takes the second.
        world.test.routes.on(PROGRESS) { MockResponse().setResponseCode(BUSY).setBody("""{"code":"Busy"}""") }
            .on(PROGRESS) { MockResponse().setResponseCode(NO_CONTENT) }
        world.viewModel(downloads)
        player.opened.filterNotNull().first()

        player.emit(PlayerState(playing = true, positionS = 1234.0, durationS = DURATION))
        player.emit(PlayerState(playing = false, positionS = 1236.5, durationS = DURATION))
        eventually { world.outbox.waiting(FILE_ID)?.positionS == 1236.5 }

        world.outbox.flush()
        assertEquals(1236.5, world.outbox.waiting(FILE_ID)?.positionS)

        world.outbox.flush()
        assertNull(world.outbox.waiting(FILE_ID))
        val sent = ApiJson.decodeFromString<ProgressEntry>(world.test.routes.last(PROGRESS).body.readUtf8())
        assertEquals(1236.5, sent.positionS)
        assertEquals(emptyList(), streams.handedOut)
    }

    /** A downloaded file with the place saved with it. The monitor isn't running, so the library counts as offline. */
    private fun local(positionS: Double) = LocalDownloads { id ->
        if (id != FILE_ID) return@LocalDownloads null
        LocalVideo(folder.root.resolve("$FILE_ID.mkv"), "The Wire", "S01E02", emptyList(), positionS, DURATION, watched = false)
    }

    /** The file and its subtitle downloaded while the server was there. */
    private suspend fun TestScope.downloaded(world: World): DownloadsRepository {
        val content = bytes(SIZE)
        world.test.routes.on("me") { json(MeReply("Anna", "Owner")) }
            .on("files/$FILE_ID/download") { MockResponse().setHeader("ETag", "\"$VERSION\"").setBody(Buffer().write(content)) }
            .on("files/$FILE_ID/extras/0") { MockResponse().setBody(SUBTITLE_TEXT) }
        val downloads = DownloadsRepository(
            FakeDownloadDb(),
            folder.root.resolve("downloads"),
            freeBytes = { FREE },
            start = {},
            scope = backgroundScope,
        )
        assertNull(downloads.enqueue(source(world.test.api), TITLE_ID, listOf(FILE_ID)))
        downloads.runQueue(source(world.test.api))
        downloads.all.first { it.singleOrNull()?.state == DownloadState.Done }
        return downloads
    }

    @Test
    fun ResumeAt_PicksNewerOfServerAndPendingByUtcClock() {
        val serverLater = file(Progress(FILE_ID, 2400.0, DURATION, watched = false, lastPlayed = "2026-12-03T19:00:00Z"))
        val olderPending = PendingProgress(FILE_ID, 900.0, DURATION, watched = null, at = Instant.parse("2026-12-03T18:30:00Z"))
        val newerPending = PendingProgress(FILE_ID, 3100.0, DURATION, watched = null, at = Instant.parse("2026-12-03T19:30:00Z"))

        assertEquals(2400.0, resumeAt(serverLater, olderPending))
        assertEquals(3100.0, resumeAt(serverLater, newerPending))
    }

    private fun TestScope.world(saved: Progress?, extras: String = "[]", sends: Boolean = true): World {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("files/$FILE_ID") { json(file(saved)) }
            .on("files/$FILE_ID/extras") { json(extras) }
            .on("files/$FILE_ID/watched") { MockResponse().setResponseCode(NO_CONTENT) }
        if (sends) test.routes.on(PROGRESS) { MockResponse().setResponseCode(NO_CONTENT) }
        return World(test, ProgressOutbox(test.api, folder.root.resolve("progress.json")) { NOW })
    }

    private inner class World(val test: TestLibrary, val outbox: ProgressOutbox) {
        fun viewModel(downloads: LocalDownloads = LocalDownloads { null }, party: PartySeat? = null) =
            PlayerViewModel(test.library, streams, outbox, player, TITLE_ID, FILE_ID, downloads, io = main, party = party)
                .also { viewModels.add(it) }
    }

    /** The server, or the way to it, is gone while this is asked. */
    private fun dropped() = MockResponse().setSocketPolicy(SocketPolicy.DISCONNECT_AFTER_REQUEST)

    private fun file(saved: Progress?) = FileReply(
        fileId = FILE_ID,
        fileName = "The Wire S01E02.mkv",
        title = "The Wire",
        episodeLabel = "S01E02",
        durationS = DURATION,
        saved = saved,
        missing = false,
        sizeBytes = SIZE.toLong(),
        version = VERSION,
    )

    private fun details(positionS: Double) = TitleDetailsView(
        titleId = TITLE_ID,
        kind = TitleKind.Movie,
        name = "The Wire",
        offline = false,
        hidden = false,
        missing = false,
        seasons = emptyList(),
        files = listOf(FileView(FILE_ID, "The Wire.mkv", "The Wire.mkv", false, false, positionS, DURATION, false)),
    )

    private fun progress(positionS: Double, watched: Boolean) =
        Progress(FILE_ID, positionS, DURATION, watched, lastPlayed = "2026-12-02T18:30:00Z")

    private class FakePlayer : Player {
        private val _state = MutableStateFlow(PlayerState())
        override val state: StateFlow<PlayerState> = _state.asStateFlow()
        val opened = MutableStateFlow<Opened?>(null)
        val reopened = MutableStateFlow<Reopened?>(null)
        var closed = false
        var pauses = 0
        val speeds = mutableListOf<Double>()

        fun emit(next: PlayerState) {
            _state.value = next
        }

        override fun open(source: FilmSource, startS: Double, paused: Boolean, subtitleUrls: List<String>, tracks: PlaybackTracks) {
            opened.value = Opened(source.url, startS, paused, subtitleUrls)
        }

        override fun change(source: FilmSource, startS: Double, paused: Boolean) = Unit

        override fun reopen(startS: Double, paused: Boolean) {
            _state.value = _state.value.copy(ended = false, failed = false)
            reopened.value = Reopened(startS, paused)
        }

        override fun play() = Unit

        override fun pause() {
            pauses++
        }

        override fun seek(positionS: Double) = Unit

        override fun selectAudio(id: Int) = Unit

        override fun selectSubtitle(id: Int?) = Unit

        override fun setSpeed(speed: Double) {
            speeds += speed
        }

        override fun setFit(fit: VideoFit) = Unit

        override suspend fun readConnectionStats(): ConnectionStats? = null

        override fun close() {
            closed = true
        }
    }

    /** A session on [FILE_ID] that the room puts at [start]. The room reaches the end when a test sets [endedWithRoom]. */
    private class FakeSeat(private val start: PartyStart) : PartySeat {
        override val followed = MutableStateFlow<Player?>(null)
        override val endedWithRoom = MutableStateFlow<Player?>(null)
        override val canSteer = MutableStateFlow(true)
        val detached = mutableListOf<Player>()
        val presses = mutableListOf<Pair<PartyCommandKind, Double?>>()

        override fun press(kind: PartyCommandKind, atS: Double?) {
            presses += kind to atS
        }

        override fun attach(fileId: Int, player: Player): Boolean {
            if (fileId != FILE_ID) return false
            followed.value = player
            return true
        }

        override fun startFor(player: Player): PartyStart? = start.takeIf { followed.value === player }

        override fun isRoomsEnd(durationS: Double): Boolean = false

        override fun detach(player: Player) {
            detached += player
            followed.value = null
        }
    }

    private data class Opened(val url: String, val startS: Double, val paused: Boolean, val subtitleUrls: List<String>)

    private data class Reopened(val startS: Double, val paused: Boolean)

    private companion object {
        const val TITLE_ID = 3
        const val FILE_ID = 7
        const val NEXT_FILE = 8
        const val RECONNECTS = 3
        const val SILENT_S = 3L
        const val DURATION = 6120.0
        const val PROGRESS = "files/$FILE_ID/progress"
        const val NO_CONTENT = 204
        const val BUSY = 503
        const val SIZE = 1_000_000
        const val VERSION = "f4240-8dd31d0f0c4a000"
        const val FREE = 1L shl 40
        const val SUBTITLE = """[{"n":0,"kind":"Subtitle","name":"The Wire S01E02.en.srt","sizeBytes":30}]"""
        const val SUBTITLE_TEXT = "1\n00:00:01,000 --> 00:00:02,000\nHello\n"
        val NOW: Instant = Instant.parse("2026-12-03T18:30:00Z")
    }
}
