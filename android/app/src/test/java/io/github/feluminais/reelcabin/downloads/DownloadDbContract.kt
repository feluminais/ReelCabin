package io.github.feluminais.reelcabin.downloads

import android.database.sqlite.SQLiteDatabase
import androidx.room.Room
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.After
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import java.io.File
import kotlin.coroutines.CoroutineContext
import kotlin.test.assertEquals

/**
 * What the app's code relies on from the downloads table, checked against the fake the other tests use and against
 * Room's SQL: where the two answer a case here differently, a test fails. [DownloadsRepository] reads whole rows with
 * [DownloadDb.list], watches [DownloadDb.all], and writes with the other four.
 *
 * The flow tests check the latest list, never how many lists were sent. Room may send equal rows again after a write
 * that changed nothing, and the repository's StateFlow drops an equal list, so that count is left open.
 */
// runCurrent is still marked experimental. advanceUntilIdle would not do: it leaves the collectors in backgroundScope.
@OptIn(ExperimentalCoroutinesApi::class)
abstract class DownloadDbContract {
    private val dispatcher = StandardTestDispatcher()
    private val scope = TestScope(dispatcher)
    private lateinit var db: DownloadDb

    /** A new, empty table whose queries run on [context], the test's scheduler, so nothing waits on a real thread. */
    protected abstract fun open(context: CoroutineContext): DownloadDb

    @Before
    fun openTable() {
        db = open(dispatcher)
    }

    @Test
    fun Empty_ListsNothing_AndTheFlowStartsEmpty() = scope.runTest {
        val seen = watch()

        assertEquals(emptyList(), db.list())
        assertEquals(emptyList(), seen.first())
    }

    // Every enum value, both nullable columns set and unset, a size past Int, and text outside ASCII.
    @Test
    fun Insert_ReadsBackEveryField() = scope.runTest {
        val states = DownloadState.entries
        val rows = DownloadProblem.entries.mapIndexed { i, problem ->
            download(fileId = i + 1, state = states[i % states.size], localName = "${i + 1}.mkv", queuedAt = i.toLong())
                .copy(reason = problem, episodeLabel = null, creditsStartS = i + 0.25, quality = "720p", copyPercent = i)
        } + download(fileId = 100, sizeBytes = 5_000_000_000, doneBytes = 4_999_999_999, queuedAt = 100)
            .copy(title = "Amélie", fileName = "Amélie (2001) «VO».mkv", account = "Ånna", version = "")

        db.insert(rows)

        assertEquals(rows, db.list())
    }

    @Test
    fun List_OrdersByQueuedAt_ThenFileId() = scope.runTest {
        db.insert(listOf(download(fileId = 9, queuedAt = 2), download(fileId = 8, queuedAt = 1)))
        db.insert(listOf(download(fileId = 3, queuedAt = 2), download(fileId = 5, queuedAt = 0)))

        assertEquals(listOf(5, 8, 3, 9), db.list().map { it.fileId })
    }

    @Test
    fun All_OrdersAsListDoes() = scope.runTest {
        val seen = watch()

        db.insert(listOf(download(fileId = 9, queuedAt = 2), download(fileId = 8, queuedAt = 1)))
        db.insert(listOf(download(fileId = 3, queuedAt = 2)))
        runCurrent()

        assertEquals(listOf(8, 3, 9), seen.last().map { it.fileId })
        assertEquals(db.list(), seen.last())
    }

    // enqueue counts on this: a file already in the table keeps its row, bytes and state.
    @Test
    fun Insert_OfAFileThatIsThere_KeepsItsRow_AndAddsTheRest() = scope.runTest {
        val kept = download(fileId = 7, doneBytes = 500, state = DownloadState.Paused, queuedAt = 1)
        db.insert(listOf(kept))

        db.insert(listOf(download(fileId = 7, version = "v2", queuedAt = 9), download(fileId = 8, queuedAt = 2)))

        assertEquals(listOf(kept, download(fileId = 8, queuedAt = 2)), db.list())
    }

