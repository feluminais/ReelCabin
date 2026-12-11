package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreHoriz
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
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
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.CollectionsState
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.CardAction
import io.github.feluminais.reelcabin.ui.library.CardGrid
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardMenuPopup
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.CollectionTile
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.wide
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton

/** Every collection of the account, in the order they have on the PC. */
@Composable
public fun CollectionsScreen(
    state: CollectionsState,
    images: ImageLoader,
    edits: CollectionEdits,
    onOpen: (collectionId: Int) -> Unit,
    onRetry: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
) {
    CollectionScaffold(stringResource(R.string.collections), onBack, modifier) { padding ->
        Loaded(state, onRetry, Modifier.padding(padding)) { collections ->
            CardGrid(padding) {
                wide(KEY_NEW) {
                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                        ReelCabinSecondaryButton(onClick = edits.onNew, enabled = edits.connected) {
                            Text(stringResource(R.string.collection_new))
                        }
                        if (!edits.connected) Note(stringResource(R.string.card_not_connected))
                    }
                }
                if (collections.isEmpty()) wide(KEY_NOTE) { Note(stringResource(R.string.collection_none)) }
                items(collections, key = { it.id }, contentType = { TILE }) { collection ->
                    CollectionTile(collection, images, onClick = { onOpen(collection.id) }, actions = edits.actionsFor(collection))
                }
            }
        }
    }
}

/** One collection's titles. */
@Composable
public fun CollectionScreen(
    collectionId: Int,
    state: CollectionsState,
    images: ImageLoader,
    edits: CollectionEdits,
    onOpen: (titleId: Int) -> Unit,
    onRetry: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    val shown = state.list?.firstOrNull { it.id == collectionId }
    CollectionScaffold(shown?.name.orEmpty(), onBack, modifier, actions = { shown?.let { More(edits.actionsFor(it)) } }) { padding ->
        Loaded(state, onRetry, Modifier.padding(padding)) {
            if (shown == null) {
                PageMessage(stringResource(R.string.collection_gone), Modifier.padding(padding))
            } else {
                Titles(shown, images, edits, padding, onOpen, downloadBadges, menu)
            }
        }
    }
}

@Composable
private fun Titles(
    collection: CollectionView,
    images: ImageLoader,
    edits: CollectionEdits,
    padding: PaddingValues,
    onOpen: (titleId: Int) -> Unit,
    downloadBadges: Map<Int, DownloadBadge>,
    menu: CardMenu?,
) {
    val remove = edits.action(R.string.collection_remove)
    CardGrid(padding) {
        if (collection.titles.isEmpty()) wide(KEY_NOTE) { Note(stringResource(R.string.collection_empty)) }
        items(collection.titles, key = { it.titleId }, contentType = { CARD }) { card ->
            PosterCard(
                name = card.name,
                detail = yearsText(card.year, card.endYear),
                posterPath = card.posterPath,
                images = images,
                onClick = { onOpen(card.titleId) },
                downloadBadge = downloadBadges[card.titleId] ?: DownloadBadge.None,
                actions = menu?.actionsFor(CardTitle(card.titleId, card.name, card.state)).orEmpty() +
                    remove { edits.onRemove(collection, card.titleId) },
            )
        }
        if (collection.saved.isNotEmpty()) {
            wide(KEY_SAVED) {
                Note(pluralStringResource(R.plurals.collection_saved, collection.saved.size, collection.saved.size))
            }
        }
    }
}

/** The state's collections when there are some to show, else why there are none. */
@Composable
private fun Loaded(
    state: CollectionsState,
    onRetry: () -> Unit,
    modifier: Modifier = Modifier,
    content: @Composable (List<CollectionView>) -> Unit,
) {
    val list = state.list
    when {
        list != null -> content(list)
        state.loading -> PageLoading(modifier)
        state.failed -> PageMessage(stringResource(R.string.library_load_failed), modifier, onRetry)
        else -> PageMessage(stringResource(R.string.connection_server_behind), modifier)
    }
}

@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
private fun CollectionScaffold(
    title: String,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    actions: @Composable RowScope.() -> Unit = {},
    content: @Composable (PaddingValues) -> Unit,
) {
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = { Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                navigationIcon = { BackButton(onBack) },
                actions = actions,
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                    navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                    actionIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                ),
            )
        },
        content = content,
    )
}

@Composable
private fun More(actions: List<CardAction>, modifier: Modifier = Modifier) {
    var open by remember { mutableStateOf(false) }
    Box(modifier) {
        IconButton(onClick = { open = true }) {
            Icon(Icons.Filled.MoreHoriz, contentDescription = stringResource(R.string.title_more))
        }
        CardMenuPopup(actions, open, onDismiss = { open = false })
    }
}

@Composable
private fun Note(text: String, modifier: Modifier = Modifier) {
    Text(text, modifier, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

@Composable
internal fun CollectionEdits.actionsFor(collection: CollectionView): List<CardAction> {
    val rename = action(R.string.collection_rename)
    val delete = action(R.string.collection_delete)
    return listOf(rename { onRename(collection) }, delete { onDelete(collection) })
}

/** Makes menu entries called [label], off and saying why while there is no connection. */
@Composable
private fun CollectionEdits.action(label: Int): (() -> Unit) -> CardAction {
    val text = stringResource(label)
    val note = if (connected) null else stringResource(R.string.card_not_connected)
    return { onClick -> CardAction(text, connected, note, onClick) }
}

private const val KEY_NEW = "new"
private const val KEY_NOTE = "note"
private const val KEY_SAVED = "saved"
private const val TILE = "tile"
private const val CARD = "card"
