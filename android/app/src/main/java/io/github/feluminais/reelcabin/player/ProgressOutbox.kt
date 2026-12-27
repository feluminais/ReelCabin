package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.connect.writeAtomically
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.KeptPlaces
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.ProgressEntry
import io.github.feluminais.reelcabin.net.WatchedRequest
import io.github.feluminais.reelcabin.net.apiCall
import io.github.feluminais.reelcabin.net.sha256
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.File
import java.io.IOException
import java.time.DateTimeException
import java.time.Instant
import java.time.temporal.ChronoUnit
import java.util.Locale

/**
 * The newest state of one file that the server hasn't taken yet. [positionS] is null when only the watched state
 * changed: a position has to be a real one, or it would replace the saved one. [durationS] 0 means unknown. [watched]
 * null keeps the server's flag. [at] is when this was made, which the server compares to keep the newest.
 */
public data class PendingProgress(
    val fileId: Int,
    val positionS: Double?,
    val durationS: Double,
    val watched: Boolean?,
    val at: Instant,
)

/**
 * Keeps a viewer's progress on disk and sends it in the background, so a film finished during a dropout, or before
 * Android ended the app, still counts. It holds the newest state per file until the server has it. The server keeps
 * the newest per account and file, so sending one twice is safe.
 *
 * Every change is in [file] before anything is sent. A file that can't be written leaves the entries in memory, still
 * on their way to the server, and the next change tries the file again. Its methods read or write the file on the
 * caller's thread. It is a few hundred bytes. What the server takes is told to [places], so a downloaded file starts
 * there offline too.
 *
 * Keep in step with ProgressOutbox.cs: what an entry holds, which refusals drop it and the unwatched rule decide what
 * the server ends up with.
 */