    @Test
    fun Insert_OfOneFileTwiceInACall_KeepsTheFirst() = scope.runTest {
        db.insert(listOf(download(fileId = 7, version = "first"), download(fileId = 7, version = "second")))

        assertEquals(listOf("first"), db.list().map { it.version })
    }

    @Test
    fun Insert_OfNothing_ChangesNothing() = scope.runTest {
        db.insert(listOf(download(fileId = 7)))

        db.insert(emptyList())

        assertEquals(listOf(download(fileId = 7)), db.list())
    }

    // The repository writes whole rows: every column changes, the nullable ones to null and back.
    @Test
    fun Update_ReplacesTheWholeRow() = scope.runTest {
        val before = download(fileId = 7, localName = "7.mkv").copy(reason = DownloadProblem.NoSpace, episodeLabel = null)
        db.insert(listOf(before, download(fileId = 8)))
        val after = before.copy(
            titleId = 4,
            title = "Heat",
            episodeLabel = "S02E01",
            sizeBytes = 2000,
            doneBytes = 2000,
            version = "v2",
            state = DownloadState.Done,
            reason = null,
            account = "Ben",
            fingerprint = "AB:CD",
            fileName = "Heat.mkv",
            localName = null,
            queuedAt = 5,
        )

        db.update(listOf(after))

        assertEquals(listOf(download(fileId = 8), after), db.list())
    }

    // A file removed while a download was writing to it stays removed.
    @Test
    fun Update_OfAFileThatIsGone_AddsNothing() = scope.runTest {
        db.insert(listOf(download(fileId = 7)))

        db.update(listOf(download(fileId = 7, doneBytes = 10), download(fileId = 8, doneBytes = 20)))

        assertEquals(listOf(download(fileId = 7, doneBytes = 10)), db.list())
    }

    @Test
    fun Update_OfOneFileTwiceInACall_KeepsTheLast() = scope.runTest {
        db.insert(listOf(download(fileId = 7)))

        db.update(listOf(download(fileId = 7, doneBytes = 10), download(fileId = 7, doneBytes = 20)))

        assertEquals(listOf(20L), db.list().map { it.doneBytes })
    }

    @Test
    fun Update_OfQueuedAt_MovesTheRow() = scope.runTest {
        db.insert(listOf(download(fileId = 7, queuedAt = 1), download(fileId = 8, queuedAt = 2)))

        db.update(listOf(download(fileId = 7, queuedAt = 3)))

        assertEquals(listOf(8, 7), db.list().map { it.fileId })
    }

    @Test
    fun Delete_RemovesThatFileOnly() = scope.runTest {
        db.insert(listOf(download(fileId = 7), download(fileId = 8), download(fileId = 9)))

        db.delete(8)

        assertEquals(listOf(7, 9), db.list().map { it.fileId })
    }

    @Test
    fun Delete_OfAFileThatIsGone_ChangesNothing() = scope.runTest {
        db.insert(listOf(download(fileId = 7)))

        db.delete(8)
        db.delete(8)

        assertEquals(listOf(download(fileId = 7)), db.list())
    }

    @Test
    fun DeleteAll_EmptiesTheTable_AndAnEmptyOneToo() = scope.runTest {
        db.insert(listOf(download(fileId = 7), download(fileId = 8)))

        db.deleteAll()
        db.deleteAll()

        assertEquals(emptyList(), db.list())
    }

    // The repository builds its list of downloads from this flow when it starts, so it begins with the rows there.
    @Test
    fun Flow_StartedLate_BeginsWithTheRowsThere() = scope.runTest {
        db.insert(listOf(download(fileId = 8, queuedAt = 2), download(fileId = 7, queuedAt = 1)))

        val seen = watch()

        assertEquals(listOf(download(fileId = 7, queuedAt = 1), download(fileId = 8, queuedAt = 2)), seen.first())
    }

