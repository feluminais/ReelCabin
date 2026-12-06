package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.downloads.KeptPlaces
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.Progress
import io.github.feluminais.reelcabin.net.ProgressEntry
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.WatchedRequest
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** The outbox against a MockWebServer, on a clock the test sets. */
class ProgressOutboxTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val libraries = mutableListOf<TestLibrary>()
    private var now = Instant.parse("2026-12-03T18:30:00Z")
    private val file: File by lazy { folder.root.resolve("progress/server.json") }

    @After
    fun tearDown() {
        libraries.forEach(TestLibrary::close)
    }

    @Test
    fun EntryIsOnDiskBeforeTheSend() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        val onDiskAtTheSend = CopyOnWriteArrayList<String>()
        test.routes.on(PROGRESS) {
            onDiskAtTheSend += file.readText()
            noContent()
        }
        val outbox = outbox(test)

        outbox.save(FILE_ID, 600.0, 6000.0)
        outbox.flush()

        assertTrue("600.0" in onDiskAtTheSend.single(), onDiskAtTheSend.single())
        assertEquals(ProgressEntry(600.0, 6000.0, null, "2026-12-03T18:30:00Z"), sent(test))
        assertNull(outbox.waiting(FILE_ID))
        assertNull(outbox(test).waiting(FILE_ID))
    }

    // Android ends a process in the background without a word: a new one reads the file and sends what it holds.
    @Test
    fun SurvivesANewProcess() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on(PROGRESS) { noContent() }
        outbox(test).apply {
            save(FILE_ID, 5500.0, 6000.0)
            setWatched(FILE_ID, true)
        }

        val next = outbox(test)

        assertEquals(PendingProgress(FILE_ID, 5500.0, 6000.0, true, now), next.waiting(FILE_ID))
        next.flush()
        assertEquals(ProgressEntry(5500.0, 6000.0, true, "2026-12-03T18:30:00Z"), sent(test))
        assertNull(next.waiting(FILE_ID))
    }

    @Test
    fun SendFails_KeepsTheEntry() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on(PROGRESS) { MockResponse().setResponseCode(BAD_GATEWAY) }
            .on(PROGRESS) { noContent() }
        val outbox = outbox(test)
        outbox.save(FILE_ID, 600.0, 6000.0)

        outbox.flush()

        assertEquals(600.0, outbox.waiting(FILE_ID)?.positionS)
        assertEquals(600.0, outbox(test).waiting(FILE_ID)?.positionS)

        outbox.flush()

        assertEquals(2, test.routes.count(PROGRESS))
        assertNull(outbox.waiting(FILE_ID))
    }

    @Test
    fun NewerEntryForAFileReplacesTheOlder() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on(PROGRESS) { noContent() }
            .on("files/$OTHER_FILE/progress") { noContent() }
        val outbox = outbox(test)
        outbox.save(FILE_ID, 10.0, 6000.0)
        now = now.plusSeconds(10)
        outbox.save(FILE_ID, 20.0, 6000.0)
        outbox.save(OTHER_FILE, 5.0, 50.0)

        assertEquals(20.0, outbox(test).waiting(FILE_ID)?.positionS)
        outbox.flush()

        assertEquals(1, test.routes.count(PROGRESS))
        assertEquals(ProgressEntry(20.0, 6000.0, null, "2026-12-03T18:30:10Z"), sent(test))
        assertEquals(1, test.routes.count("files/$OTHER_FILE/progress"))
    }

    @Test
    fun WatchedAlone_NeverInventsAPosition() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("files/$FILE_ID/watched") { noContent() }
        val outbox = outbox(test)

        outbox.setWatched(FILE_ID, true)
        outbox.flush()

        assertEquals(0, test.routes.count(PROGRESS))
        val sent = test.routes.last("files/$FILE_ID/watched").body.readUtf8()
        assertEquals(WatchedRequest(true, "2026-12-03T18:30:00Z"), ApiJson.decodeFromString<WatchedRequest>(sent))
    }

    // Wi-Fi drops with progress unsent: it goes out once the connection is back, and every save after it goes at once.
    @OptIn(ExperimentalCoroutinesApi::class) // runCurrent is still marked experimental.
    @Test
    fun FlushesWhenTheConnectionReturns() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on(PROGRESS) { noContent() }
        val connection = MutableStateFlow(ConnectionState.Unreachable)
        val outbox = outbox(test)
        backgroundScope.launch { outbox.run(connection) }
        runCurrent()

        outbox.save(FILE_ID, 600.0, 6000.0)
        runCurrent()

        assertEquals(0, test.routes.count(PROGRESS))
        assertEquals(600.0, outbox.waiting(FILE_ID)?.positionS)

        connection.value = ConnectionState.Connected
        eventually { test.routes.count(PROGRESS) == 1 && outbox.waiting(FILE_ID) == null }

        outbox.save(FILE_ID, 610.0, 6000.0)
        eventually { test.routes.count(PROGRESS) == 2 }
        assertEquals(610.0, sent(test).positionS)
    }

    // When the server kept a newer update from another device, flushing a downloaded file stores the server's winning
    // place rather than overwriting the phone's saved place with the stale entry.
    @Test
    fun FlushOfDownloadedFile_KeepsServersNewerWinningPlace() = runTest {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on(PROGRESS) { noContent() }
            .on("files/$FILE_ID") {
                json(
                    FileReply(
                        fileId = FILE_ID,
                        fileName = "Heat.mkv",
                        title = "Heat",
                        durationS = 6000.0,
                        saved = Progress(
                            FILE_ID,
                            positionS = 4200.0,
                            durationS = 6000.0,
                            watched = true,
                            lastPlayed = "2026-12-03T19:00:00Z",
                        ),
                        missing = false,
                    ),
                )
            }
        var remembered: Triple<Double?, Double, Boolean?>? = null
        val places = object : KeptPlaces {
            override fun has(fileId: Int): Boolean = fileId == FILE_ID

            override suspend fun rememberPlace(fileId: Int, positionS: Double?, durationS: Double, watched: Boolean?) {
                remembered = Triple(positionS, durationS, watched)
            }

            override suspend fun rememberTitle(details: TitleDetailsView) = Unit
        }
        val outbox = ProgressOutbox(test.api, file, places = places) { now }
        outbox.save(FILE_ID, 600.0, 6000.0)

        assertTrue(outbox.flush())
        assertEquals(Triple(4200.0, 6000.0, true), remembered)
    }

    // The desktop's name for the same pair, from Composition.cs's Outbox.
    @Test
    fun FileIn_OnePerAccountAndServer() {
        val dir = folder.root
        val anna = ProgressOutbox.fileIn(dir, "ab12cd", "Anna")

        assertEquals(dir.resolve("pending-progress-ca3fddd3dabc1c337b307ccd96766437.json"), anna)
        assertEquals(anna, ProgressOutbox.fileIn(dir, "AB12CD", "Anna"))
        assertNotEquals(anna, ProgressOutbox.fileIn(dir, "ab12cd", "Ben"))
        assertNotEquals(anna, ProgressOutbox.fileIn(dir, "ab12ce", "Anna"))
    }

    private fun outbox(test: TestLibrary) = ProgressOutbox(test.api, file) { now }

    private fun sent(test: TestLibrary): ProgressEntry = ApiJson.decodeFromString(test.routes.last(PROGRESS).body.readUtf8())

    private fun noContent() = MockResponse().setResponseCode(NO_CONTENT)

    private companion object {
        const val FILE_ID = 7
        const val OTHER_FILE = 8
        const val PROGRESS = "files/$FILE_ID/progress"
        const val NO_CONTENT = 204
        const val BAD_GATEWAY = 502
    }
}
