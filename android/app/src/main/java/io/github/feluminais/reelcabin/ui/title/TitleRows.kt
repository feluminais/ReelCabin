package io.github.feluminais.reelcabin.ui.title

import androidx.compose.animation.animateContentSize
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.OpenInNew
import androidx.compose.material.icons.filled.MoreHoriz
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import coil3.compose.AsyncImage
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.library.FileStatus
import io.github.feluminais.reelcabin.library.PlayTarget
import io.github.feluminais.reelcabin.library.Poster
import io.github.feluminais.reelcabin.library.timeText
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.ui.downloads.DownloadButton
import io.github.feluminais.reelcabin.ui.downloads.DownloadedTag
import io.github.feluminais.reelcabin.ui.downloads.downloadText
import io.github.feluminais.reelcabin.ui.library.PosterImage
import io.github.feluminais.reelcabin.ui.library.RatingsRow
import io.github.feluminais.reelcabin.ui.library.statusText
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons

/**
 * The top of the page: the poster blurred behind the poster itself, the name, years, seasons and ratings beside it. It
 * reaches up under the status bar.
 */
@Composable
internal fun TitleHero(
    title: TitleDetailsView,
    images: ImageLoader,
    modifier: Modifier = Modifier,
    downloadBadge: DownloadBadge = DownloadBadge.None,
) {
    val surface = MaterialTheme.colorScheme.surface
    Box(modifier.fillMaxWidth()) {
        val poster = remember(title.posterPath) { Poster.of(title.posterPath) }
        AsyncImage(
            model = poster,
            contentDescription = null,
            imageLoader = images,
            contentScale = ContentScale.Crop,
            alpha = BACKDROP_ALPHA,
            modifier = Modifier
                .matchParentSize()
                .blur(BACKDROP_BLUR),
        )
        Box(
            Modifier
                .matchParentSize()
                .background(Brush.verticalGradient(listOf(surface.copy(alpha = TOP_SHADE), surface))),
        )
        Row(
            Modifier
                .windowInsetsPadding(WindowInsets.statusBars)
                .padding(start = 16.dp, end = 16.dp, top = BELOW_BACK_BUTTON, bottom = 16.dp),
            horizontalArrangement = Arrangement.spacedBy(16.dp),
            verticalAlignment = Alignment.Bottom,
        ) {
            PosterImage(title.posterPath, images, Modifier.width(HERO_POSTER))
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(title.name, style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.SemiBold)
                metaText(title)?.let {
                    Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                RatingsRow(title.imdbRating, title.tmdbRating)
                if (downloadBadge != DownloadBadge.None) {
                    DownloadedTag(partial = downloadBadge == DownloadBadge.Partial)
                }
            }
        }
    }
}

/** "2015–2022 · 6 seasons". */
@Composable
private fun metaText(title: TitleDetailsView): String? {
    val seasons = title.seasons.count { it.number > 0 }
    val parts = listOfNotNull(
        yearsText(title.year, title.endYear),
        seasons.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.title_seasons, it, it) },
    )
    return parts.takeIf { it.isNotEmpty() }?.joinToString(" · ")
}

/**
 * The page's actions: Play or Resume as the one boxed button, then plain buttons for the rest. Each is left out when
 * its callback is null. With no [target], nothing can play and the row holds only what is left.
 */
