package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.connect.writeAtomically
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.library.Poster
import io.github.feluminais.reelcabin.library.posterBytes
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ExtraKind
import io.github.feluminais.reelcabin.net.ExtraReply
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import okio.BufferedSource
import okio.buffer
import okio.sink
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.util.Locale

/** The title a download belongs to, as saved beside it. Either part is null when it couldn't be saved. */
public data class SavedTitle(val details: TitleDetailsView?, val poster: File?)

/** Where a file stood in the title's details as they were saved. */
internal data class SavedPlace(val positionS: Double, val durationS: Double, val watched: Boolean)

internal fun placeOf(details: TitleDetailsView, fileId: Int): SavedPlace? {
    details.files.firstOrNull { it.fileId == fileId }?.let { return SavedPlace(it.positionS, it.durationS, it.watched) }
    val episode = details.seasons.asSequence().flatMap { it.episodes }.firstOrNull { it.fileId == fileId } ?: return null
    return SavedPlace(episode.positionS, episode.durationS, episode.watched)
}

/** The details with [fileId]'s place changed. A null [positionS] or [watched], or a [durationS] of 0, keeps the one there. */
internal fun TitleDetailsView.withPlace(fileId: Int, positionS: Double?, durationS: Double, watched: Boolean?): TitleDetailsView {
    val length = durationS.takeIf { it > 0 }
    return copy(
        files = files.map { file ->
            if (file.fileId != fileId) return@map file
            file.copy(
                positionS = positionS ?: file.positionS,
                durationS = length ?: file.durationS,
                watched = watched ?: file.watched,
            )
        },
        seasons = seasons.map { season ->
            season.copy(
                episodes = season.episodes.map { episode ->
                    if (episode.fileId != fileId) return@map episode
                    episode.copy(
                        positionS = positionS ?: episode.positionS,
                        durationS = length ?: episode.durationS,
                        watched = watched ?: episode.watched,
                    )
                },
            )
        },
    )
}

/** A subtitle file kept beside a video: [local] is its name in the downloads folder. */
@Serializable
internal data class SavedExtra(val n: Int, val kind: ExtraKind, val local: String)

/** Where one file's download lives in the downloads folder: every name starts with the file's id. */
internal class DownloadNames(private val dir: File, private val fileId: Int) {
    val part: File get() = File(dir, "$fileId.part")
    val version: File get() = File(dir, "$fileId.version")
    val extras: File get() = File(dir, "$fileId.extras.json")

    /** The whole video, named by its id and the extension of its name on the server. */
    fun video(fileName: String): File = File(dir, "$fileId${extensionOf(fileName)}")

    fun extra(n: Int, name: String): File = File(dir, "$fileId-$n${extensionOf(name)}")

    /** The part with its stamp, so the next run starts from zero. */
    fun clear() {
        part.delete()
        version.delete()
    }

    fun all(): List<File> =
        dir.listFiles { file -> file.name == "$fileId" || file.name.startsWith("$fileId.") || file.name.startsWith("$fileId-") }
            .orEmpty()
            .toList()
}

/**
 * The downloads folder in app-private storage: each video with its extras, and each title's details and poster under
 * `titles/`. Names hold ids only, nothing from the server's paths. Everything here touches the disk on [io].
 */
internal class DownloadFolder(private val dir: File, private val io: CoroutineDispatcher) {
    private val titles = File(dir, "titles")

    fun names(fileId: Int): DownloadNames = DownloadNames(dir, fileId)

    /**
     * The video's subtitle files, each up to [MAX_EXTRA_BYTES]. Audio files are left out: neither player is handed one,
     * and one can be hundreds of MB. A subtitle that can't be fetched is left out too, and the video plays without it.
     */
    suspend fun keepExtras(api: Api, fileId: Int) {
        val extras = (apiCall { api.get<List<ExtraReply>>("files/$fileId/extras") } as? Outcome.Ok)?.value ?: return
        val names = names(fileId)
        val subtitles = extras.filter { it.kind == ExtraKind.Subtitle && it.sizeBytes <= MAX_EXTRA_BYTES }
        val kept = subtitles.mapNotNull { extra ->
            val file = names.extra(extra.n, extra.name)
            if (fetch(api, "files/$fileId/extras/${extra.n}", file)) SavedExtra(extra.n, extra.kind, file.name) else null
        }
        ioCall { withContext(io) { names.extras.writeAtomically(ApiJson.encodeToString(kept).encodeToByteArray()) } }
    }

