package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.library.TitleState
import io.github.feluminais.reelcabin.library.playTarget
import io.github.feluminais.reelcabin.library.statusOf
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.CardAction
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.HeadingLink
import io.github.feluminais.reelcabin.ui.library.MoreButton
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PeopleRow
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.title.FileRow
import io.github.feluminais.reelcabin.ui.title.Overview
import io.github.feluminais.reelcabin.ui.title.RowActions
import io.github.feluminais.reelcabin.ui.title.SeasonTabs
import io.github.feluminais.reelcabin.ui.title.TitleActions
import io.github.feluminais.reelcabin.ui.title.TitleHero
import io.github.feluminais.reelcabin.ui.title.tracksLabel

/**
 * One title: the poster and what it is at the top, Play or Resume for the file to watch next, then a show's seasons and
 * the episodes of the one picked, or a movie's files, then titles like it. [onPlay] plays a file, [onWatchTogether]
 * starts a session, [onOpenElsewhere] opens it in another player and [onDownload] downloads it, with Download season for
 * a season. Null leaves it out. [onOpenPerson] opens the page of someone in it. [downloads] are this phone's downloads by
 * file id. [onOpenRatings] opens the ratings of a show's episodes. [more] goes into the page's own menu, after what
 * [files] adds for the file Play starts. [onOpen], [downloadBadges] and [menu] are for the posters of the titles like it.
 */
@Composable
public fun TitleScreen(
    state: TitleState,
    images: ImageLoader,
    snackbars: SnackbarHostState,
    onSeasonPick: (Int) -> Unit,
    onWatchedChange: (fileId: Int, watched: Boolean) -> Unit,
    onRetry: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    onPlay: ((fileId: Int) -> Unit)? = null,
    onOpenElsewhere: ((fileId: Int) -> Unit)? = null,
    downloads: Map<Int, Download> = emptyMap(),
    onDownload: ((fileIds: List<Int>) -> Unit)? = null,
    onWatchTogether: ((fileId: Int) -> Unit)? = null,
    online: Boolean = true,
    downloadBadge: DownloadBadge = DownloadBadge.None,
    onRemoveDownload: ((fileId: Int) -> Unit)? = null,
    onStopDownload: ((fileId: Int) -> Unit)? = null,
    onOpenPerson: (id: Int, name: String) -> Unit = { _, _ -> },
    onAddToCollection: ((CardTitle) -> Unit)? = null,
    more: List<CardAction> = emptyList(),
    onOpenRatings: (() -> Unit)? = null,
    files: FileActions? = null,
    onOpen: (titleId: Int) -> Unit = {},
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    val actions = RowActions(
        onWatchedChange,
        onPlay,
        onOpenElsewhere,
        onWatchTogether,
        onDownload?.let { download -> { fileId -> download(listOf(fileId)) } },
        onRemoveDownload,
        onStopDownload,
        files?.onMediaInfo,
        files?.onTracks,
        files?.tracksEdited == true,
    )
    // Without a connection only these play. Null is every file.
    val playable = if (online) null else downloads.filterValues { it.state == DownloadState.Done }.keys
    // The page reaches under the status bar. The back button keeps clear of it.
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        contentWindowInsets = WindowInsets(0),
        snackbarHost = { SnackbarHost(snackbars) },
    ) { padding ->
        val title = state.title
        Box(
            Modifier
                .fillMaxSize()
                .padding(padding),
        ) {
            val page = Modifier.windowInsetsPadding(WindowInsets.statusBars)
            when {
                state.gone -> PageMessage(stringResource(R.string.title_gone), page)
                state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
                title == null -> PageLoading(page)
                else -> LazyColumn(Modifier.fillMaxSize(), contentPadding = WindowInsets.navigationBars.asPaddingValues()) {
                    item(key = KEY_HERO, contentType = KEY_HERO) { TitleHero(title, images, downloadBadge = downloadBadge) }
                    titleDetails(
                        title,
                        state,
                        onPlay,
                        onWatchTogether.takeIf { online },
                        onOpenElsewhere,
                        onDownload.takeIf { online },
                        downloadedIds = playable,
                        onAddToCollection = onAddToCollection?.let { add -> { add(CardTitle(title.titleId, title.name, null)) } },
                    )
                    if (state.people.isNotEmpty()) {
                        item(key = KEY_PEOPLE, contentType = KEY_PEOPLE) { PeopleRow(state.people, images, onOpenPerson) }
                    }
                    ratings(title, onOpenRatings.takeIf { online })
                    item(key = KEY_RULE, contentType = KEY_RULE) { ReelCabinRule(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) }
                    if (title.seasons.isNotEmpty()) {
                        episodes(title, state, onSeasonPick, actions, downloads, online)
                    } else {
                        files(title, actions, downloads, online)
                    }
                    if (state.similar.isNotEmpty()) {
                        item(key = KEY_SIMILAR_RULE, contentType = KEY_RULE) {
                            ReelCabinRule(Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
                        }
                        item(key = KEY_SIMILAR, contentType = KEY_SIMILAR) {
                            SimilarRow(state.similar, images, onOpen, downloadBadges, menu)
                        }
                    }
                }
            }
            val overPoster = Modifier
                .windowInsetsPadding(WindowInsets.statusBars)
                .padding(4.dp)
                .clip(CircleShape)
                .background(MaterialTheme.colorScheme.surface.copy(alpha = BACK_SHADE))
            BackButton(onBack, overPoster)
            if (title != null) {
                val target = playTarget(title, state.nextFileId, playable)?.fileId
                TitleMenu(files, target, online, more, Modifier.align(Alignment.TopEnd).then(overPoster))
            }
        }
    }
}

