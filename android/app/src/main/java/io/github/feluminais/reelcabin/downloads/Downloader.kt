package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.SmallerCopyProgress
import io.github.feluminais.reelcabin.net.SmallerCopyReply
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import okhttp3.Response
import java.io.File
import java.io.FileOutputStream
import java.io.IOException

/** How one run of a download ended. [file] is the whole video once it is [DownloadState.Done]. */
public data class DownloadEnd(val state: DownloadState, val problem: DownloadProblem? = null, val file: File? = null)

/**
 * Downloads one file into [dir], going on from the bytes already there. The bytes are written to `<fileId>.part`, with
 * the server's version stamp of them beside it in `<fileId>.version`, and the part is renamed to the file's own name
 * only once its length is the whole file's.
 *
 * Bytes kept from one version are never joined to another's: a stamp that differs from the server's, or a whole file
 * sent where a range was asked for, starts the part again from zero. The server sends the whole file to a range whose
 * If-Range stamp is no longer the file's.
 *
 * A connection that drops leaves the part for the next run and ends [DownloadState.Paused]. A refusal ends
 * [DownloadState.Failed] with its reason.
 *
 * A file at a lower quality comes from a copy that the PC makes first (see [SmallerCopies]). The copy's name is its
 * version, so the bytes of one copy are never joined to another's either.
 *
 * @param freeBytes the space left where [dir] is.
 */
public class Downloader(
    private val api: Api,
    private val dir: File,
    private val freeBytes: () -> Long,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) {
    private val copies = SmallerCopies(api)

    /**
     * [onProgress] gets the bytes on the phone after each write. For a [quality], [onCopy] gets what the PC says of the
     * copy it makes first, and null while it isn't this phone's turn.
     */
    public suspend fun run(
        fileId: Int,
        quality: String? = null,
        onCopy: suspend (SmallerCopyReply?) -> Unit = {},
        onProgress: (Long) -> Unit,
    ): DownloadEnd {
        val file = when (val outcome = apiCall { api.get<FileReply>("files/$fileId") }) {
            is Outcome.Err -> return ended(outcome.error)
            is Outcome.Ok -> outcome.value
        }
        val version = file.version
        // A file gone from the PC's disk has no size either, so this comes before the older-server check.
        if (file.missing) return DownloadEnd(DownloadState.Failed, DownloadProblem.Missing)
        if (file.sizeBytes == null || version == null) return DownloadEnd(DownloadState.Failed, DownloadProblem.ServerBehind)

        val names = DownloadNames(dir, fileId)
        if (quality != null) return runSmaller(fileId, quality, names, onCopy, onProgress)
        return when (val end = take("files/$fileId/download", version, file.fileName, names, onProgress)) {
            is Outcome.Err -> ended(end.error)
            is Outcome.Ok -> end.value
        }
    }

    // A copy that the PC forgot meanwhile is asked for once more, and downloaded from its first byte.
    private suspend fun runSmaller(
        fileId: Int,
        quality: String,
        names: DownloadNames,
        onCopy: suspend (SmallerCopyReply?) -> Unit,
        onProgress: (Long) -> Unit,
    ): DownloadEnd {
        repeat(COPY_TRIES) {
            when (val end = takeCopy(fileId, quality, names, onCopy, onProgress)) {
                is Outcome.Err -> if (!end.isNotFound()) return ended(end.error)
                is Outcome.Ok -> return end.value
            }
        }
        return DownloadEnd(DownloadState.Failed, DownloadProblem.Failed)
    }

    private suspend fun takeCopy(
        fileId: Int,
        quality: String,
        names: DownloadNames,
        onCopy: suspend (SmallerCopyReply?) -> Unit,
        onProgress: (Long) -> Unit,
    ): Outcome<DownloadEnd> {
        val copy = when (val made = copies.ready(fileId, quality, onCopy)) {
            is Outcome.Err -> return made
            is Outcome.Ok -> made.value
        }
        if (copy.state != SmallerCopyProgress.Ready) return Outcome.Ok(DownloadEnd(DownloadState.Failed, DownloadProblem.Failed))
        return take("smaller/${copy.copy}/file", copy.copy, copy.fileName, names, onProgress)
    }

    /** Downloads what [route] answers with, going on from the bytes there when they are of [version]. */
    private suspend fun take(
        route: String,
        version: String,
        fileName: String,
        names: DownloadNames,
        onProgress: (Long) -> Unit,
    ): Outcome<DownloadEnd> {
        val done = when (val kept = ioCall { withContext(io) { keptBytes(names, version) } }) {
            is Outcome.Err -> return Outcome.Ok(DownloadEnd(DownloadState.Failed, DownloadProblem.Storage))
            is Outcome.Ok -> kept.value
        }
        val range = if (done > 0) "bytes=$done-" else null
        val ifRange = if (done > 0) "\"$version\"" else null
        val response = when (val outcome = apiCall { api.openStream(route, range, ifRange) }) {
            is Outcome.Err -> return outcome
            is Outcome.Ok -> outcome.value
        }
        // Closing the response ends a read that waits on a connection that went quiet.
        val closing = currentCoroutineContext()[Job]?.invokeOnCompletion { response.close() }
        return try {
            Outcome.Ok(withContext(io) { receive(response, names, done, version, fileName, onProgress) })
        } finally {
            closing?.dispose()
            response.close()
        }
    }

    /** The part's length when it is of [version], else nothing: a part of another version is deleted. */
    private fun keptBytes(names: DownloadNames, version: String): Long {
        dir.mkdirs()
        val kept = if (names.part.exists() && names.version.exists()) names.version.readText() else null
        if (kept == version) return names.part.length()
        names.part.delete()
        names.version.writeText(version)
        return 0
    }

    private suspend fun receive(
        response: Response,
        names: DownloadNames,
        done: Long,
        version: String,
        fileName: String,
        onProgress: (Long) -> Unit,
    ): DownloadEnd {
        val body = checkNotNull(response.body)
        val resumes = response.code == PARTIAL && done > 0 && startOf(response) == done
        if (response.code == RANGE_NOT_SATISFIABLE || response.code == PARTIAL && !resumes) {
            // The part doesn't fit the file as it is: the next run starts over.
            names.clear()
            return DownloadEnd(DownloadState.Paused)
        }
        val from = if (resumes) done else 0
        val total = if (resumes) totalOf(response) else body.contentLength().takeIf { it >= 0 }
        if (total != null && freeBytes() < total - from) return DownloadEnd(DownloadState.Failed, DownloadProblem.NoSpace)

        var written = from
        val source = body.source()
        val buffer = ByteArray(BUFFER_BYTES)
        try {
            // The stamp of what the part now holds: a whole file starts it again, maybe of another version.
            if (!resumes) names.version.writeText(stampOf(response) ?: version)
            FileOutputStream(names.part, resumes).use { out ->
                while (true) {
                    currentCoroutineContext().ensureActive()
                    val read = try {
                        source.read(buffer)
                    } catch (e: IOException) {
                        currentCoroutineContext().ensureActive()
                        Log.d(TAG, "The connection dropped: ${Log.kinds(e)}")
                        return DownloadEnd(DownloadState.Paused)
                    }
                    if (read < 0) break
                    out.write(buffer, 0, read)
                    written += read
                    onProgress(written)
                }
                // Or a power cut soon after could leave a download that says it is done with its end missing.
                out.fd.sync()
            }
        } catch (e: IOException) {
            Log.w(TAG, "The phone couldn't keep the bytes: ${Log.kinds(e)}")
            return DownloadEnd(DownloadState.Failed, DownloadProblem.Storage)
        }
        return finished(names, written, total, fileName)
    }

    private fun finished(names: DownloadNames, written: Long, total: Long?, fileName: String): DownloadEnd {
        if (total == null || written < total) return DownloadEnd(DownloadState.Paused)
        if (written > total) {
            names.clear()
            return DownloadEnd(DownloadState.Paused)
        }
        val video = names.video(fileName)
        if (!names.part.renameTo(video)) return DownloadEnd(DownloadState.Failed, DownloadProblem.Storage)
        names.version.delete()
        return DownloadEnd(DownloadState.Done, file = video)
    }

    private fun startOf(response: Response): Long? =
        response.header("Content-Range")?.let(CONTENT_RANGE::matchEntire)?.groupValues?.get(1)?.toLongOrNull()

    private fun totalOf(response: Response): Long? =
        response.header("Content-Range")?.let(CONTENT_RANGE::matchEntire)?.groupValues?.get(3)?.toLongOrNull()

    // The ETag is the version in quotes, maybe marked weak.
    private fun stampOf(response: Response): String? = response.header("ETag")?.removePrefix("W/")?.trim('"')?.takeIf { it.isNotEmpty() }

    private companion object {
        const val TAG = "Downloads"
        const val PARTIAL = 206
        const val RANGE_NOT_SATISFIABLE = 416
        const val BUFFER_BYTES = 64 * 1024
        const val COPY_TRIES = 2
        val CONTENT_RANGE = Regex("""bytes (\d+)-(\d+)/(\d+)""")
    }
}

