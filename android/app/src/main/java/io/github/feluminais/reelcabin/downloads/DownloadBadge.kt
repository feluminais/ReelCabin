package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.net.TitleDetailsView

/** Whether a title is on this phone: none of its files, some of them, or all of them. */
public enum class DownloadBadge { None, Partial, Full }

/** Every non-missing file id that can be downloaded for [details]. */
public fun playableFileIds(details: TitleDetailsView): Set<Int> {
    val ids = linkedSetOf<Int>()
    for (season in details.seasons) {
        for (episode in season.episodes) {
            val parts = episode.parts
            if (!parts.isNullOrEmpty()) {
                parts.filter { !it.missing }.forEach { ids += it.fileId }
            } else if (episode.fileId != null && !episode.missing) {
                ids += episode.fileId
            }
        }
    }
    details.files.filter { !it.missing }.forEach { ids += it.fileId }
    return ids
}

/**
 * Classifies how much of a title is downloaded given its finished [doneFileIds] and its last known [details].
 *
 * When [details] is known, [DownloadBadge.Full] holds iff every playable file of the title is in [doneFileIds].
 * Without [details], a show ([hasEpisodeLabels]) reports [DownloadBadge.Partial] rather than claiming the whole show.
 */
public fun downloadBadgeOf(
    doneFileIds: Set<Int>,
    details: TitleDetailsView?,
    hasEpisodeLabels: Boolean,
): DownloadBadge {
    if (doneFileIds.isEmpty()) return DownloadBadge.None
    val playable = details?.let(::playableFileIds).orEmpty()
    if (playable.isNotEmpty()) {
        return if (playable.all(doneFileIds::contains)) DownloadBadge.Full else DownloadBadge.Partial
    }
    return if (hasEpisodeLabels) DownloadBadge.Partial else DownloadBadge.Full
}

/** Computes [DownloadBadge] for every title that has at least one finished download. */
public fun downloadBadgesByTitle(
    downloads: List<Download>,
    detailsOf: (Int) -> TitleDetailsView?,
): Map<Int, DownloadBadge> {
    val done = downloads.filter { it.state == DownloadState.Done }
    if (done.isEmpty()) return emptyMap()
    return done.groupBy(Download::titleId).mapValues { (titleId, rows) ->
        downloadBadgeOf(
            doneFileIds = rows.mapTo(mutableSetOf(), Download::fileId),
            details = detailsOf(titleId),
            hasEpisodeLabels = rows.any { it.episodeLabel != null },
        )
    }
}