/** What a title's page does with one of its files besides playing it. */
public class FileActions(
    public val onMediaInfo: (fileId: Int) -> Unit,
    public val onTracks: (fileId: Int) -> Unit,
    public val tracksEdited: Boolean,
)

// [target] is the file Play starts.
@Composable
private fun TitleMenu(files: FileActions?, target: Int?, online: Boolean, more: List<CardAction>, modifier: Modifier = Modifier) {
    val entries = (if (files != null && target != null) files.actionsFor(target, online) else emptyList()) + more
    if (entries.isNotEmpty()) MoreButton(entries, modifier)
}

@Composable
private fun FileActions.actionsFor(fileId: Int, online: Boolean): List<CardAction> = listOfNotNull(
    CardAction(stringResource(tracksLabel(tracksEdited))) { onTracks(fileId) },
    if (online) CardAction(stringResource(R.string.media_info)) { onMediaInfo(fileId) } else null,
)

private fun LazyListScope.ratings(title: TitleDetailsView, onOpen: (() -> Unit)?) {
    // The specials aren't rated there.
    val rated = title.tmdbId != null && title.seasons.any { it.number > 0 && it.episodes.isNotEmpty() }
    if (onOpen == null || !rated) return
    item(key = KEY_RATINGS, contentType = KEY_RATINGS) { HeadingLink(stringResource(R.string.ratings_title), onOpen) }
}

private fun LazyListScope.titleDetails(
    title: TitleDetailsView,
    state: TitleState,
    onPlay: ((fileId: Int) -> Unit)?,
    onWatchTogether: ((fileId: Int) -> Unit)?,
    onOpenElsewhere: ((fileId: Int) -> Unit)?,
    onDownload: ((fileIds: List<Int>) -> Unit)?,
    downloadedIds: Set<Int>?,
    onAddToCollection: (() -> Unit)? = null,
) {
    item(key = KEY_ACTIONS, contentType = KEY_ACTIONS) {
        val target = playTarget(title, state.nextFileId, downloadedIds)
        // A show downloads the season listed, a movie its files.
        val toDownload = if (title.seasons.isNotEmpty()) {
            state.episodes.filter { !it.missing }.mapNotNull { it.fileId }
        } else {
            title.files.filter { !it.missing }.map { it.fileId }
        }
        TitleActions(
            target = target,
            onPlay = onPlay,
            onWatchTogether = onWatchTogether,
            onDownload = onDownload?.takeIf { toDownload.isNotEmpty() }?.let { download -> { download(toDownload) } },
            downloadLabel = stringResource(if (title.seasons.isNotEmpty()) R.string.downloads_season else R.string.downloads_download),
            onOpenElsewhere = onOpenElsewhere,
            onAddToCollection = onAddToCollection,
        )
    }
    title.overview?.takeIf { it.isNotBlank() }?.let { overview ->
        item(key = KEY_OVERVIEW, contentType = KEY_OVERVIEW) { Overview(overview) }
    }
}

