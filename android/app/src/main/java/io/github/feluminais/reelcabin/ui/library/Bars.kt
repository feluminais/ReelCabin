package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.ui.downloads.DownloadBadgeTag
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinMark

/**
 * A tab's bar: its name (optionally with the ReelCabin mark), active watch-together [watching] tag, connection
 * [status], the page's [filters] button, and Search where [onSearch] is given.
 */
@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
internal fun TabBar(
    title: String,
    modifier: Modifier = Modifier,
    onSearch: (() -> Unit)? = null,
    status: ConnectionStatus? = null,
    watching: WatchingStatus? = null,
    showMark: Boolean = false,
    filters: (@Composable () -> Unit)? = null,
) {
    val colors = MaterialTheme.colorScheme
    TopAppBar(
        title = {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                if (showMark) ReelCabinMark(size = 24.dp)
                Text(title, style = MaterialTheme.typography.titleLarge)
            }
        },
        modifier = modifier,
        colors = TopAppBarDefaults.topAppBarColors(
            containerColor = colors.background,
            scrolledContainerColor = colors.surfaceContainerLow,
            titleContentColor = colors.onSurface,
            actionIconContentColor = colors.onSurfaceVariant,
        ),
        actions = {
            watching?.let { WatchingButton(it) }
            status?.let { ConnectionButton(it) }
            filters?.invoke()
            if (onSearch != null) {
                IconButton(onClick = onSearch) {
                    Icon(
                        ReelCabinIcons.Search,
                        contentDescription = stringResource(R.string.library_search),
                        modifier = Modifier.size(20.dp),
                    )
                }
            }
        },
    )
}

@Composable
internal fun BackButton(onBack: () -> Unit, modifier: Modifier = Modifier) {
    IconButton(onClick = onBack, modifier = modifier) {
        Icon(ReelCabinIcons.Back, contentDescription = stringResource(R.string.library_back), Modifier.size(24.dp))
    }
}

/**
 * A title as a poster with its name under it, and [detail], such as its years, under that. [progress], from 0 to 1, is
 * drawn along the poster's bottom edge, so every card's name starts at the same height. A long press opens [actions].
 * With [picked] the card is one of several to choose from, and carries a tick once chosen.
 */
@Composable
internal fun PosterCard(
    name: String,
    detail: String?,
    posterPath: String?,
    images: ImageLoader,
    onClick: (() -> Unit)?,
    modifier: Modifier = Modifier,
    progress: Float? = null,
    downloadBadge: DownloadBadge = DownloadBadge.None,
    actions: List<CardAction> = emptyList(),
    picked: Boolean? = null,
    detailLines: Int = 1,
) {
    PictureCard(name, detail, onClick, modifier, actions, picked, detailLines) {
        PosterImage(posterPath, images, Modifier.fillMaxWidth())
        if (picked == true) {
            PickedMark(
                Modifier
                    .align(Alignment.TopStart)
                    .padding(6.dp),
            )
        }
        if (downloadBadge != DownloadBadge.None) {
            DownloadBadgeTag(
                downloadBadge,
                Modifier
                    .align(Alignment.TopEnd)
                    .padding(6.dp),
            )
        }
        if (progress != null) ProgressEdge(progress, Modifier.align(Alignment.BottomStart))
    }
}

@Composable
private fun PickedMark(modifier: Modifier = Modifier) {
    Box(
        modifier
            .size(26.dp)
            .background(MaterialTheme.colorScheme.primary, CircleShape),
        contentAlignment = Alignment.Center,
    ) {
        Icon(Icons.Filled.Check, contentDescription = null, tint = MaterialTheme.colorScheme.onPrimary, modifier = Modifier.size(18.dp))
    }
}

/**
 * A card: [picture] with [name] under it, and [detail] under that. A long press opens [actions]. Without [onClick] it
 * takes no touches of its own.
 */
@Composable
internal fun PictureCard(
    name: String,
    detail: String?,
    onClick: (() -> Unit)?,
    modifier: Modifier = Modifier,
    actions: List<CardAction> = emptyList(),
    picked: Boolean? = null,
    detailLines: Int = 1,
    picture: @Composable BoxScope.() -> Unit,
) {
    var menuOpen by remember { mutableStateOf(false) }
    val press = when {
        onClick == null -> Modifier.semantics(mergeDescendants = true) {}
        picked != null -> Modifier.toggleable(picked, role = Role.Checkbox, onValueChange = { onClick() })
        actions.isEmpty() -> Modifier.clickable(onClick = onClick)
        else -> Modifier.combinedClickable(
            onLongClickLabel = stringResource(R.string.title_more),
            onLongClick = { menuOpen = true },
            onClick = onClick,
        )
    }
    Column(modifier.then(press), verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Box(Modifier.fillMaxWidth().clip(MaterialTheme.shapes.small)) {
            picture()
            CardMenuPopup(actions, menuOpen, onDismiss = { menuOpen = false })
        }
        Text(
            name,
            style = MaterialTheme.typography.bodyMedium,
            fontWeight = FontWeight.Medium,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
        if (detail != null) {
            Text(
                detail,
                maxLines = detailLines,
                overflow = TextOverflow.Ellipsis,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

/** How far into the file the viewer is: one thin bar across a darkened strip. */
@Composable
internal fun ProgressEdge(progress: Float, modifier: Modifier = Modifier) {
    Box(
        modifier
            .fillMaxWidth()
            .height(PROGRESS_HEIGHT)
            .background(Color.Black.copy(alpha = PROGRESS_TRACK_ALPHA)),
    ) {
        Box(
            Modifier
                .fillMaxWidth(progress.coerceIn(0f, 1f))
                .fillMaxHeight()
                .background(progressFill(MaterialTheme.colorScheme.primary)),
        )
    }
}

/** The accent from dim at the start to full at the head, as the player's seek bar is lit. */
internal fun progressFill(accent: Color): Brush = Brush.horizontalGradient(listOf(accent.copy(alpha = PROGRESS_FILL_START), accent))
private val PROGRESS_HEIGHT = 4.dp
private const val PROGRESS_TRACK_ALPHA = 0.6f
private const val PROGRESS_FILL_START = 0.55f