@Composable
internal fun TitleActions(
    target: PlayTarget?,
    onPlay: ((fileId: Int) -> Unit)?,
    onWatchTogether: ((fileId: Int) -> Unit)?,
    onDownload: (() -> Unit)?,
    downloadLabel: String,
    onOpenElsewhere: ((fileId: Int) -> Unit)?,
    modifier: Modifier = Modifier,
    onAddToCollection: (() -> Unit)? = null,
) {
    Column(modifier.padding(horizontal = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (target != null && onPlay != null) {
            ReelCabinButton(onClick = { onPlay(target.fileId) }, modifier = Modifier.fillMaxWidth()) {
                Icon(playIcon(target), contentDescription = null, modifier = Modifier.size(20.dp))
                Text(playText(target), modifier = Modifier.padding(start = 8.dp), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
            // At most an equal part each, so four long labels wrap instead of pushing the last one out.
            val share = Modifier.weight(1f, fill = false)
            if (target != null && onWatchTogether != null) {
                LabelledButton(
                    ReelCabinIcons.WatchTogether,
                    stringResource(R.string.party_watch_together),
                    onClick = { onWatchTogether(target.fileId) },
                    modifier = share,
                )
            }
            if (onDownload != null) LabelledButton(ReelCabinIcons.Downloads, downloadLabel, onClick = onDownload, modifier = share)
            if (target != null && onOpenElsewhere != null) {
                LabelledButton(
                    Icons.AutoMirrored.Filled.OpenInNew,
                    stringResource(R.string.title_other_player),
                    onClick = { onOpenElsewhere(target.fileId) },
                    modifier = share,
                )
            }
            if (onAddToCollection != null) {
                LabelledButton(
                    ReelCabinIcons.AddToCollection,
                    stringResource(R.string.collection_add),
                    onClick = onAddToCollection,
                    modifier = share,
                )
            }
        }
    }
}

/**
 * The ring around a play mark when the button resumes, else the play mark. Keep in step with IconResumeArc in App.axaml,
 * so Resume looks the same on both apps.
 */
private fun playIcon(target: PlayTarget): ImageVector = if (target.positionS > 0) ReelCabinIcons.Resume else Icons.Rounded.PlayArrow

/** "Resume S01E07 · 23:10", "Play S01E01", "Resume · 1:02:10" or "Play". */
@Composable
private fun playText(target: PlayTarget): String {
    val at = target.positionS.takeIf { it > 0 }?.let(::timeText)
    val label = target.label
    return when {
        at != null && label != null -> stringResource(R.string.title_resume_episode, label, at)
        at != null -> stringResource(R.string.title_resume_at, at)
        label != null -> stringResource(R.string.title_play_episode, label)
        else -> stringResource(R.string.title_play)
    }
}

/** A plain button: an icon over a short label. */
@Composable
private fun LabelledButton(icon: ImageVector, label: String, onClick: () -> Unit, modifier: Modifier = Modifier) {
    TextButton(onClick = onClick, shape = MaterialTheme.shapes.small, modifier = modifier, contentPadding = PaddingValues(8.dp)) {
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.secondary, modifier = Modifier.size(ICON))
            Text(
                label,
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.secondary,
                textAlign = TextAlign.Center,
                maxLines = 2,
            )
        }
    }
}

/** The overview, a few lines until tapped. Then all of it. */
@Composable
internal fun Overview(
    text: String,
    modifier: Modifier = Modifier,
    contentPadding: PaddingValues = PaddingValues(horizontal = 16.dp, vertical = 8.dp),
) {
    var open by rememberSaveable { mutableStateOf(false) }
    Text(
        text,
        style = MaterialTheme.typography.bodyMedium,
        maxLines = if (open) Int.MAX_VALUE else OVERVIEW_LINES,
        overflow = TextOverflow.Ellipsis,
        modifier = modifier
            .fillMaxWidth()
            .clickable { open = !open }
            .animateContentSize()
            .padding(contentPadding),
    )
}

/** The seasons as tabs. [picked], the season listed, is underlined in the accent. */
@Composable
internal fun SeasonTabs(seasons: List<SeasonView>, picked: Int?, onPick: (Int) -> Unit, modifier: Modifier = Modifier) {
    LazyRow(modifier, contentPadding = PaddingValues(horizontal = 8.dp)) {
        items(seasons, key = { it.number }, contentType = { SEASON }) { season ->
            val selected = season.number == picked
            Column(
                Modifier
                    .clip(MaterialTheme.shapes.small)
                    .clickable(role = Role.Tab) { onPick(season.number) }
                    .semantics { this.selected = selected }
                    .padding(horizontal = 12.dp, vertical = 10.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    season.name,
                    style = MaterialTheme.typography.titleSmall,
                    color = if (selected) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant,
                )
                Box(
                    Modifier
                        .width(UNDERLINE_WIDTH)
                        .height(2.dp)
                        .background(if (selected) MaterialTheme.colorScheme.tertiary else Color.Transparent, RoundedCornerShape(1.dp)),
                )
            }
        }
    }
}

/** What a row with a file offers besides playing it. Null leaves an action out. */
internal class RowActions(
    val onWatchedChange: (fileId: Int, watched: Boolean) -> Unit,
    val onPlay: ((fileId: Int) -> Unit)?,
    val onOpenElsewhere: ((fileId: Int) -> Unit)?,
    val onWatchTogether: ((fileId: Int) -> Unit)?,
    val onDownload: ((fileId: Int) -> Unit)?,
    val onRemoveDownload: ((fileId: Int) -> Unit)? = null,
    val onStopDownload: ((fileId: Int) -> Unit)? = null,
    val onMediaInfo: ((fileId: Int) -> Unit)? = null,
    val onTracks: ((fileId: Int) -> Unit)? = null,
    val tracksEdited: Boolean = false,
)

/** What the entry that opens a title's audio and subtitles is called. */
internal fun tracksLabel(edited: Boolean): Int = if (edited) R.string.tracks_title_edited else R.string.tracks_title

/**
 * An episode or a file: a tile with its [number] that shows whether it was watched or how far it got, its name and what
 * it says about the file. Tapping the row plays it. The rest is in the menu beside it. A finished download shows a
 * [DownloadedTag]. One under way or failed shows its button beside the menu.
 */
@Composable
internal fun FileRow(
    number: Int,
    name: String,
    status: FileStatus,
    fileId: Int?,
    watched: Boolean,
    progress: Float,
    actions: RowActions,
    modifier: Modifier = Modifier,
    detail: String? = null,
    download: Download? = null,
    online: Boolean = true,
) {
    val downloaded = download?.state == DownloadState.Done
    val playable = fileId != null && status != FileStatus.Missing && (online || downloaded)
    val play = actions.onPlay.takeIf { playable }
    val dimmed = !online && !downloaded && fileId != null && status != FileStatus.Missing
    Row(
        modifier
            .fillMaxWidth()
            .heightIn(min = 64.dp)
            .then(if (play != null && fileId != null) Modifier.clickable { play(fileId) } else Modifier)
            .padding(start = 16.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        NumberTile(number, status, progress, Modifier.alpha(if (dimmed) OFFLINE_ROW_ALPHA else 1f))
        FileRowDetails(name, status, detail, download, Modifier.weight(1f).alpha(if (dimmed) OFFLINE_ROW_ALPHA else 1f))
        if (fileId != null) {
            val onDownload = actions.onDownload
            if (download != null && !downloaded && onDownload != null) {
                val onStop = actions.onStopDownload
                DownloadButton(
                    download,
                    onDownload = { onDownload(fileId) },
                    onStop = onStop?.let { { it(fileId) } },
                )
            }
            RowMenu(
                fileId,
                watched,
                playable,
                canDownload = online && download == null,
                downloaded = downloaded,
                online = online,
                actions = actions,
            )
        }
    }
}

@Composable
private fun FileRowDetails(name: String, status: FileStatus, detail: String?, download: Download?, modifier: Modifier = Modifier) {
    val downloaded = download?.state == DownloadState.Done
    val downloadNote = download?.takeUnless { downloaded }?.let { downloadText(it) }
    val line = listOfNotNull(downloadNote, statusText(status), detail).joinToString(" · ")
    Column(modifier, verticalArrangement = Arrangement.spacedBy(3.dp)) {
        Text(name, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
        if (line.isNotEmpty() || downloaded) {
            Row(
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (downloaded) DownloadedTag()
                if (line.isNotEmpty()) {
                    Text(
                        line,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }
    }
}

/**
 * The episode's number in a rounded tile: filled with the accent once watched, filled as far as the viewer got once
 * started, outlined when there is no file to play.
 */
@Composable
private fun NumberTile(number: Int, status: FileStatus, progress: Float, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    val shape = MaterialTheme.shapes.small
    val empty = status == FileStatus.NoFile || status == FileStatus.Missing
    val watched = status == FileStatus.Watched
    Box(
        modifier
            .size(TILE)
            .clip(shape)
            .background(
                when {
                    watched -> colors.primary
                    empty -> Color.Transparent
                    else -> colors.surfaceContainer
                },
            )
            .then(if (!watched) Modifier.border(1.dp, colors.outlineVariant, shape) else Modifier),
        contentAlignment = Alignment.Center,
    ) {
        if (status is FileStatus.StoppedAt) {
            Box(
                Modifier
                    .align(Alignment.CenterStart)
                    .fillMaxHeight()
                    .fillMaxWidth(progress.coerceIn(0f, 1f))
                    .background(colors.primary.copy(alpha = STARTED_ALPHA)),
            )
        }
        Text(
            number.toString(),
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.SemiBold,
            color = when {
                watched -> colors.onPrimary
                empty -> colors.onSurfaceVariant
                else -> colors.onSurface
            },
        )
    }
}

/** The row's other actions: the watched mark, what plays the file and how, Media info, Delete download. */
@Composable
private fun RowMenu(
    fileId: Int,
    watched: Boolean,
    playable: Boolean,
    canDownload: Boolean,
    downloaded: Boolean,
    online: Boolean,
    actions: RowActions,
    modifier: Modifier = Modifier,
) {
    var open by remember { mutableStateOf(false) }
    Box(modifier) {
        IconButton(onClick = { open = true }) {
            Icon(Icons.Filled.MoreHoriz, contentDescription = stringResource(R.string.title_more))
        }
        ReelCabinDropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            val close = { open = false }
            MenuItem(if (watched) R.string.title_mark_unwatched else R.string.title_mark_watched, close) {
                actions.onWatchedChange(fileId, !watched)
            }
            if (playable) {
                actions.onDownload?.takeIf { canDownload }?.let { MenuItem(R.string.downloads_download, close) { it(fileId) } }
                actions.onWatchTogether?.takeIf { online }?.let { MenuItem(R.string.party_watch_together, close) { it(fileId) } }
                actions.onOpenElsewhere?.let { MenuItem(R.string.external_open, close) { it(fileId) } }
                actions.onTracks?.let { MenuItem(tracksLabel(actions.tracksEdited), close) { it(fileId) } }
                actions.onMediaInfo?.takeIf { online }?.let { MenuItem(R.string.media_info, close) { it(fileId) } }
            }
            if (downloaded) {
                actions.onRemoveDownload?.let { MenuItem(R.string.downloads_delete, close) { it(fileId) } }
            }
        }
    }
}

@Composable
private fun MenuItem(text: Int, close: () -> Unit, action: () -> Unit) {
    DropdownMenuItem(
        text = { Text(stringResource(text)) },
        onClick = {
            close()
            action()
        },
    )
}

private const val OVERVIEW_LINES = 4
private const val SEASON = "season"
private const val BACKDROP_ALPHA = 0.55f
private const val TOP_SHADE = 0.35f
private const val STARTED_ALPHA = 0.45f
private const val OFFLINE_ROW_ALPHA = 0.55f
private val BACKDROP_BLUR = 28.dp
private val HERO_POSTER = 120.dp
private val BELOW_BACK_BUTTON = 56.dp
private val TILE = 44.dp

// Material's icon size. A ReelCabinIcons icon in a row of Material ones takes it too, so the labels line up.
private val ICON = 24.dp
private val UNDERLINE_WIDTH = 24.dp