private fun LazyListScope.episodes(
    title: TitleDetailsView,
    state: TitleState,
    onSeasonPick: (Int) -> Unit,
    actions: RowActions,
    downloads: Map<Int, Download>,
    online: Boolean,
) {
    item(key = KEY_SEASONS, contentType = KEY_SEASONS) { SeasonTabs(title.seasons, state.season, onSeasonPick) }
    itemsIndexed(state.episodes, key = { _, episode -> episode.episodeId }, contentType = { _, _ -> TYPE_ROW }) { index, episode ->
        if (index > 0) ReelCabinRule(Modifier.padding(start = ROW_TEXT_START))
        FileRow(
            number = episode.number,
            name = episode.name,
            status = statusOf(episode.fileId, episode.missing, episode.watched, episode.positionS),
            fileId = episode.fileId,
            watched = episode.watched,
            progress = progressOf(episode.positionS, episode.durationS),
            actions = actions,
            detail = episode.runtimeMin?.let { stringResource(R.string.title_minutes, it) },
            download = episode.fileId?.let(downloads::get),
            online = online,
        )
    }
}

private fun LazyListScope.files(title: TitleDetailsView, actions: RowActions, downloads: Map<Int, Download>, online: Boolean) {
    if (title.files.isEmpty()) return
    item(key = KEY_FILES, contentType = KEY_FILES) {
        Text(
            stringResource(R.string.title_files),
            style = MaterialTheme.typography.titleMedium,
            modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
        )
    }
    itemsIndexed(title.files, key = { _, file -> file.fileId }, contentType = { _, _ -> TYPE_ROW }) { index, file ->
        if (index > 0) ReelCabinRule(Modifier.padding(start = ROW_TEXT_START))
        FileRow(
            number = index + 1,
            name = file.name,
            status = statusOf(file.fileId, file.missing, file.watched, file.positionS),
            fileId = file.fileId,
            watched = file.watched,
            progress = progressOf(file.positionS, file.durationS),
            actions = actions,
            download = downloads[file.fileId],
            online = online,
        )
    }
}

@Composable
private fun SimilarRow(
    titles: List<TitleCard>,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    downloadBadges: Map<Int, DownloadBadge>,
    menu: CardMenu?,
    modifier: Modifier = Modifier,
) {
    Section(stringResource(R.string.title_similar), modifier) {
        items(titles, key = { it.titleId }) { card ->
            RowCard(
                card,
                images,
                onClick = { onOpen(card.titleId) },
                downloadBadge = downloadBadges[card.titleId] ?: DownloadBadge.None,
                actions = menu?.actionsFor(CardTitle(card.titleId, card.name, card.state)).orEmpty(),
            )
        }
    }
}

private fun progressOf(positionS: Double, durationS: Double): Float = if (durationS > 0) (positionS / durationS).toFloat() else 0f

// Keys of the items that aren't rows. A row's key is its episode's or file's id, so the two can't meet.
private const val KEY_HERO = "hero"
private const val KEY_ACTIONS = "actions"
private const val KEY_OVERVIEW = "overview"
private const val KEY_PEOPLE = "people"
private const val KEY_RATINGS = "ratings"
private const val KEY_RULE = "rule"
private const val KEY_SEASONS = "seasons"
private const val KEY_FILES = "files"
private const val KEY_SIMILAR = "similar"
private const val KEY_SIMILAR_RULE = "similar-rule"
private const val TYPE_ROW = "row"
private const val BACK_SHADE = 0.6f

// Where a row's text starts, past the number tile: the rule between rows starts there.
private val ROW_TEXT_START = 76.dp