public class ProgressOutbox(
    private val api: Api,
    private var file: File,
    private val places: KeptPlaces = KeptPlaces.None,
    private val clock: () -> Instant,
) {
    private val gate = Any()
    private val entries = LinkedHashMap<Int, PendingProgress>()
    private val sending = Mutex()
    private val _pending = MutableStateFlow<Map<Int, PendingProgress>>(emptyMap())

    // Only that something changed matters, and one signal covers any number of changes.
    private val changes = Channel<Unit>(Channel.CONFLATED)

    // Until the file has been read, nothing is written over it: what it holds may be the newer.
    private var read = false
    private var unwritten = false
    private var readFailed = false
    private var writeFailed = false

    public fun save(fileId: Int, positionS: Double, durationS: Double) {
        synchronized(gate) {
            readFile()
            entries[fileId] = PendingProgress(fileId, positionS, durationS, entries[fileId]?.watched, now())
            write()
        }
        changes.trySend(Unit)
    }

    public fun setWatched(fileId: Int, watched: Boolean) {
        synchronized(gate) {
            readFile()
            val earlier = entries[fileId]
            val durationS = earlier?.durationS ?: 0.0
            // Unwatched keeps the place unless that place is the end: then the next play starts over. With no position
            // waiting, the watched route applies the same rule to the one the server has.
            val positionS = earlier?.positionS?.let { if (!watched && WatchRules.isWatched(it, durationS)) 0.0 else it }
            entries[fileId] = PendingProgress(fileId, positionS, durationS, watched, now())
            write()
        }
        changes.trySend(Unit)
    }

    /** Everything that hasn't reached the server, by file, as it changes. Reading it reads the file first. */
    public val pending: StateFlow<Map<Int, PendingProgress>>
        get() {
            synchronized(gate) { readFile() }
            return _pending
        }

    /** Moves queued progress to a new account outbox file without dropping pending entries. */
    public fun moveTo(newFile: File) {
        synchronized(gate) {
            if (file.absoluteFile == newFile.absoluteFile) return
            readFile()
            val oldFile = file
            file = newFile
            if (entries.isNotEmpty() || oldFile.exists()) write()
            try {
                if (oldFile.exists()) oldFile.delete()
            } catch (_: SecurityException) {
                // Left behind harmlessly. File now points to newFile.
            }
        }
    }

    /** What hasn't reached the server for this file, or null. A replay can start before the send. */
    public fun waiting(fileId: Int): PendingProgress? = synchronized(gate) {
        readFile()
        entries[fileId]
    }

    /** Sends what's waiting, one flush at a time. What can't be sent now stays for the next. Returns whether any entry reached the server. */
    public suspend fun flush(): Boolean = sending.withLock {
        val batch = synchronized(gate) {
            readFile()
            if (unwritten) write()
            entries.values.toList()
        }
        var sentAny = false
        for (entry in batch) {
            when (val sent = apiCall { put(entry) }) {
                is Outcome.Ok -> {
                    forget(entry)
                    sentAny = true
                    syncPlace(entry)
                }
                // Gone from what this viewer can reach, or never sound: asking again can't change the answer.
                is Outcome.Err -> if (isFinal(sent.error)) forget(entry) else return@withLock sentAny
            }
        }
        sentAny
    }

    /**
     * Flushes whenever [connection] becomes Connected, and after every change while it is, until the caller ends.
     * [onFlushed] runs after a flush that sent at least one entry, so the library can reload the server's merged state.
     */
    public suspend fun run(connection: StateFlow<ConnectionState>, onFlushed: (suspend () -> Unit)? = null) {
        coroutineScope {
            launch {
                connection.collect {
                    if (it == ConnectionState.Connected && flush()) onFlushed?.invoke()
                }
            }
            while (true) {
                changes.receive()
                if (connection.value == ConnectionState.Connected && flush()) onFlushed?.invoke()
            }
        }
    }

    // For a downloaded file, read back the server's winning place: if another device updated the file more recently,
    // the server kept that newer status and the phone must not overwrite its saved place with the stale entry.
    private suspend fun syncPlace(entry: PendingProgress) {
        if (!places.has(entry.fileId)) {
            places.rememberPlace(entry.fileId, entry.positionS, entry.durationS, entry.watched)
            return
        }
        val saved = (apiCall { api.get<FileReply>("files/${entry.fileId}") } as? Outcome.Ok)?.value?.saved
        if (saved != null) {
            places.rememberPlace(entry.fileId, saved.positionS, saved.durationS, saved.watched)
        } else {
            places.rememberPlace(entry.fileId, entry.positionS, entry.durationS, entry.watched)
        }
    }

    private suspend fun put(entry: PendingProgress) {
        val positionS = entry.positionS
        if (positionS != null) {
            val body = ProgressEntry(positionS, entry.durationS, entry.watched, entry.at.toString())
            api.send<Unit>("PUT", "files/${entry.fileId}/progress", body)
        } else {
            api.send<Unit>("PUT", "files/${entry.fileId}/watched", WatchedRequest(entry.watched, entry.at.toString()))
        }
    }

    // A change that came in during the send is newer than what was sent, so it stays.
    private fun forget(sent: PendingProgress) {
        synchronized(gate) {
            if (entries[sent.fileId] != sent) return
            entries.remove(sent.fileId)
            write()
        }
    }

    // The server compares times to the millisecond.
    private fun now(): Instant = clock().truncatedTo(ChronoUnit.MILLIS)

    // Called under the gate, before anything uses the entries, and again until the file has been read.
    private fun readFile() {
        if (read) return
        try {
            if (file.exists()) {
                STORE.decodeFromString<List<Stored>>(file.readText()).map(Stored::entry).forEach { stored ->
                    // What this run saved while the file couldn't be read may be the newer.
                    val mine = entries[stored.fileId]
                    if (mine == null || mine.at < stored.at) entries[stored.fileId] = stored
                }
            }
            read = true
            _pending.value = entries.toMap()
        } catch (e: IOException) {
            if (!readFailed) Log.w(TAG, "The saved progress can't be opened yet: ${e.javaClass.simpleName}")
            readFailed = true
        } catch (e: IllegalArgumentException) {
            read = true
            Log.w(TAG, "The saved progress can't be understood and starts empty: ${e.javaClass.simpleName}")
        } catch (e: DateTimeException) {
            read = true
            Log.w(TAG, "The saved progress can't be understood and starts empty: ${e.javaClass.simpleName}")
        }
    }

    // Called under the gate after every change. Still owed until it works: the next change, flush or start tries again.
    private fun write() {
        _pending.value = entries.toMap()
        unwritten = true
        if (!read) return
        try {
            file.writeAtomically(STORE.encodeToString(entries.values.map(::Stored)).encodeToByteArray(), throughToDisk = false)
            unwritten = false
            writeFailed = false
        } catch (e: IOException) {
            if (!writeFailed) Log.w(TAG, "The progress outbox can't be written: ${e.javaClass.simpleName}")
            writeFailed = true
        }
    }

    private fun isFinal(error: AppError): Boolean = (error as? AppError.Api)?.code.let {
        it == ApiErrorCode.NotFound || it == ApiErrorCode.BadRequest
    }

    @Serializable
    private data class Stored(
        val fileId: Int,
        val positionS: Double? = null,
        val durationS: Double = 0.0,
        val watched: Boolean? = null,
        val at: String,
    ) {
        constructor(entry: PendingProgress) : this(entry.fileId, entry.positionS, entry.durationS, entry.watched, entry.at.toString())

        fun entry(): PendingProgress = PendingProgress(fileId, positionS, durationS, watched, Instant.parse(at))
    }

    public companion object {
        private const val TAG = "Outbox"
        private const val NAME_BYTES = 16
        private val STORE = Json { ignoreUnknownKeys = true }

        /**
         * The outbox of one account on one server, in [folder]. It holds bare file ids that mean nothing on another server
         * or to another account, so each pair has its own file. The name is a hash because an account name can be anything.
         * Keep in step with `Composition.cs`'s `Outbox`, so both apps tell the pairs apart by the same rule.
         */
        public fun fileIn(folder: File, fingerprint: String, accountName: String): File {
            val who = sha256("${fingerprint.uppercase(Locale.ROOT)}\n$accountName".encodeToByteArray())
            val name = who.copyOf(NAME_BYTES).joinToString("") { "%02x".format(Locale.ROOT, it) }
            return File(folder, "pending-progress-$name.json")
        }
    }
}
