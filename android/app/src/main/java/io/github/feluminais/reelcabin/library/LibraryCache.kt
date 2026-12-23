package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.writeAtomically
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.WatchlistEntry
import io.github.feluminais.reelcabin.net.sha256
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerializationException
import java.io.File
import java.io.IOException
import java.util.Locale

/**
 * Keeps the last library lists and title details on disk, one folder per account and server, so Home, Movies, Shows,
 * Search, collections and opened title pages keep working when the server is out of reach or after the app restarts offline.
 *
 * When [dir] is null, answers live only in memory (used in tests that don't need disk storage).
 */
public class LibraryCache(
    private var dir: File? = null,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) {
    private val gate = Any()
    private var continueLoaded = false
    private var continueCache: List<ContinueItem>? = null
    private var recentLoaded = false
    private var recentCache: List<TitleCard>? = null
    private var collectionsLoaded = false
    private var collectionsCache: List<CollectionView>? = null
    private var savedLoaded = false
    private var savedCache: List<WatchlistEntry>? = null
    private val titlesLoaded = mutableSetOf<MediaKind>()
    private val titlesCache = mutableMapOf<MediaKind, List<TitleCard>>()
    private val titleDetails = mutableMapOf<Int, TitleDetailsView?>()

    private val _detailsRevision = MutableStateFlow(0)

    /** Increments whenever any cached title's details change, so badges derived from them recompute. */
    public val detailsRevision: StateFlow<Int> = _detailsRevision.asStateFlow()

    public suspend fun continueWatching(): List<ContinueItem>? = withContext(io) {
        synchronized(gate) {
            if (!continueLoaded) {
                continueCache = readFile(continueFile()) { ApiJson.decodeFromString<List<ContinueItem>>(it) }
                continueLoaded = true
            }
            continueCache
        }
    }

    public suspend fun saveContinueWatching(items: List<ContinueItem>) {
        withContext(io) {
            synchronized(gate) {
                continueCache = items
                continueLoaded = true
                writeFile(continueFile()) { ApiJson.encodeToString(items) }
            }
        }
    }

    public suspend fun recent(): List<TitleCard>? = withContext(io) {
        synchronized(gate) {
            if (!recentLoaded) {
                recentCache = readFile(recentFile()) { ApiJson.decodeFromString<List<TitleCard>>(it) }
                recentLoaded = true
            }
            recentCache
        }
    }

    public suspend fun saveRecent(cards: List<TitleCard>) {
        withContext(io) {
            synchronized(gate) {
                recentCache = cards
                recentLoaded = true
                writeFile(recentFile()) { ApiJson.encodeToString(cards) }
            }
        }
    }

    public suspend fun collections(): List<CollectionView>? = withContext(io) {
        synchronized(gate) {
            if (!collectionsLoaded) {
                collectionsCache = readFile(collectionsFile()) { ApiJson.decodeFromString<List<CollectionView>>(it) }
                collectionsLoaded = true
            }
            collectionsCache
        }
    }

    public suspend fun saveCollections(collections: List<CollectionView>) {
        withContext(io) {
            synchronized(gate) {
                collectionsCache = collections
                collectionsLoaded = true
                writeFile(collectionsFile()) { ApiJson.encodeToString(collections) }
            }
        }
    }

    public suspend fun saved(): List<WatchlistEntry>? = withContext(io) {
        synchronized(gate) {
            if (!savedLoaded) {
                savedCache = readFile(savedFile()) { ApiJson.decodeFromString<List<WatchlistEntry>>(it) }
                savedLoaded = true
            }
            savedCache
        }
    }

    public suspend fun writeSaved(entries: List<WatchlistEntry>) {
        withContext(io) {
            synchronized(gate) {
                savedCache = entries
                savedLoaded = true
                writeFile(savedFile()) { ApiJson.encodeToString(entries) }
            }
        }
    }

    public suspend fun titles(kind: MediaKind): List<TitleCard>? = withContext(io) {
        synchronized(gate) {
            if (titlesLoaded.add(kind)) {
                readFile(titlesFile(kind)) { ApiJson.decodeFromString<List<TitleCard>>(it) }?.let { titlesCache[kind] = it }
            }
            titlesCache[kind]
        }
    }

    public suspend fun saveTitles(kind: MediaKind, cards: List<TitleCard>) {
        withContext(io) {
            synchronized(gate) {
                titlesLoaded.add(kind)
                titlesCache[kind] = cards
                writeFile(titlesFile(kind)) { ApiJson.encodeToString(cards) }
            }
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
                writeFile(titleFile(details.titleId)) { ApiJson.encodeToString(details) }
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
                continueLoaded = true
                continueCache = null
                recentLoaded = true
                recentCache = null
                collectionsLoaded = true
                collectionsCache = null
                savedLoaded = true
                savedCache = null
                titlesLoaded.clear()
                titlesCache.clear()
                titleDetails.clear()
                dir?.takeIf(File::exists)?.deleteRecursively()
            }
            _detailsRevision.value++
        }
    }

    private fun continueFile(): File? = dir?.let { File(it, "continue.json") }

    private fun recentFile(): File? = dir?.let { File(it, "recent.json") }

    private fun collectionsFile(): File? = dir?.let { File(it, "collections.json") }

    private fun savedFile(): File? = dir?.let { File(it, "saved.json") }

    private fun titlesFile(kind: MediaKind): File? = dir?.let { File(it, "titles-${kind.name.lowercase(Locale.ROOT)}.json") }

    private fun titleFile(id: Int): File? = dir?.let { File(File(it, "titles"), "$id.json") }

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

    private fun writeFile(file: File?, encode: () -> String) {
        if (file == null) return
        try {
            file.writeAtomically(encode().encodeToByteArray())
        } catch (e: IOException) {
            Log.w(TAG, "Cached library file can't be written: ${Log.kinds(e)}")
        }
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

        /** One cache folder per account and server, in [root], matching [io.github.feluminais.reelcabin.player.ProgressOutbox.fileIn]. */
        public fun folderIn(root: File, fingerprint: String, accountName: String): File {
            val who = sha256("${fingerprint.uppercase(Locale.ROOT)}\n$accountName".encodeToByteArray())
            val name = who.copyOf(NAME_BYTES).joinToString("") { "%02x".format(Locale.ROOT, it) }
            return File(File(root, "library-cache"), name)
        }
    }
}