/** How a failed request ends a run: a refusal fails it with its reason, anything to do with the connection pauses it. */
internal fun ended(error: AppError): DownloadEnd = when (error) {
    is AppError.Api -> when (error.code) {
        ApiErrorCode.DownloadsOff -> DownloadEnd(DownloadState.Failed, DownloadProblem.DownloadsOff)
        ApiErrorCode.NotFound -> DownloadEnd(DownloadState.Failed, DownloadProblem.NotShared)
        ApiErrorCode.FileMissing, ApiErrorCode.DriveUnavailable -> DownloadEnd(DownloadState.Failed, DownloadProblem.Missing)
        ApiErrorCode.StreamStopped, ApiErrorCode.TooManyStreams, ApiErrorCode.Busy, ApiErrorCode.QualityBusy, ApiErrorCode.Unreachable ->
            DownloadEnd(DownloadState.Paused)
        else -> DownloadEnd(DownloadState.Failed, DownloadProblem.Failed)
    }
    is AppError.Unreachable, AppError.SignedOut, AppError.IdentityChanged -> DownloadEnd(DownloadState.Paused)
    AppError.VersionMismatch, is AppError.Storage, is AppError.Unknown -> DownloadEnd(DownloadState.Failed, DownloadProblem.Failed)
}

internal fun Outcome.Err.isNotFound(): Boolean = (error as? AppError.Api)?.code == ApiErrorCode.NotFound

/** Why a request made while queueing failed. */
internal fun problemOf(error: AppError): DownloadProblem = when (error) {
    is AppError.Api -> when (error.code) {
        ApiErrorCode.DownloadsOff -> DownloadProblem.DownloadsOff
        ApiErrorCode.NotFound -> DownloadProblem.NotShared
        ApiErrorCode.FileMissing, ApiErrorCode.DriveUnavailable -> DownloadProblem.Missing
        ApiErrorCode.Unreachable, ApiErrorCode.Busy -> DownloadProblem.Unreachable
        else -> DownloadProblem.Failed
    }
    is AppError.Unreachable, AppError.SignedOut, AppError.IdentityChanged -> DownloadProblem.Unreachable
    AppError.VersionMismatch, is AppError.Storage, is AppError.Unknown -> DownloadProblem.Failed
}