    /** The title's details and poster, for the Downloads page with no connection. Kept as they were when they can't be read. */
    suspend fun keepTitle(api: Api, titleId: Int) {
        val details = (apiCall { api.get<TitleDetailsView>("titles/$titleId") } as? Outcome.Ok)?.value ?: return
        ioCall { withContext(io) { detailsFile(titleId).writeAtomically(ApiJson.encodeToString(details).encodeToByteArray()) } }
        val poster = Poster.of(details.posterPath) ?: return
        val bytes = (apiCall { api.posterBytes(poster) } as? Outcome.Ok)?.value ?: return
        ioCall { withContext(io) { posterFile(titleId).writeAtomically(bytes) } }
    }

    /**
     * Writes the title's details as [change] makes them from those saved, null when none are. Nothing is written when
     * it gives null.
     */
    fun changeTitle(titleId: Int, change: (TitleDetailsView?) -> TitleDetailsView?) {
        val file = detailsFile(titleId)
        val changed = change(read(file) { ApiJson.decodeFromString<TitleDetailsView>(it) }) ?: return
        file.writeAtomically(ApiJson.encodeToString(changed).encodeToByteArray())
    }

    fun extras(fileId: Int): List<SavedExtra> = read(names(fileId).extras) { ApiJson.decodeFromString<List<SavedExtra>>(it) }.orEmpty()

    fun subtitles(fileId: Int): List<File> =
        extras(fileId).filter { it.kind == ExtraKind.Subtitle }.map { File(dir, it.local) }.filter(File::isFile)

    fun title(titleId: Int): SavedTitle = SavedTitle(
        read(detailsFile(titleId)) { ApiJson.decodeFromString<TitleDetailsView>(it) },
        posterFile(titleId).takeIf(File::isFile),
    )

    /** @throws IOException a file stayed. */
    fun delete(fileId: Int) {
        names(fileId).all().forEach(::deleteFile)
    }

    /** @throws IOException a file stayed. */
    fun deleteTitle(titleId: Int) {
        deleteFile(detailsFile(titleId))
        deleteFile(posterFile(titleId))
    }

    /** @throws IOException a file stayed. */
    fun deleteAll() {
        if (dir.exists() && !dir.deleteRecursively()) throw IOException("A download couldn't be deleted.")
    }

    // Copied to disk as it comes. A dropped connection, a full disk or a body past the cap leaves no file.
    private suspend fun fetch(api: Api, route: String, file: File): Boolean {
        val response = (apiCall { api.openStream(route, null, null) } as? Outcome.Ok)?.value ?: return false
        val kept = ioCall { withContext(io) { response.use { copy(checkNotNull(it.body).source(), file) } } }
        val whole = (kept as? Outcome.Ok)?.value == true
        if (!whole) ioCall { withContext(io) { file.delete() } }
        return whole
    }

    /** False once the body passes [MAX_EXTRA_BYTES]. */
    private fun copy(source: BufferedSource, file: File): Boolean {
        file.parentFile?.mkdirs()
        var total = 0L
        FileOutputStream(file).use { out ->
            val sink = out.sink().buffer()
            while (true) {
                val read = source.read(sink.buffer, COPY_BYTES)
                if (read < 0) break
                total += read
                if (total > MAX_EXTRA_BYTES) return false
                sink.emitCompleteSegments()
            }
            sink.flush()
            out.fd.sync()
        }
        return true
    }

    private fun detailsFile(titleId: Int) = File(titles, "$titleId.json")

    private fun posterFile(titleId: Int) = File(titles, "$titleId.poster")

    private fun <T> read(file: File, decode: (String) -> T): T? {
        if (!file.isFile) return null
        return try {
            decode(file.readText())
        } catch (e: IOException) {
            Log.w(TAG, "A saved file can't be read: ${Log.kinds(e)}")
            null
        } catch (e: SerializationException) {
            Log.w(TAG, "A saved file can't be understood: ${Log.kinds(e)}")
            null
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "A saved file can't be understood: ${Log.kinds(e)}")
            null
        }
    }

    private fun deleteFile(file: File) {
        if (file.exists() && !file.delete()) throw IOException("A download couldn't be deleted.")
    }

    companion object {
        /** The largest subtitle file kept. */
        const val MAX_EXTRA_BYTES: Long = 16L * 1024 * 1024
        private const val COPY_BYTES = 64L * 1024
        private const val TAG = "Downloads"
    }
}

/** ".mkv" from "The Wire S01E02.mkv". Nothing when the name has no plain extension. */
internal fun extensionOf(name: String): String {
    val extension = name.substringAfterLast('.', "").lowercase(Locale.ROOT)
    return if (EXTENSION.matches(extension)) ".$extension" else ""
}

private val EXTENSION = Regex("[a-z0-9]{1,8}")
