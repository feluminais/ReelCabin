package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.TestCertificate
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.update

/** The downloads table as a list, ordered as the Room query orders it. DownloadDbContract holds it to Room's behaviour. */
internal open class FakeDownloadDb(vararg rows: Download) : DownloadDb {
    private val rows = MutableStateFlow(rows.toList())

    val now: List<Download> get() = sorted(rows.value)

    override fun all(): Flow<List<Download>> = rows.map(::sorted)

    override suspend fun list(): List<Download> = now

    // Room's IGNORE keeps the first of two rows for one file in the same call.
    override suspend fun insert(downloads: List<Download>) {
        rows.update { current ->
            current + downloads.distinctBy(Download::fileId).filter { added -> current.none { it.fileId == added.fileId } }
        }
    }

    // Room writes the rows one after another, so of two for one file the last stays.
    override suspend fun update(downloads: List<Download>) {
        rows.update { current -> current.map { row -> downloads.lastOrNull { it.fileId == row.fileId } ?: row } }
    }

    override suspend fun delete(fileId: Int) {
        rows.update { current -> current.filterNot { it.fileId == fileId } }
    }

    override suspend fun deleteAll() {
        rows.value = emptyList()
    }

    private fun sorted(list: List<Download>) = list.sortedWith(compareBy(Download::queuedAt, Download::fileId))
}

internal val ANNA = Owner("Anna", TestCertificate.fingerprint)

internal fun source(api: Api, owner: Owner = ANNA) = DownloadSource(api, owner)

internal fun download(
    fileId: Int = 7,
    titleId: Int = 3,
    title: String = "The Wire",
    episodeLabel: String? = "S01E02",
    sizeBytes: Long = 1000,
    doneBytes: Long = 0,
    version: String = "v1",
    state: DownloadState = DownloadState.Queued,
    owner: Owner = ANNA,
    localName: String? = null,
    queuedAt: Long = 0,
) = Download(
    fileId = fileId,
    titleId = titleId,
    title = title,
    episodeLabel = episodeLabel,
    sizeBytes = sizeBytes,
    doneBytes = doneBytes,
    version = version,
    state = state,
    reason = null,
    account = owner.account,
    fingerprint = owner.fingerprint,
    fileName = "The Wire S01E02.mkv",
    localName = localName,
    queuedAt = queuedAt,
)

internal fun fileReply(fileId: Int = 7, sizeBytes: Long = 1000, version: String = "v1", episodeLabel: String? = "S01E02") = FileReply(
    fileId = fileId,
    fileName = "The Wire S01E02.mkv",
    title = "The Wire",
    episodeLabel = episodeLabel,
    durationS = 3600.0,
    saved = null,
    missing = false,
    sizeBytes = sizeBytes,
    version = version,
)

/** [size] bytes that differ with [seed], so two versions of a file never read alike. */
internal fun bytes(size: Int, seed: Int = 1): ByteArray = ByteArray(size) { ((it * seed + seed) % 251).toByte() }
