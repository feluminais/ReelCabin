package io.github.feluminais.reelcabin.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.MoreHoriz
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.CollectionSort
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
import io.github.feluminais.reelcabin.ui.library.ReorderGrid
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.wide
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/** Every collection of the account. In the custom order, Reorder turns the page into one where each can be dragged. */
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
    val reorder = rememberReorderMode(state, edits, state.list.orEmpty().size)
    CollectionScaffold(stringResource(R.string.collections), onBack, modifier, reorder) { padding ->
        Loaded(state, onRetry, Modifier.padding(padding)) { collections ->
            if (reorder.on) {
                ReorderGrid(collections, { it.id }, padding, edits.order.onReorder) { collection, placed ->
                    CollectionTile(collection, images, onClick = null, placed)
                }
            } else {
                CardGrid(padding) {
                    wide(KEY_NEW) { Tools(R.string.collection_new, edits.onNew, state, edits, reorder) }
                    if (collections.isEmpty()) wide(KEY_NOTE) { Note(stringResource(R.string.collection_none)) }
                    items(collections, key = { it.id }, contentType = { TILE }) { collection ->
                        CollectionTile(collection, images, onClick = { onOpen(collection.id) }, actions = edits.actionsFor(collection))
                    }
                }
            }
        }
    }
}

/** One collection's titles. In the custom order, Reorder turns the page into one where each can be dragged. */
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
    onAddTitles: () -> Unit = {},
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    val shown = state.sorted?.firstOrNull { it.id == collectionId }
    val reorder = rememberReorderMode(state, edits, shown?.titles.orEmpty().size)
    CollectionScaffold(
        shown?.name.orEmpty(),
        onBack,
        modifier,
        reorder,
        actions = { shown?.let { More(edits.actionsFor(it)) } },
    ) { padding ->
        Loaded(state, onRetry, Modifier.padding(padding)) {
            when {
                shown == null -> PageMessage(stringResource(R.string.collection_gone), Modifier.padding(padding))
                reorder.on -> ReorderGrid(
                    shown.titles,
                    { it.titleId },
                    padding,
                    onReorder = { edits.order.onReorderTitles(collectionId, it) },
                ) { card, placed ->
                    PosterCard(card.name, yearsText(card.year, card.endYear), card.posterPath, images, onClick = null, placed)
                }
                else -> Titles(shown, images, edits, padding, onOpen, downloadBadges, menu = menu) {
                    Tools(R.string.add_titles, onAddTitles, state, edits, reorder)
                }
            }
        }
    }
}

/** Whether a page is open to be put in order, and what turns that on and off. [possible]: there is something to reorder. */
@Stable
private class ReorderMode(val on: Boolean, val possible: Boolean, val onChange: (Boolean) -> Unit)

/** Only the custom order can be changed, and only with the server there to keep it. */
@Composable
private fun rememberReorderMode(state: CollectionsState, edits: CollectionEdits, count: Int): ReorderMode {
    var wanted by rememberSaveable { mutableStateOf(false) }
    val possible = state.sort == CollectionSort.Custom && count > 1
    return ReorderMode(wanted && possible && edits.connected, possible) { wanted = it }
}

/** The page's main action, then its order. Without a connection the changes are off and the row says why. */
@Composable
private fun Tools(
    main: Int,
    onMain: () -> Unit,
    state: CollectionsState,
    edits: CollectionEdits,
    reorder: ReorderMode,
    modifier: Modifier = Modifier,
) {
    FlowRow(modifier.fillMaxWidth(), Arrangement.spacedBy(4.dp), itemVerticalAlignment = Alignment.CenterVertically) {
        ReelCabinSecondaryButton(onClick = onMain, enabled = edits.connected) { Text(stringResource(main)) }
        if (reorder.possible) {
            ReelCabinTextLink(onClick = { reorder.onChange(true) }, enabled = edits.connected) { Text(stringResource(R.string.reorder)) }
        }
        SortButton(state.sort, edits.order.onSort)
        if (!edits.connected) Note(stringResource(R.string.card_not_connected), Modifier.padding(start = 8.dp))
    }
}

@Composable
private fun SortButton(sort: CollectionSort, onSort: (CollectionSort) -> Unit, modifier: Modifier = Modifier) {
    var open by remember { mutableStateOf(false) }
    val what = stringResource(R.string.sort)
    Box(modifier) {
        ReelCabinTextLink(onClick = { open = true }, Modifier.semantics { contentDescription = what }) {
            Icon(ReelCabinIcons.Sort, contentDescription = null, Modifier.size(18.dp))
            Spacer(Modifier.width(6.dp))
            Text(stringResource(sort.label))
        }
        ReelCabinDropdownMenu(open, onDismissRequest = { open = false }) {
            CollectionSort.entries.forEach { option ->
                DropdownMenuItem(
                    text = { Text(stringResource(option.label)) },
                    onClick = {
                        open = false
                        onSort(option)
                    },
                    modifier = Modifier.semantics { selected = option == sort },
                    trailingIcon = if (option == sort) ({ Icon(Icons.Filled.Check, contentDescription = null) }) else null,
                )
            }
        }
    }
}

private val CollectionSort.label: Int
    get() = when (this) {
        CollectionSort.Custom -> R.string.sort_custom
        CollectionSort.Name -> R.string.sort_name
    }

@Composable
private fun Titles(
    collection: CollectionView,
    images: ImageLoader,
    edits: CollectionEdits,
    padding: PaddingValues,
    onOpen: (titleId: Int) -> Unit,
    downloadBadges: Map<Int, DownloadBadge>,
    modifier: Modifier = Modifier,
    menu: CardMenu? = null,
    tools: @Composable () -> Unit,
) {
    val remove = edits.action(R.string.collection_remove)
    CardGrid(padding, modifier) {
        wide(KEY_NEW, tools)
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
    val list = state.sorted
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
    reorder: ReorderMode? = null,
    actions: @Composable RowScope.() -> Unit = {},
    content: @Composable (PaddingValues) -> Unit,
) {
    // Back leaves the reordering first, then the page.
    val reordering = reorder?.on == true
    BackHandler(reordering) { reorder?.onChange?.invoke(false) }
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = {
                    Text(if (reordering) stringResource(R.string.reorder) else title, maxLines = 1, overflow = TextOverflow.Ellipsis)
                },
                navigationIcon = { if (!reordering) BackButton(onBack) },
                actions = {
                    if (reordering) {
                        ReelCabinTextLink(onClick = { reorder.onChange(false) }) { Text(stringResource(R.string.done)) }
                    } else {
                        actions()
                    }
                },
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
    val color = action(R.string.folder_color)
    val delete = action(R.string.collection_delete)
    return listOf(rename { onRename(collection) }, color { onFolderColor(collection) }, delete { onDelete(collection) })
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
