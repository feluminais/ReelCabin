package io.github.feluminais.reelcabin.downloads

import android.database.sqlite.SQLiteFullException
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineExceptionHandler
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import kotlin.coroutines.cancellation.CancellationException
import kotlin.math.abs

/**
 * Keeps films and episodes on the phone, one download at a time, in [dir] in app-private storage. The table holds what
 * is kept and whose it is. The folder holds the bytes (see [DownloadFolder]).
 *
 * A download is queued here and run by [runQueue], which the system calls in a job or service that [start] asks for, so
 * it goes on with the app out of sight. A dropped connection pauses the queue. [resume] goes on once the server is back.
 *
 * @param freeBytes the space left where [dir] is.
 * @param start asks the system to run [runQueue], with the bytes still to come.
 */
public class DownloadsRepository(
    private val db: DownloadDb,
    private val dir: File,
    private val freeBytes: () -> Long,
    private val start: (Long) -> Unit,
    private val scope: CoroutineScope,
    private val clock: () -> Long = System::currentTimeMillis,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) : StoredDownloads, LocalDownloads, KeptPlaces {
    private val folder = DownloadFolder(dir, io)

    // Row changes are read, changed and written whole under this, so two writers never undo each other.
    private val writes = Mutex()
    private val gate = Mutex()

    // A title's saved details are read, changed and written whole under this.
    private val keeping = Mutex()
    private var runner: Job? = null
    private val current = MutableStateFlow<Running?>(null)

    /** Every download, in the order they were queued. */
    public val all: StateFlow<List<Download>> = db.all().stateIn(scope, SharingStarted.Eagerly, emptyList())

    /** The whole video, when it is on the phone and may play. */
    public fun localFile(fileId: Int): File? {
        val row = all.value.firstOrNull { it.fileId == fileId && it.state == DownloadState.Done } ?: return null
        return row.localName?.let { File(dir, it) }?.takeIf(File::isFile)
    }

    /** Reads the disk. */
    override fun local(fileId: Int): LocalVideo? {
        val file = localFile(fileId) ?: return null
        val row = all.value.first { it.fileId == fileId }
        val place = folder.title(row.titleId).details?.let { placeOf(it, fileId) }
        return LocalVideo(
            file,
            row.title,
            row.episodeLabel,
            folder.subtitles(fileId),
            positionS = place?.positionS ?: 0.0,
            durationS = place?.durationS ?: 0.0,
            watched = place?.watched ?: false,
            creditsStartS = row.creditsStartS,
            version = row.version,
        )
    }

    override fun has(fileId: Int): Boolean = all.value.any { it.fileId == fileId }

    override suspend fun rememberPlace(fileId: Int, positionS: Double?, durationS: Double, watched: Boolean?) {
        keepDetails({ rows -> rows.firstOrNull { it.fileId == fileId }?.titleId }) { saved ->
            saved?.withPlace(fileId, positionS, durationS, watched)
        }
    }

    override suspend fun rememberTitle(details: TitleDetailsView) {
        keepDetails({ rows -> details.titleId.takeIf { id -> rows.any { it.titleId == id } } }) { details }
    }

    // The title is found among the rows. A place that can't be saved is left as it was.
    private suspend fun keepDetails(titleOf: (List<Download>) -> Int?, change: (TitleDetailsView?) -> TitleDetailsView?) {
        ioCall {
            val titleId = titleOf(db.list()) ?: return@ioCall
            keeping.withLock { withContext(io) { folder.changeTitle(titleId, change) } }
        }
    }

    /** The title's details and poster as they were saved. Reads the disk. */
    public fun savedTitle(titleId: Int): SavedTitle = folder.title(titleId)

    /**
     * Queues [fileIds], files of [titleId], each once: one already queued, downloading or kept is left as it is, and one
     * that failed or paused is queued again. Returns why nothing was queued, or null.
     *
     * Refused while the account may not download, and while the free space is under what is still to come of
     * everything queued and of these, plus [MARGIN_BYTES].
     */
    public suspend fun enqueue(source: DownloadSource, titleId: Int, fileIds: List<Int>): DownloadProblem? {
        refusal(source)?.let { return it }

        val rows = db.list()
        val asked = fileIds.distinct().filter { id -> rows.none { it.fileId == id && it.state !in AGAIN } }
        if (asked.isEmpty()) return null
        val files = when (val found = filesOf(source, asked)) {
            is Outcome.Err -> return problemOf(found.error)
            is Outcome.Ok -> found.value.also { files -> unusable(files)?.let { return it } }
        }

        val coming = rows.filter { it.state in COMING && it.fileId !in asked }.sumOf { (it.sizeBytes - it.doneBytes).coerceAtLeast(0) }
        val needed = coming + files.sumOf { checkNotNull(it.sizeBytes) } + MARGIN_BYTES
        if (withContext(io) { freeBytes() } < needed) return DownloadProblem.NoSpace

        val queued = files.map { file -> rowOf(file, titleId, source.owner) }
        writes.withLock {
            val again = queued.filter { row -> rows.any { it.fileId == row.fileId } }
            db.update(again.map { row -> row.copy(doneBytes = rows.first { it.fileId == row.fileId }.doneBytes) })
            db.insert(queued - again.toSet())
        }
        kick()
        return null
    }

    /**
     * Downloads what is queued for [source]'s owner, one file at a time, until none is left or the connection drops.
     * Only one runs at once: a second call waits for the first.
     */
    public suspend fun runQueue(source: DownloadSource) {
        val job = gate.withLock {
            runner?.takeIf(Job::isActive) ?: scope.launch(STOPPED) { drain(source) }.also { runner = it }
        }
        try {
            job.join()
        } finally {
            // The system stopped the work that runs the queue.
            if (job.isActive) job.cancel()
        }
    }

    /** The server is back for [owner]: what paused goes on. */
    public suspend fun resume(owner: Owner) {
        val running = gate.withLock { runner?.isActive == true }
        val waiting = change { row ->
            val stale = row.state == DownloadState.Paused || row.state == DownloadState.Running && !running
            if (stale && owner.owns(row)) row.copy(state = DownloadState.Queued) else row
        }
        if (waiting.any { it.state == DownloadState.Queued && owner.owns(it) }) kick()
    }

    /** Something of [owner]'s is still to download: a run that stopped short is tried again later. */
    public suspend fun waiting(owner: Owner): Boolean =
        db.list().any { owner.owns(it) && (it.state == DownloadState.Queued || it.state == DownloadState.Paused) }

    /** Queues a download that failed or paused again, going on from its bytes. */
    public suspend fun retry(fileId: Int) {
        change { row -> if (row.fileId == fileId && row.state in AGAIN) row.copy(state = DownloadState.Queued, reason = null) else row }
        kick()
    }

    /**
     * Stops the file if it is downloading or waiting to, and keeps the bytes it has: Download goes on from them. The
     * queue goes on with the next file.
     */
    public suspend fun stopDownload(fileId: Int) {
        // Marked first, so the queue can't start it again once the run below ends.
        change { row ->
            if (row.fileId == fileId && row.state in COMING) {
                row.copy(state = DownloadState.Failed, reason = DownloadProblem.Stopped)
            } else {
                row
            }
        }
        current.value?.takeIf { it.fileId == fileId }?.job?.cancelAndJoin()
    }

    /** Stops the file if it is downloading, and deletes it with its extras. The title's go with its last file. */
    public suspend fun remove(fileId: Int): Outcome<Unit> {
        current.value?.takeIf { it.fileId == fileId }?.job?.cancelAndJoin()
        val row = db.list().firstOrNull { it.fileId == fileId }
        return ioCall {
            withContext(io) { folder.delete(fileId) }
            writes.withLock { db.delete(fileId) }
            if (row != null && db.list().none { it.titleId == row.titleId }) withContext(io) { folder.deleteTitle(row.titleId) }
        }
    }

    override suspend fun owner(): Owner? = db.list().firstOrNull()?.let { Owner(it.account, it.fingerprint) }

    override suspend fun removeAll(): Outcome<Unit> {
        stop()
        return ioCall {
            withContext(io) { folder.deleteAll() }
            writes.withLock { db.deleteAll() }
        }
    }

    override suspend fun lock() {
        stop()
        change { it.copy(state = DownloadState.Locked) }
    }

    override suspend fun unlock(owner: Owner) {
        change { row ->
            when {
                row.state != DownloadState.Locked || !owner.owns(row) -> row
                row.localName != null -> row.copy(state = DownloadState.Done)
                else -> row.copy(state = DownloadState.Paused)
            }
        }
    }

    /** Keeps existing downloads belonging to this account when the account is renamed on the server. */
    public suspend fun renameOwner(from: Owner, to: Owner) {
        if (from.same(to)) return
        change { row -> if (from.owns(row)) row.copy(account = to.account) else row }
    }

    // The account's own setting, asked before anything else.
    private suspend fun refusal(source: DownloadSource): DownloadProblem? =
        when (val outcome = apiCall { source.api.get<MeReply>("me") }) {
            is Outcome.Err -> problemOf(outcome.error)
            is Outcome.Ok -> DownloadProblem.DownloadsOff.takeUnless { outcome.value.canDownload }
        }

    // None left to download, or a server from before downloads, which sends no size or version stamp.
    private fun unusable(files: List<FileReply>): DownloadProblem? = when {
        files.isEmpty() -> DownloadProblem.Missing
        files.any { it.sizeBytes == null || it.version == null } -> DownloadProblem.ServerBehind
        else -> null
    }

    // Those on the server's disk. One gone from the library is left out.
    private suspend fun filesOf(source: DownloadSource, ids: List<Int>): Outcome<List<FileReply>> {
        val files = mutableListOf<FileReply>()
        for (id in ids) {
            when (val outcome = apiCall { source.api.get<FileReply>("files/$id") }) {
                is Outcome.Err -> if (!outcome.isNotFound()) return outcome
                is Outcome.Ok -> outcome.value.takeUnless { it.missing }?.let(files::add)
            }
        }
        return Outcome.Ok(files)
    }

    // Each run tries again what paused: the system starts one once there is a network.
    private suspend fun drain(source: DownloadSource) {
        change { row ->
            val again = row.state == DownloadState.Running || row.state == DownloadState.Paused
            if (again && source.owner.owns(row)) row.copy(state = DownloadState.Queued) else row
        }
        while (true) {
            val next = db.list().firstOrNull { it.state == DownloadState.Queued && source.owner.owns(it) } ?: return
            // A file removed meanwhile ends nothing.
            var goOn = true
            coroutineScope {
                val job = launch { goOn = download(source, next) }
                current.value = Running(next.fileId, job)
            }
            current.value = null
            if (!goOn) return
        }
    }

    /**
     * Downloads [row]. False stops the queue. A connection that dropped stops it until the server is back. Anything
     * unexpected, such as a full disk under the database, fails this file and the queue goes on with the next, unless
     * even the failure can't be saved: then the file is still queued, and the next run tries it again.
     */
    private suspend fun download(source: DownloadSource, row: Download): Boolean =
        try {
            attempt(source, row).state != DownloadState.Paused
        } catch (e: CancellationException) {
            throw e
        } catch (e: IOException) {
            stopped(row.fileId, e, DownloadProblem.Storage)
        } catch (e: SQLiteFullException) {
            stopped(row.fileId, e, DownloadProblem.Storage)
        } catch (e: Exception) {
            stopped(row.fileId, e, DownloadProblem.Failed)
        }

    private suspend fun stopped(fileId: Int, e: Exception, problem: DownloadProblem): Boolean {
        Log.e(TAG, "A download stopped: ${Log.kinds(e)}")
        return failed(fileId, problem)
    }

    /** False when the failure couldn't be saved. */
    private suspend fun failed(fileId: Int, problem: DownloadProblem): Boolean =
        try {
            write(fileId) { if (it.state == DownloadState.Locked) it else it.copy(state = DownloadState.Failed, reason = problem) }
            true
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Log.e(TAG, "A failed download couldn't be marked: ${Log.kinds(e)}")
            false
        }

    // Goes on while each try gets further: a connection that drops now and then still finishes the file.
    private suspend fun attempt(source: DownloadSource, row: Download): DownloadEnd {
        // Stopped while the queue got to it: left as it is.
        if (!markRunning(row.fileId)) return DownloadEnd(DownloadState.Failed, DownloadProblem.Stopped)
        val downloader = Downloader(source.api, dir, freeBytes, io)
        val step = maxOf(row.sizeBytes / PROGRESS_STEPS, MIN_PROGRESS_STEP)
        val bytes = MutableStateFlow(row.doneBytes)
        val end = coroutineScope {
            val saving = launch {
                var saved = row.doneBytes
                bytes.collect { done ->
                    if (abs(done - saved) < step) return@collect
                    saved = done
                    write(row.fileId) { if (it.state == DownloadState.Running) it.copy(doneBytes = done) else it }
                }
            }
            var tried: DownloadEnd
            do {
                val before = bytes.value
                var moved = false
                tried = downloader.run(row.fileId) { done ->
                    moved = moved || done > before
                    bytes.value = done
                }
            } while (tried.state == DownloadState.Paused && moved)
            saving.cancel()
            tried
        }
        val file = end.file
        if (end.state == DownloadState.Done && file != null) {
            // Best kept, never needed: the video plays without them.
            folder.keepExtras(source.api, row.fileId)
            if (savedTitle(row.titleId).details == null) folder.keepTitle(source.api, row.titleId)
        }
        write(row.fileId) { now ->
            when {
                now.state == DownloadState.Locked -> now.copy(localName = file?.name ?: now.localName)
                file != null -> now.copy(state = DownloadState.Done, doneBytes = now.sizeBytes, localName = file.name, reason = null)
                now.reason == DownloadProblem.Stopped -> now.copy(doneBytes = bytes.value)
                else -> now.copy(state = end.state, reason = end.problem, doneBytes = bytes.value)
            }
        }
        return end
    }

    /** Marks the file running if it is still queued. False when it was stopped first. */
    private suspend fun markRunning(fileId: Int): Boolean {
        var started = false
        write(fileId) { now ->
            if (now.state != DownloadState.Queued) return@write now
            started = true
            now.copy(state = DownloadState.Running, reason = null)
        }
        return started
    }

    private suspend fun kick() {
        if (gate.withLock { runner?.isActive == true }) return
        start(db.list().filter { it.state == DownloadState.Queued }.sumOf { (it.sizeBytes - it.doneBytes).coerceAtLeast(0) })
    }

    private suspend fun stop() {
        gate.withLock { runner }?.cancelAndJoin()
    }

    private suspend fun write(fileId: Int, change: (Download) -> Download) {
        writes.withLock {
            val row = db.list().firstOrNull { it.fileId == fileId } ?: return
            val changed = change(row)
            if (changed != row) db.update(listOf(changed))
        }
    }

    /** Changes every row by [change]. Returns them all as they are after. */
    private suspend fun change(change: (Download) -> Download): List<Download> = writes.withLock {
        val rows = db.list()
        val changed = rows.map(change)
        val written = changed.filterIndexed { i, row -> row != rows[i] }
        if (written.isNotEmpty()) db.update(written)
        changed
    }

    private fun rowOf(file: FileReply, titleId: Int, owner: Owner) = Download(
        fileId = file.fileId,
        titleId = titleId,
        title = file.title,
        episodeLabel = file.episodeLabel,
        sizeBytes = checkNotNull(file.sizeBytes),
        doneBytes = 0,
        version = checkNotNull(file.version),
        state = DownloadState.Queued,
        reason = null,
        account = owner.account,
        fingerprint = owner.fingerprint,
        fileName = file.fileName,
        queuedAt = clock(),
        creditsStartS = file.creditsStartS,
    )

    private class Running(val fileId: Int, val job: Job)

    public companion object {
        /** Room kept free beyond the downloads themselves, so the phone isn't filled to the last byte. */
        public const val MARGIN_BYTES: Long = 200L * 1024 * 1024

        private const val TAG = "Downloads"
        private const val PROGRESS_STEPS = 100
        private const val MIN_PROGRESS_STEP = 1024L * 1024
        private val AGAIN = setOf(DownloadState.Failed, DownloadState.Paused)

        /** What is not whole yet and goes on by itself. */
        internal val COMING: Set<DownloadState> = setOf(DownloadState.Queued, DownloadState.Running, DownloadState.Paused)

        // A failure outside any one file, such as the database refusing to be read, ends this run and nothing else.
        private val STOPPED = CoroutineExceptionHandler { _, e -> Log.e(TAG, "The download queue stopped: ${Log.kinds(e)}") }
    }
}
