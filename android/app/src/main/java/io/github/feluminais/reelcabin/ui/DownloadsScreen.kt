package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import coil3.compose.AsyncImage
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadedTitle
import io.github.feluminais.reelcabin.downloads.DownloadsState
import io.github.feluminais.reelcabin.ui.downloads.downloadText
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.TabBar
import io.github.feluminais.reelcabin.ui.library.WatchingStatus
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule

/**
 * Downloads: what is on the phone or on its way, by title, with its poster and details as they were saved. It lists and
 * plays with no connection. A file on the phone plays. One on its way can be stopped. One that stopped can be tried
 * again. Any can be deleted.
 */
@Composable
public fun DownloadsScreen(
    state: DownloadsState,
    images: ImageLoader,
    onPlay: (titleId: Int, fileId: Int) -> Unit,
    onRetry: (fileId: Int) -> Unit,
    onRemove: (fileId: Int) -> Unit,
    modifier: Modifier = Modifier,
    onStop: (fileId: Int) -> Unit = {},
    status: ConnectionStatus? = null,
    watching: WatchingStatus? = null,
    onOpen: ((titleId: Int) -> Unit)? = null,
) {
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = { TabBar(stringResource(R.string.tab_downloads), status = status, watching = watching) },
    ) { padding ->
        if (state.titles.isEmpty()) {
            PageMessage(
                stringResource(R.string.library_no_downloads),
                Modifier
                    .padding(padding)
                    .consumeWindowInsets(padding),
            )
            return@Scaffold
        }
        LazyColumn(
            Modifier
                .fillMaxSize()
                .consumeWindowInsets(padding),
            contentPadding = padding,
        ) {
            items(state.titles, key = DownloadedTitle::titleId) { title ->
                TitleDownloads(title, images, onPlay, onRetry, onStop, onRemove, onOpen)
                ReelCabinRule(Modifier.padding(horizontal = 16.dp))
            }
        }
    }
}

@Composable
private fun TitleDownloads(
    title: DownloadedTitle,
    images: ImageLoader,
    onPlay: (titleId: Int, fileId: Int) -> Unit,
    onRetry: (fileId: Int) -> Unit,
    onStop: (fileId: Int) -> Unit,
    onRemove: (fileId: Int) -> Unit,
    onOpen: ((titleId: Int) -> Unit)?,
    modifier: Modifier = Modifier,
) {
    val openTitle = onOpen?.let { open -> Modifier.clickable { open(title.titleId) } } ?: Modifier
    Row(modifier.padding(16.dp), horizontalArrangement = Arrangement.spacedBy(16.dp)) {
        AsyncImage(
            model = title.poster,
            contentDescription = null,
            imageLoader = images,
            contentScale = ContentScale.Crop,
            modifier = Modifier
                .width(72.dp)
                .aspectRatio(POSTER_RATIO)
                .clip(MaterialTheme.shapes.small)
                .background(MaterialTheme.colorScheme.surfaceVariant)
                .then(openTitle),
        )
        Column(Modifier.weight(1f)) {
            Column(Modifier.fillMaxWidth().then(openTitle)) {
                Text(title.name, style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                yearsText(title.year, title.endYear)?.let {
                    Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            title.files.forEach { file ->
                DownloadRow(
                    file,
                    onPlay = { onPlay(title.titleId, file.fileId) },
                    onRetry = { onRetry(file.fileId) },
                    onStop = { onStop(file.fileId) },
                    onRemove = { onRemove(file.fileId) },
                )
            }
        }
    }
}

@Composable
private fun DownloadRow(
    file: Download,
    onPlay: () -> Unit,
    onRetry: () -> Unit,
    onStop: () -> Unit,
    onRemove: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Row(modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            file.episodeLabel?.let { Text(it, style = MaterialTheme.typography.bodyLarge) }
            Text(downloadText(file), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        when (file.state) {
            DownloadState.Done -> IconButton(onClick = onPlay) {
                Icon(Icons.Rounded.PlayArrow, contentDescription = stringResource(R.string.title_play))
            }
            DownloadState.Failed, DownloadState.Paused -> IconButton(onClick = onRetry) {
                Icon(Icons.Filled.Refresh, contentDescription = stringResource(R.string.library_retry))
            }
            DownloadState.Queued, DownloadState.Running -> IconButton(onClick = onStop) {
                Icon(Icons.Filled.Stop, contentDescription = stringResource(R.string.downloads_stop))
            }
            else -> Unit
        }
        IconButton(onClick = onRemove) {
            Icon(Icons.Filled.Delete, contentDescription = stringResource(R.string.downloads_delete))
        }
    }
}

private const val POSTER_RATIO = 2f / 3f
