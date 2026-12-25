package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModelProvider
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.ConnectionStore
import io.github.feluminais.reelcabin.connect.Joined
import io.github.feluminais.reelcabin.connect.MemoryTokenStore
import io.github.feluminais.reelcabin.connect.SavedConnection
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.downloads.bytes
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.FakeFinder
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.Routes
import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.httpsServer
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.net.openEvents
import io.github.feluminais.reelcabin.net.ping
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class LibrarySessionTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val tokens = MemoryTokenStore()
    private val connections by lazy { ConnectionStore(folder.root.resolve("connection.json")) }
    private val preferences by lazy { Preferences(folder.root.resolve("preferences.json"), main) }
    private val routes = Routes()
    private val server = httpsServer().also { it.dispatcher = routes }

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        Dispatchers.resetMain()
        server.shutdown()
    }

    // The server ends the session as it takes the sign-out, and its events say so before its answer leaves.
    @Test
    fun SignOutFromSettings_WhileTheServerSaysSignedOut_EndsOnConnect() = runTest(main) {
        val account = Account(connections, tokens, main)
        val endpoint = ServerEndpoint("Anna's PC", listOf(server.address), TestCertificate.fingerprint)
        account.save(Joined(endpoint, TestLibrary.TOKEN, "Anna"), "Pixel 9")
        val saved = checkNotNull((account.saved() as Outcome.Ok).value)
        lateinit var session: LibrarySession
        routes.on("ping") { ping() }
            // Open at once. The event comes later, by when the sign-out is on its way.
            .on("events") { openEvents("event: signed-out\n\n").setBodyDelay(EVENT_DELAY_MS, TimeUnit.MILLISECONDS) }
            .on("sign-out") {
                runBlocking { eventually { session.monitor.state.value == ConnectionState.SignedOut } }
                MockResponse().setResponseCode(NO_CONTENT)
            }
        session = session(saved, account, noDownloads())
        // In the session's store, as LibraryApp makes them, so closing the session ends them.
        val connection: ConnectionViewModel =
            ViewModelProvider(session, ConnectionViewModel.factory(session.monitor, session.signOut))[ConnectionViewModel::class.java]
        val settings: SettingsViewModel = ViewModelProvider(
            session,
            SettingsViewModel.factory(account, preferences, session.signOut, session.downloads.all) { emptyList() },
        )[SettingsViewModel::class.java]
        val frames = mutableListOf<Frame>()
        backgroundScope.launch { connection.frame.collect { frames += it } }
        session.monitor.state.first { it == ConnectionState.Connected }

        settings.onSignOut()
        connection.frame.first { it == Frame.Left }
        settings.state.first { !it.signingOut }

        assertTrue(frames.none { it is Frame.Covered }, "Frames: $frames")
        assertEquals(ConnectionState.SignedOut, session.monitor.state.value)
        assertNull(tokens.read())
        assertNull(connections.read())
        eventually { session.watching.isCancelled }
        assertEquals(1, routes.count("sign-out"))
        // What LibraryApp's onLeave does next.
        session.close()
    }

    // The server signed this phone out: the files stay, locked, for the same account to sign in again.
    @Test
    fun RemoteSignOut_LocksNotDeletes() = runTest(main) {
        val account = Account(connections, tokens, main)
        val endpoint = ServerEndpoint("Anna's PC", listOf(server.address), TestCertificate.fingerprint)
        account.save(Joined(endpoint, TestLibrary.TOKEN, "Anna"), "Pixel 9")
        val saved = checkNotNull((account.saved() as Outcome.Ok).value)
        routes.on("ping") { ping() }.on("events") { openEvents("event: signed-out\n\n") }
        val dir = folder.newFolder("downloads")
        val kept = dir.resolve("7.mkv").apply { writeBytes(bytes(1000)) }
        val db = FakeDownloadDb(
            download(fileId = 7, state = DownloadState.Done, doneBytes = 1000, localName = kept.name),
            download(fileId = 8, state = DownloadState.Paused, doneBytes = 300),
        )
        val downloads = repository(db, dir)
        val session = session(saved, account, downloads)
        val connection: ConnectionViewModel =
            ViewModelProvider(session, ConnectionViewModel.factory(session.monitor, session.signOut))[ConnectionViewModel::class.java]

        session.monitor.state.first { it == ConnectionState.SignedOut }
        eventually { db.now.all { it.state == DownloadState.Locked } }

        assertTrue(kept.exists())
        assertNull(downloads.localFile(7))

        // Sign in, on the screen that covers the pages, leads to Connect and keeps them.
        connection.onSignOut()
        connection.frame.first { it == Frame.Left }

        assertTrue(kept.exists())
        assertEquals(listOf(DownloadState.Locked, DownloadState.Locked), db.now.map { it.state })
        session.close()
    }

    // Progress one account left unsent waits for that account: another signing in to the same server never sends it.
    @Test
    fun UnsentProgress_GoesOnlyWithItsOwnAccount() = runTest(main) {
        val account = Account(connections, tokens, main)
        val endpoint = ServerEndpoint("Anna's PC", listOf(server.address), TestCertificate.fingerprint)
        val taking = AtomicBoolean(false)
        routes.on("ping") { ping() }
            .on("events") { openEvents() }
            .on(PROGRESS) { MockResponse().setResponseCode(if (taking.get()) NO_CONTENT else BAD_GATEWAY) }

        val anna = signIn(account, endpoint, "Anna")
        anna.progress.save(FILE_ID, 600.0, 6000.0)
        anna.progress.flush()
        anna.close()
        val tried = routes.count(PROGRESS)

        taking.set(true)
        val ben = signIn(account, endpoint, "Ben")
        ben.progress.flush()

        assertEquals(tried, routes.count(PROGRESS))
        assertNull(ben.progress.waiting(FILE_ID))
        ben.close()

        val again = signIn(account, endpoint, "Anna")
        again.progress.flush()

        assertEquals(tried + 1, routes.count(PROGRESS))
        assertNull(again.progress.waiting(FILE_ID))
        again.close()
    }

    // A film saves its place every 10 s. What follows a send waits for the player to close and then happens once.
    @Test
    fun ProgressSentDuringAFilm_ReadsTheDownloadedTitlesOnceThePlayerCloses() = runTest(main) {
        val account = Account(connections, tokens, main)
        val endpoint = ServerEndpoint("Anna's PC", listOf(server.address), TestCertificate.fingerprint)
        account.save(Joined(endpoint, TestLibrary.TOKEN, "Anna"), "Pixel 9")
        val saved = checkNotNull((account.saved() as Outcome.Ok).value)
        routes.on("ping") { ping() }
            .on("events") { openEvents() }
            .on(PROGRESS) { MockResponse().setResponseCode(NO_CONTENT) }
        val film = download(fileId = FILE_ID, state = DownloadState.Paused, doneBytes = 300)
        val title = "titles/${film.titleId}"
        routes.on(title) { notFound() }
        val session = session(saved, account, repository(FakeDownloadDb(film), folder.newFolder("downloads")))
        session.monitor.state.first { it == ConnectionState.Connected }
        eventually { session.downloads.all.value.isNotEmpty() }

        session.library.playerOpened()
        for (position in listOf(600.0, 610.0)) {
            session.progress.save(FILE_ID, position, 6000.0)
            eventually { session.progress.waiting(FILE_ID) == null }
        }
        assertEquals(0, routes.count(title))

        session.library.playerClosed()
        eventually { routes.count(title) == 1 }
        session.close()
    }

    @Test
    fun AccountChangedEvent_SyncsRenameAndMigratesDownloads() = runTest(main) {
        val account = Account(connections, tokens, main)
        val endpoint = ServerEndpoint("Owner's library", listOf(server.address), TestCertificate.fingerprint)
        account.save(Joined(endpoint, TestLibrary.TOKEN, "Owner"), "CPH2653")
        val saved = checkNotNull((account.saved() as Outcome.Ok).value)
        val dir = folder.newFolder("downloads")
        val db = FakeDownloadDb(
            download(state = DownloadState.Done, owner = Owner("Owner", TestCertificate.fingerprint), localName = "7.mkv"),
        )
        val downloads = repository(db, dir)
        var serverName = "Owner"
        routes.on("ping") { ping() }
            .on("me") { json(MeReply(serverName, serverName)) }
            .on("events") {
                serverName = "Andriko"
                openEvents("event: account-changed\ndata: \n\n")
            }

        val session = session(saved, account, downloads)
        val settings: SettingsViewModel = ViewModelProvider(
            session,
            SettingsViewModel.factory(account, preferences, session.signOut, session.downloads.all, session.accountProfile) { emptyList() },
        )[SettingsViewModel::class.java]

        eventually { session.accountProfile.state.value.accountName == "Andriko" }
        eventually { settings.state.value.accountName == "Andriko" }

        assertEquals("Andriko", connections.read()!!.accountName)
        assertEquals("Andriko", db.now.single().account)
        assertEquals(Owner("Andriko", TestCertificate.fingerprint), session.downloadSource.owner)
        session.close()
    }

    @Test
    fun OutOfSight_TheServerIsLetGoAfterAWhile_AndAskedAgainInFront() = runTest(main) {
        routes.on("ping") { ping() }.on("events") { openEvents() }
        val inFront = MutableStateFlow(true)
        val session = openSession(noDownloads(), inFront)
        session.monitor.state.first { it == ConnectionState.Connected }

        inFront.value = false
        advanceTimeBy(30.seconds)
        assertEquals(ConnectionState.Connected, session.monitor.state.value)
        session.monitor.state.first { it == ConnectionState.Connecting }

        inFront.value = true
        session.monitor.state.first { it == ConnectionState.Connected }
        assertEquals(2, routes.count("events"))
        session.close()
    }

    // It goes on when the server is back, which only the connection tells.
    @Test
    fun OutOfSight_WithADownloadUnderWay_TheServerIsKept() = runTest(main) {
        routes.on("ping") { ping() }.on("events") { openEvents() }
        val inFront = MutableStateFlow(true)
        val film = download(fileId = FILE_ID, state = DownloadState.Paused, doneBytes = 300)
        val session = openSession(repository(FakeDownloadDb(film), folder.newFolder("downloads")), inFront)
        session.monitor.state.first { it == ConnectionState.Connected }
        eventually { session.downloads.all.value.isNotEmpty() }

        inFront.value = false
        advanceTimeBy(5.minutes)
        realWait()

        assertEquals(ConnectionState.Connected, session.monitor.state.value)
        session.close()
    }

    private suspend fun TestScope.openSession(downloads: DownloadsRepository, inFront: Flow<Boolean>): LibrarySession {
        val account = Account(connections, tokens, main)
        val endpoint = ServerEndpoint("Anna's PC", listOf(server.address), TestCertificate.fingerprint)
        account.save(Joined(endpoint, TestLibrary.TOKEN, "Anna"), "Pixel 9")
        return session(checkNotNull((account.saved() as Outcome.Ok).value), account, downloads, inFront)
    }

    private suspend fun TestScope.signIn(account: Account, endpoint: ServerEndpoint, name: String): LibrarySession {
        account.save(Joined(endpoint, TestLibrary.TOKEN, name), "Pixel 9")
        val saved = checkNotNull((account.saved() as Outcome.Ok).value)
        return session(saved, account, noDownloads()).also { session ->
            session.monitor.state.first { it == ConnectionState.Connected }
        }
    }

    private fun TestScope.session(
        saved: SavedConnection,
        account: Account,
        downloads: DownloadsRepository,
        inFront: Flow<Boolean> = flowOf(true),
    ): LibrarySession =
        LibrarySession(saved, account, preferences, FakeFinder(), backgroundScope, folder.root, downloads, inFront, playing = {}) {
            error("No posters here.")
        }

    private fun TestScope.repository(db: FakeDownloadDb, dir: File) =
        DownloadsRepository(db, dir, freeBytes = { 0 }, start = {}, scope = backgroundScope)

    private fun TestScope.noDownloads() = repository(FakeDownloadDb(), folder.root.resolve("none"))

    private companion object {
        const val EVENT_DELAY_MS = 1500L
        const val NO_CONTENT = 204
        const val BAD_GATEWAY = 502
        const val FILE_ID = 7
        const val PROGRESS = "files/$FILE_ID/progress"
    }
}
