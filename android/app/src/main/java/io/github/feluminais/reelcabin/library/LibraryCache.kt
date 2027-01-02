package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.writeAtomically
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.net.Answer
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.UpcomingEpisode
import io.github.feluminais.reelcabin.net.WatchlistEntry
import io.github.feluminais.reelcabin.net.sha256
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import kotlinx.serialization.KSerializer
import kotlinx.serialization.SerializationException
import kotlinx.serialization.serializer
import java.io.File
import java.io.IOException
import java.util.Locale

/**
 * Keeps the last library lists and title details on disk, one folder per account and server, so Home, Movies, Shows,
 * Search, collections and opened title pages keep working when the server is out of reach or after the app restarts offline.
 *
 * When [dir] is null, answers live only in memory (used in tests that don't need disk storage).
 *
 * @param mostTitles how many titles' details stay on disk. Those read longest ago leave first. The ones of downloads are
 *   read again after each connect, so they stay.
 */
public class LibraryCache(
    private var dir: File? = null,
    private val io: CoroutineDispatcher = Dispatchers.IO,
    private val mostTitles: Int = 500,
) {
    private val gate = Any()

    // Those used last. The rest are read from disk again.
    private val titleDetails = object : LinkedHashMap<Int, TitleDetailsView?>(TITLES_IN_MEMORY, LOAD_FACTOR, true) {
        override fun removeEldestEntry(eldest: Map.Entry<Int, TitleDetailsView?>): Boolean = size > TITLES_IN_MEMORY
    }

    private val _detailsRevision = MutableStateFlow(0)

    /** Increments whenever any cached title's details change, so badges derived from them recompute. */
    public val detailsRevision: StateFlow<Int> = _detailsRevision.asStateFlow()

    public val continueWatching: KeptList<ContinueItem> = KeptList("continue", serializer())
    public val recent: KeptList<TitleCard> = KeptList("recent", serializer())
    public val upcoming: KeptList<UpcomingEpisode> = KeptList("upcoming", serializer())
    public val collections: KeptList<CollectionView> = KeptList("collections", serializer())
    public val saved: KeptList<WatchlistEntry> = KeptList("saved", serializer())
    private val titles = MediaKind.entries.associateWith {
        KeptList<TitleCard>("titles-${it.name.lowercase(Locale.ROOT)}", serializer())
    }

    public fun titles(kind: MediaKind): KeptList<TitleCard> = titles.getValue(kind)

    /** [tag] is what the server called this very list, to ask only for a newer one. */
    public class Kept<T>(public val items: List<T>, public val tag: String?)

    /** One list, as the server last sent it. */
    public inner class KeptList<T> internal constructor(private val name: String, internal val serializer: KSerializer<List<T>>) {
        private val file get() = dir?.let { File(it, "$name.json") }
        private val tagFile get() = dir?.let { File(it, "$name.tag") }
        private var loaded = false
        private var kept: Kept<T>? = null

        /** Null when none was ever kept. */
        public suspend fun read(): Kept<T>? = withContext(io) {
            synchronized(gate) {
                if (!loaded) {
                    kept = readFile(file) { ApiJson.decodeFromString(serializer, it) }?.let { Kept(it, readFile(tagFile) { tag -> tag }) }
                    loaded = true
                }
                kept
            }
        }

        public suspend fun write(answer: Answer<List<T>>) {
            withContext(io) {
                synchronized(gate) {
                    kept = Kept(answer.value, answer.tag)
                    loaded = true
                    // Beside another list the tag would have the server say that nothing changed.
                    deleteFile(tagFile)
                    if (writeFile(file, answer.text) && answer.tag != null) writeFile(tagFile, answer.tag)
                }
            }
        }

        internal fun forget() {
            loaded = true
            kept = null
        }
    }

    public suspend fun title(id: Int): TitleDetailsView? = withContext(io) { readTitle(id) }

    /** Reads a cached title on the caller's thread (meant for IO dispatchers). */
    public fun readTitle(id: Int): TitleDetailsView? = synchronized(gate) {
        if (titleDetails.containsKey(id)) return titleDetails[id]
        val loaded = readFile(titleFile(id)) { ApiJson.decodeFromString<TitleDetailsView>(it) }
        titleDetails[id] = loaded
        loaded
    }

    public suspend fun saveTitle(details: TitleDetailsView) {
        withContext(io) {
            synchronized(gate) {
                titleDetails[details.titleId] = details
                val file = titleFile(details.titleId)
                val another = file?.exists() == false
                writeFile(file, ApiJson.encodeToString(details))
                if (another) dropOldTitles()
            }
            _detailsRevision.value++
        }
    }

    public suspend fun forgetTitle(id: Int) {
        withContext(io) {
            synchronized(gate) {
                titleDetails[id] = null
                deleteFile(titleFile(id))
            }
            _detailsRevision.value++
        }
    }

    /** Moves the on-disk cache folder when the signed-in account is renamed. */
    public suspend fun moveTo(newDir: File) {
        withContext(io) {
            synchronized(gate) {
                val oldDir = dir
                if (oldDir == null || oldDir.absoluteFile == newDir.absoluteFile) return@synchronized
                dir = newDir
                if (!oldDir.exists()) return@synchronized
                try {
                    newDir.parentFile?.mkdirs()
                    if (newDir.exists()) newDir.deleteRecursively()
                    if (!oldDir.renameTo(newDir)) {
                        oldDir.copyRecursively(newDir, overwrite = true)
                        oldDir.deleteRecursively()
                    }
                } catch (e: IOException) {
                    Log.w(TAG, "Cached library folder couldn't be moved: ${Log.kinds(e)}")
                }
            }
        }
    }

    /** Removes every cached list and title, as when the viewer signs out on this phone. */
    public suspend fun clear() {
        withContext(io) {
            synchronized(gate) {
                (listOf(continueWatching, recent, upcoming, collections, saved) + titles.values).forEach { it.forget() }
                titleDetails.clear()
                dir?.takeIf(File::exists)?.deleteRecursively()
            }
            _detailsRevision.value++
        }
    }

    private fun titlesDir(): File? = dir?.let { File(it, "titles") }

    private fun titleFile(id: Int): File? = titlesDir()?.let { File(it, "$id.json") }

    private fun <T> readFile(file: File?, decode: (String) -> T): T? {
        if (file == null || !file.isFile) return null
        return try {
            decode(file.readText())
        } catch (e: IOException) {
            Log.w(TAG, "Cached library file can't be read: ${Log.kinds(e)}")
            null
        } catch (e: SerializationException) {
            Log.w(TAG, "Cached library file can't be understood: ${Log.kinds(e)}")
            null
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "Cached library file can't be understood: ${Log.kinds(e)}")
            null
        }
    }

    /** Whether [text] is on disk now. */
    private fun writeFile(file: File?, text: String): Boolean {
        if (file == null) return false
        return try {
            file.writeAtomically(text.encodeToByteArray())
            true
        } catch (e: IOException) {
            Log.w(TAG, "Cached library file can't be written: ${Log.kinds(e)}")
            false
        }
    }

    private fun dropOldTitles() {
        val files = titlesDir()?.listFiles().orEmpty()
        if (files.size > mostTitles) files.sortedByDescending(File::lastModified).drop(mostTitles).forEach(::deleteFile)
    }

    private fun deleteFile(file: File?) {
        if (file == null || !file.exists()) return
        try {
            file.delete()
        } catch (e: IOException) {
            Log.w(TAG, "Cached library file can't be deleted: ${Log.kinds(e)}")
        }
    }

    public companion object {
        private const val TAG = "LibraryCache"
        private const val NAME_BYTES = 16
        private const val TITLES_IN_MEMORY = 200
        private const val LOAD_FACTOR = 0.75f

        /** One cache folder per account and server, in [root], matching [io.github.feluminais.reelcabin.player.ProgressOutbox.fileIn]. */
        public fun folderIn(root: File, fingerprint: String, accountName: String): File {
            val who = sha256("${fingerprint.uppercase(Locale.ROOT)}\n$accountName".encodeToByteArray())
            val name = who.copyOf(NAME_BYTES).joinToString("") { "%02x".format(Locale.ROOT, it) }
            return File(File(root, "library-cache"), name)
        }
    }
}
