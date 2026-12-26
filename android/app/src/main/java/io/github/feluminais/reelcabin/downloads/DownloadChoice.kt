package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.net.FileReply

/**
 * A quality some files can be downloaded at. [id] and [height] are null for the files as they are. [sizeBytes] is what
 * they take on the phone, about right for a lower quality: the PC knows it once it has made the copy.
 */
public data class DownloadChoice(val id: String?, val height: Int?, val sizeBytes: Long)

/** The files as they are, then every lower quality one of them can be had at, best first. Empty when none can. */
internal fun downloadChoices(files: List<FileReply>): List<DownloadChoice> {
    val lower = files.flatMap { it.quality?.choices.orEmpty() }.distinctBy { it.id }.sortedByDescending { it.height }
    if (lower.isEmpty()) return emptyList()
    return listOf(DownloadChoice(null, null, files.sumOf { it.sizeAt(null) })) +
        lower.map { choice -> DownloadChoice(choice.id, choice.height, files.sumOf { it.sizeAt(choice.id) }) }
}

internal fun FileReply.offers(quality: String): Boolean = this.quality?.choices.orEmpty().any { it.id == quality }

/** The bytes to download at [quality], at most the file's own. A file that doesn't come at it is downloaded as it is. */
internal fun FileReply.sizeAt(quality: String?): Long {
    val whole = checkNotNull(sizeBytes)
    val choice = this.quality?.choices.orEmpty().firstOrNull { it.id == quality } ?: return whole
    val seconds = durationS ?: return whole
    return minOf(whole, (choice.bitsPerSecond * seconds / BITS).toLong())
}

private const val BITS = 8
