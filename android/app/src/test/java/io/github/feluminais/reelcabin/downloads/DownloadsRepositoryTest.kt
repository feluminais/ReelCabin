package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ExtraKind
import io.github.feluminais.reelcabin.net.ExtraReply
import io.github.feluminais.reelcabin.net.FileView
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.SmallerCopyProgress
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import okio.Buffer
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

class DownloadsRepositoryTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val libraries = mutableListOf<TestLibrary>()
    private val dir by lazy { folder.newFolder("downloads") }
    private var free = 1L shl 40
    private var starts = 0
    private var tick = 0L

    @After
    fun tearDown() {
        libraries.forEach(TestLibrary::close)
    }

    // Refused before anything is queued or asked for, while the free space is under what all of it needs.
    @Test
    fun ShortOfSpace_IsRefusedUpFront() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = 1000)) }
            .on("files/12") { json(fileReply(fileId = 12, sizeBytes = 2000)) }
        // 500 bytes of this one are still to come.
        val db = FakeDownloadDb(download(fileId = 7, sizeBytes = 1000, doneBytes = 500))
        val downloads = repository(db)
        val needed = 500L + 1000 + 2000 + DownloadsRepository.MARGIN_BYTES

        free = 0
        assertEquals(DownloadProblem.NoSpace, downloads.enqueue(source(test.api), TITLE_ID, listOf(11, 12)))
        free = needed - 1
        assertEquals(DownloadProblem.NoSpace, downloads.enqueue(source(test.api), TITLE_ID, listOf(11, 12)))

        assertEquals(listOf(7), db.now.map { it.fileId })
        assertEquals(0, starts)
        assertEquals(0, test.routes.count("files/11/download"))

        free = needed
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11, 12)))

        assertEquals(listOf(7, 11, 12), db.now.map { it.fileId })
        assertEquals(1, starts)
    }

    @Test
    fun DownloadsOff_IsRefused_WithTheReason() = runTest {
        val test = library(canDownload = false)
        test.routes.on("files/11") { json(fileReply(fileId = 11)) }
        val db = FakeDownloadDb()

        val refused = repository(db).enqueue(source(test.api), TITLE_ID, listOf(11))

        assertEquals(DownloadProblem.DownloadsOff, refused)
        assertEquals(emptyList(), db.now)
        assertEquals(0, starts)
    }

    // A server from before downloads sends a file with no size or version stamp: the PC needs updating.
    @Test
    fun ServerWithoutVersions_IsRefused_AsBehind() = runTest {
        val test = library()
        test.routes.on("files/11") { json("""{"fileId":11,"fileName":"Heat.mkv","title":"Heat","missing":false}""") }
        val db = FakeDownloadDb()

        val refused = repository(db).enqueue(source(test.api), TITLE_ID, listOf(11))

        assertEquals(DownloadProblem.ServerBehind, refused)
        assertEquals(emptyList(), db.now)
        assertEquals(0, starts)
    }

    // The owner turns downloads off while one is under way: the cut connection is tried again, and the answer says why.
    @Test
    fun `403MidDownload_FailsWithTheReason`() = runTest {
        val content = bytes(SIZE)
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = SIZE.toLong())) }
            .on("files/11/download") {
                MockResponse().setBody(Buffer().write(content)).setSocketPolicy(SocketPolicy.DISCONNECT_DURING_RESPONSE_BODY)
            }
            .on("files/11/download") { MockResponse().setResponseCode(FORBIDDEN).setBody("""{"code":"DownloadsOff"}""") }
        val db = FakeDownloadDb()
        val downloads = repository(db)
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11)))

        downloads.runQueue(source(test.api))

        val failed = db.now.single()
        assertEquals(DownloadState.Failed, failed.state)
        assertEquals(DownloadProblem.DownloadsOff, failed.reason)
        assertEquals(2, test.routes.count("files/11/download"))
        assertNull(downloads.localFile(11))
    }

    @Test
    fun Season_QueuesEveryEpisodeOnce() = runTest {
        val test = library()
        (11..14).forEach { id -> test.routes.on("files/$id") { json(fileReply(fileId = id, episodeLabel = "S01E${id - 10}")) } }
        val db = FakeDownloadDb()
        val downloads = repository(db)

        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11, 12, 13)))
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(12, 13, 14, 14)))

        assertEquals(listOf(11, 12, 13, 14), db.now.map { it.fileId })
        assertEquals(listOf("S01E1", "S01E2", "S01E3", "S01E4"), db.now.map { it.episodeLabel })
        assertEquals(setOf(DownloadState.Queued), db.now.map { it.state }.toSet())
        assertEquals(setOf(TITLE_ID), db.now.map { it.titleId }.toSet())
        assertEquals(setOf(ANNA.account), db.now.map { it.account }.toSet())
        // A file already queued isn't asked about again.
        assertEquals(1, test.routes.count("files/12"))
        assertEquals(1, test.routes.count("files/14"))
    }

    // Only subtitles are kept: nothing plays an audio file, and one can be hundreds of MB. A "subtitle" past the cap is
    // left out too.
    @Test
    fun Extras_KeepsSubtitlesOnly_WithinTheCap() = runTest {
        val test = library()
        val extras = listOf(
            ExtraReply(0, ExtraKind.Audio, "The Wire S01E02.ac3", 300_000_000),
            ExtraReply(1, ExtraKind.Subtitle, "The Wire S01E02.en.srt", SUBTITLE.length.toLong()),
            ExtraReply(2, ExtraKind.Subtitle, "The Wire S01E02.big.srt", DownloadFolder.MAX_EXTRA_BYTES + 1),
        )
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = SIZE.toLong())) }
            .on("files/11/download") { MockResponse().setBody(Buffer().write(bytes(SIZE))) }
            .on("files/11/extras") { json(extras) }
            .on("files/11/extras/0") { MockResponse().setBody("audio") }
            .on("files/11/extras/1") { MockResponse().setBody(SUBTITLE) }
            .on("files/11/extras/2") { MockResponse().setBody("big") }
        val db = FakeDownloadDb()
        val downloads = repository(db)
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11)))

        downloads.runQueue(source(test.api))

        assertEquals(DownloadState.Done, db.now.single().state)
        assertEquals(SUBTITLE, dir.resolve("11-1.srt").readText())
        assertFalse(dir.resolve("11-0.ac3").exists())
        assertFalse(dir.resolve("11-2.srt").exists())
        assertEquals(0, test.routes.count("files/11/extras/0"))
        assertEquals(0, test.routes.count("files/11/extras/2"))
    }

    // Anything the run didn't expect, here a database that refuses a write, fails that file and leaves the app running.
    @Test
    fun UnexpectedError_FailsTheFile() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = SIZE.toLong())) }
        val db = object : FakeDownloadDb() {
            var refused = false

            override suspend fun update(downloads: List<Download>) {
                if (!refused && downloads.any { it.state == DownloadState.Running }) {
                    refused = true
                    error("The database is full.")
                }
                super.update(downloads)
            }
        }
        val downloads = repository(db)
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11)))

        downloads.runQueue(source(test.api))

        assertEquals(DownloadState.Failed, db.now.single().state)
        assertEquals(DownloadProblem.Failed, db.now.single().reason)
    }

    // A database that refuses every write can't even mark the file failed: the run ends rather than try it forever.
    @Test
    fun RefusedWrites_EndTheRun() = runTest {
        val test = library()
        val db = object : FakeDownloadDb(download(fileId = 11, sizeBytes = SIZE.toLong())) {
            var running = 0

            override suspend fun update(downloads: List<Download>) {
                if (downloads.any { it.state == DownloadState.Running }) running++
                // Gives in past a few tries, so a run that goes round and round still ends and the count shows it.
                if (running <= GIVE_IN) error("The database is full.")
                super.update(downloads)
            }
        }

        repository(db).runQueue(source(test.api))

        assertEquals(1, db.running)
        assertEquals(DownloadState.Queued, db.now.single().state)
    }

    // With no connection, a downloaded file starts where the details saved with it say.
    @Test
    fun Local_CarriesThePlaceSavedWithTheDownload() = runTest {
        dir.resolve("7.mkv").writeBytes(bytes(1000))
        val details = TitleDetailsView(
            titleId = TITLE_ID,
            kind = TitleKind.Movie,
            name = "The Wire",
            offline = false,
            hidden = false,
            missing = false,
            seasons = emptyList(),
            files = listOf(FileView(7, "The Wire.mkv", "The Wire.mkv", false, false, 26.125, 3600.0, false)),
        )
        dir.resolve("titles").mkdirs()
        dir.resolve("titles/$TITLE_ID.json").writeText(ApiJson.encodeToString(details))
        val downloads = repository(FakeDownloadDb(download(state = DownloadState.Done, doneBytes = 1000, localName = "7.mkv")))
        downloads.all.first { it.isNotEmpty() }

        val local = checkNotNull(downloads.local(7))

        assertEquals(26.125, local.positionS)
        assertEquals(3600.0, local.durationS)
        assertTrue(!local.watched)
    }

    // Asked once for a season, with the sum of each quality. An episode that has no lower quality comes as it is.
    @Test
    fun Quality_IsChosenOnce_AndEachFileKeepsWhatItCanHave() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = GB).copy(quality = OFFER)) }
            .on("files/12") { json(fileReply(fileId = 12, sizeBytes = 1000)) }
        val db = FakeDownloadDb()
        val asked = mutableListOf<List<DownloadChoice>>()

        val refused = repository(db).enqueue(source(test.api), TITLE_ID, listOf(11, 12)) { choices ->
            asked += choices
            choices.last()
        }

        assertNull(refused)
        val choices = listOf(
            DownloadChoice(null, null, GB + 1000),
            DownloadChoice("1080p", 1080, 360_000_000L + 1000),
            DownloadChoice("720p", 720, 180_000_000L + 1000),
        )
        assertEquals(listOf(choices), asked)
        assertEquals(listOf("720p", null), db.now.map { it.quality })
        assertEquals(listOf(180_000_000L, 1000L), db.now.map { it.sizeBytes })
    }

    @Test
    fun NoAnswerToTheQuality_QueuesNothing() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11).copy(quality = OFFER)) }
        val db = FakeDownloadDb()

        assertNull(repository(db).enqueue(source(test.api), TITLE_ID, listOf(11)) { null })

        assertEquals(emptyList(), db.now)
        assertEquals(0, starts)
    }

    // The queue may finish a paused episode of the season while the question about the others is still open.
    @Test
    fun OneThatIsWholeByTheTimeOfTheAnswer_StaysAsItIs() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11).copy(quality = OFFER)) }
            .on("files/12") { json(fileReply(fileId = 12)) }
        val db = FakeDownloadDb(download(fileId = 12, state = DownloadState.Paused, doneBytes = 500))
        val whole = download(fileId = 12, state = DownloadState.Done, doneBytes = 1000, localName = "12.mkv")

        repository(db).enqueue(source(test.api), TITLE_ID, listOf(11, 12)) { choices ->
            db.update(listOf(whole))
            choices.first()
        }

        assertEquals(whole, db.now.single { it.fileId == 12 })
        assertEquals(DownloadState.Queued, db.now.single { it.fileId == 11 }.state)
    }

    @Test
    fun OneThatStopped_GoesOnAtItsQuality_Unasked() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = GB).copy(quality = OFFER)) }
        val db = FakeDownloadDb(download(fileId = 11, state = DownloadState.Failed, doneBytes = 500, quality = "720p"))

        repository(db).enqueue(source(test.api), TITLE_ID, listOf(11)) { error("Nothing to choose.") }

        val again = db.now.single()
        assertEquals(listOf(DownloadState.Queued, "720p", 500L), listOf(again.state, again.quality, again.doneBytes))
    }

    @Test
    fun SmallerCopy_TakesItsRealSize_AndThePcIsToldOnceItIsSaved() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = GB).copy(quality = OFFER)) }
            .on("files/11/smaller") { copyReply(SmallerCopyProgress.Ready, sizeBytes = SIZE.toLong()) }
            .on("smaller/c1/file") { MockResponse().setHeader("ETag", "\"c1\"").setBody(Buffer().write(bytes(SIZE))) }
            .on("smaller/c1") { MockResponse().setResponseCode(NO_CONTENT) }
        val db = FakeDownloadDb(download(fileId = 11, sizeBytes = 180_000_000, quality = "720p"))

        repository(db).runQueue(source(test.api))

        val saved = db.now.single()
        assertEquals(listOf(DownloadState.Done, SIZE.toLong(), SIZE.toLong()), listOf(saved.state, saved.sizeBytes, saved.doneBytes))
        assertNull(saved.copyPercent)
        eventually { test.routes.count("smaller/c1") == 1 }
        assertEquals("DELETE", test.routes.last("smaller/c1").method)
    }

    // Nobody waits for the copy any more, so the PC needn't finish it.
    @Test
    fun Stop_WhileThePcMakesTheCopy_EndsIt() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11).copy(quality = OFFER)) }
            .on("files/11/smaller") { copyReply(SmallerCopyProgress.Working, percent = 34) }
            .on("smaller/c1") { copyReply(SmallerCopyProgress.Working, percent = 34) }
        val db = FakeDownloadDb(download(fileId = 11, quality = "720p"))
        val downloads = repository(db)
        val queue = backgroundScope.launch { downloads.runQueue(source(test.api)) }
        assertEquals(34, db.all().first { rows -> rows.any { it.copyPercent == 34 } }.single().percent)

        downloads.stopDownload(11)
        queue.join()

        val stopped = db.now.single()
        assertEquals(DownloadProblem.Stopped, stopped.reason)
        assertNull(stopped.copyPercent)
        eventually { test.routes.requests.any { it.method == "DELETE" && it.path == "/api/v1/smaller/c1" } }
    }

    // Stop ends the file under way. The next in the queue goes on, and Download asks for the stopped one again.
    @Test
    fun Stop_EndsTheRunningFile_AndTheQueueGoesOn() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11, sizeBytes = SIZE.toLong())) }
            .on("files/12") { json(fileReply(fileId = 12, sizeBytes = SIZE.toLong())) }
            .on("files/11/download") { MockResponse().setBody(Buffer().write(bytes(SIZE))).throttleBody(1024, 1, TimeUnit.SECONDS) }
            .on("files/12/download") { MockResponse().setBody(Buffer().write(bytes(SIZE, seed = 2))) }
        val db = FakeDownloadDb()
        val downloads = repository(db)
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11, 12)))
        val queue = backgroundScope.launch { downloads.runQueue(source(test.api)) }
        db.all().first { rows -> rows.any { it.fileId == 11 && it.state == DownloadState.Running } }

        downloads.stopDownload(11)
        queue.join()

        val stopped = db.now.single { it.fileId == 11 }
        assertEquals(DownloadState.Failed, stopped.state)
        assertEquals(DownloadProblem.Stopped, stopped.reason)
        assertEquals(DownloadState.Done, db.now.single { it.fileId == 12 }.state)
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11)))
        assertEquals(DownloadState.Queued, db.now.single { it.fileId == 11 }.state)
    }

    @Test
    fun Stop_OfAQueuedFile_KeepsItOutOfTheQueue() = runTest {
        val test = library()
        test.routes.on("files/11") { json(fileReply(fileId = 11)) }
        val db = FakeDownloadDb()
        val downloads = repository(db)
        assertNull(downloads.enqueue(source(test.api), TITLE_ID, listOf(11)))

        downloads.stopDownload(11)
        downloads.runQueue(source(test.api))

        assertEquals(DownloadProblem.Stopped, db.now.single().reason)
        assertEquals(0, test.routes.count("files/11/download"))
    }

    private fun TestScope.library(canDownload: Boolean = true): TestLibrary {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("me") { json(MeReply("Anna", "Owner", canDownload)) }
        return test
    }

    private fun TestScope.repository(db: DownloadDb) =
        DownloadsRepository(db, dir, freeBytes = { free }, start = { starts++ }, scope = backgroundScope, clock = { ++tick })

    private companion object {
        const val TITLE_ID = 3
        const val SIZE = 100_000
        const val GB = 1_000_000_000L
        const val NO_CONTENT = 204
        const val FORBIDDEN = 403
        const val GIVE_IN = 3
        const val SUBTITLE = "1\n00:00:01,000 --> 00:00:02,000\nHello\n"
    }
}