    @Test
    fun Flow_SeesEachChange() = scope.runTest {
        val seen = watch()
        val a = download(fileId = 7, queuedAt = 1)
        val b = download(fileId = 8, queuedAt = 2)

        db.insert(listOf(b, a))
        runCurrent()
        assertEquals(listOf(a, b), seen.last())

        db.update(listOf(a.copy(doneBytes = 10)))
        runCurrent()
        assertEquals(listOf(a.copy(doneBytes = 10), b), seen.last())

        db.delete(7)
        runCurrent()
        assertEquals(listOf(b), seen.last())

        db.deleteAll()
        runCurrent()
        assertEquals(emptyList(), seen.last())
    }

    // A write that leaves every row as it was: an insert of a file that is there, an update or delete of one that is
    // gone, an update to the values a row holds, emptying an empty table.
    @Test
    fun Flow_KeepsTheRows_WhenAWriteChangesNone() = scope.runTest {
        val a = download(fileId = 7)
        db.insert(listOf(a))
        val seen = watch()

        db.insert(listOf(a.copy(version = "v2")))
        db.update(listOf(download(fileId = 8)))
        db.update(listOf(a))
        db.delete(8)
        runCurrent()
        assertEquals(listOf(a), seen.last())

        db.delete(7)
        db.deleteAll()
        runCurrent()
        assertEquals(emptyList(), seen.last())
    }

    /** Every list [DownloadDb.all] sends from now on, starting with the first. */
    private fun TestScope.watch(): List<List<Download>> {
        val seen = mutableListOf<List<Download>>()
        backgroundScope.launch { db.all().collect { seen += it } }
        runCurrent()
        return seen
    }
}

class FakeDownloadDbContractTest : DownloadDbContract() {
    override fun open(context: CoroutineContext): DownloadDb = FakeDownloadDb()
}

/** The app's own database, in memory, on Robolectric's SQLite: the driver the app uses on a phone. */
@RunWith(RobolectricTestRunner::class)
class RoomDownloadDbContractTest : DownloadDbContract() {
    private var database: DownloadDatabase? = null

    override fun open(context: CoroutineContext): DownloadDb =
        Room.inMemoryDatabaseBuilder(RuntimeEnvironment.getApplication(), DownloadDatabase::class.java)
            .setQueryCoroutineContext(context)
            .build()
            .also { database = it }
            .downloads()

    @After
    fun close() {
        database?.close()
    }
}

/** An update of the app keeps what is on the phone. */
@RunWith(RobolectricTestRunner::class)
class DownloadDatabaseMigrationTest {
    @Test
    fun FromVersion1_KeepsEveryDownload() = runTest {
        val context = RuntimeEnvironment.getApplication()
        // The app under test has its own open already.
        val file = context.getDatabasePath("before.db").also { it.parentFile?.mkdirs() }
        val schema = Json.parseToJsonElement(File("schemas/${DownloadDatabase::class.java.name}/1.json").readText())
        val database = schema.jsonObject.getValue("database").jsonObject
        val table = database.getValue("entities").jsonArray.single().jsonObject.getValue("createSql").jsonPrimitive.content
        SQLiteDatabase.openOrCreateDatabase(file, null).use { old ->
            old.execSQL(table.replace("\${TABLE_NAME}", "downloads"))
            database.getValue("setupQueries").jsonArray.forEach { old.execSQL(it.jsonPrimitive.content) }
            old.execSQL(
                "INSERT INTO downloads VALUES " +
                    "(7, 3, 'The Wire', 'S01E02', 1000, 1000, 'v1', 'Done', NULL, ?, ?, 'The Wire S01E02.mkv', '7.mkv', 5)",
                arrayOf(ANNA.account, ANNA.fingerprint),
            )
            old.version = 1
        }

        val now = Room.databaseBuilder(context, DownloadDatabase::class.java, file.name).build()
        val rows = try {
            now.downloads().list()
        } finally {
            now.close()
        }

        assertEquals(listOf(download(state = DownloadState.Done, doneBytes = 1000, localName = "7.mkv", queuedAt = 5)), rows)
    }
}
