package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.ui.library.CardAction
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.CollectionTile
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.TabBar
import io.github.feluminais.reelcabin.ui.library.WatchingStatus
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule

/**
 * Home: Continue watching, Recently added and the collections, each a row of posters.
 */
@Composable
public fun HomeScreen(
    state: HomeState,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    onSearch: () -> Unit,
    onRetry: () -> Unit,
    modifier: Modifier = Modifier,
    status: ConnectionStatus? = null,
    watching: WatchingStatus? = null,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
    collections: HomeCollections? = null,
    saved: HomeSaved? = null,
) {
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = { TabBar(stringResource(R.string.tab_home), onSearch = onSearch, status = status, watching = watching, showMark = true) },
    ) { padding ->
        val page = Modifier
            .padding(padding)
            .consumeWindowInsets(padding)
        when {
            state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
            state.isEmpty -> PageMessage(stringResource(R.string.library_nothing_shared), page)
            state.loading && state.continueWatching.isEmpty() && state.recent.isEmpty() -> PageLoading(page)
            else -> HomeRows(state, images, onOpen, padding, downloadBadges, menu, collections, saved = saved)
        }
    }
}

@Composable
private fun HomeRows(
    state: HomeState,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    padding: PaddingValues,
    downloadBadges: Map<Int, DownloadBadge>,
    menu: CardMenu?,
    collections: HomeCollections?,
    modifier: Modifier = Modifier,
    saved: HomeSaved? = null,
) {
    LazyColumn(
        modifier
            .fillMaxSize()
            .consumeWindowInsets(padding),
        contentPadding = padding,
    ) {
        if (state.continueWatching.isNotEmpty()) {
            item(key = KEY_CONTINUE, contentType = TYPE_SECTION) {
                Section(stringResource(R.string.library_continue)) {
                    items(state.continueWatching, key = { it.fileId }, contentType = { TYPE_CONTINUE }) { item ->
                        ContinueCard(
                            item,
                            images,
                            onClick = { onOpen(item.titleId) },
                            downloadBadge = downloadBadges[item.titleId] ?: DownloadBadge.None,
                            actions = menu?.actionsFor(CardTitle(item.titleId, item.titleName, item.state)).orEmpty(),
                        )
                    }
                }
            }
        }
        if (state.continueWatching.isNotEmpty() && state.recent.isNotEmpty()) {
            rule(KEY_RULE)
        }
        if (state.recent.isNotEmpty()) {
            item(key = KEY_RECENT, contentType = TYPE_SECTION) {
                Section(stringResource(R.string.library_recent)) {
                    items(state.recent, key = { it.titleId }, contentType = { TYPE_CARD }) { card ->
                        RecentCard(
                            card,
                            images,
                            onClick = { onOpen(card.titleId) },
                            downloadBadge = downloadBadges[card.titleId] ?: DownloadBadge.None,
                            actions = menu?.actionsFor(CardTitle(card.titleId, card.name, card.state), recent = true).orEmpty(),
                        )
                    }
                }
            }
        }
        if (saved != null) {
            if (state.continueWatching.isNotEmpty() || state.recent.isNotEmpty()) rule(KEY_SAVED_RULE)
            item(key = KEY_SAVED, contentType = TYPE_SECTION) { SavedSection(saved, images, onOpen, downloadBadges, menu) }
        }
        if (collections != null) {
            if (saved != null || state.continueWatching.isNotEmpty() || state.recent.isNotEmpty()) rule(KEY_COLLECTIONS_RULE)
            item(key = KEY_COLLECTIONS, contentType = TYPE_SECTION) { CollectionsSection(collections, images) }
        }
    }
}

private fun LazyListScope.rule(key: String) {
    item(key = key, contentType = TYPE_RULE) { ReelCabinRule(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) }
}

@Composable
private fun SavedSection(
    saved: HomeSaved,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    downloadBadges: Map<Int, DownloadBadge>,
    menu: CardMenu?,
    modifier: Modifier = Modifier,
) {
    val open = rememberSavedOpener(saved.titles, images, onOpen)
    Section(stringResource(R.string.saved), modifier, onOpenAll = saved.onOpenAll) {
        items(saved.titles.state.list.orEmpty().take(ROW), key = { "${it.kind}:${it.tmdbId}" }, contentType = { TYPE_CARD }) { title ->
            SavedCard(
                title,
                images,
                onClick = { open(title) },
                modifier = Modifier.width(CARD_WIDTH),
                downloadBadges = downloadBadges,
                actions = saved.titles.actionsFor(title, menu),
            )
        }
    }
}

@Composable
private fun CollectionsSection(collections: HomeCollections, images: ImageLoader, modifier: Modifier = Modifier) {
    Section(stringResource(R.string.collections), modifier, onOpenAll = collections.onOpenAll) {
        items(collections.list, key = { it.id }, contentType = { TYPE_COLLECTION }) { collection ->
            CollectionTile(
                collection,
                images,
                onClick = { collections.onOpen(collection.id) },
                modifier = Modifier.width(CARD_WIDTH),
                actions = collections.edits.actionsFor(collection),
            )
        }
    }
}

/** A heading over one row of cards that scrolls sideways. With [onOpenAll] the heading leads to a page of them all. */
@Composable
private fun Section(
    heading: String,
    modifier: Modifier = Modifier,
    onOpenAll: (() -> Unit)? = null,
    content: LazyListScope.() -> Unit,
) {
    Column(modifier.padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (onOpenAll == null) {
            Text(heading, style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(horizontal = 16.dp))
        } else {
            Row(
                Modifier
                    .fillMaxWidth()
                    .clickable(role = Role.Button, onClick = onOpenAll)
                    .padding(horizontal = 16.dp, vertical = 12.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(heading, style = MaterialTheme.typography.titleMedium)
                Icon(
                    ReelCabinIcons.ChevronRight,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(18.dp),
                )
            }
        }
        LazyRow(
            contentPadding = PaddingValues(horizontal = 16.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            content = content,
        )
    }
}

@Composable
private fun ContinueCard(
    item: ContinueItem,
    images: ImageLoader,
    onClick: () -> Unit,
    downloadBadge: DownloadBadge,
    actions: List<CardAction>,
    modifier: Modifier = Modifier,
) {
    PosterCard(
        name = item.titleName,
        detail = item.episodeLabel,
        posterPath = item.posterPath,
        images = images,
        onClick = onClick,
        modifier = modifier.width(CARD_WIDTH),
        progress = if (item.durationS > 0 && item.positionS > 0) (item.positionS / item.durationS).toFloat() else null,
        downloadBadge = downloadBadge,
        actions = actions,
    )
}

@Composable
private fun RecentCard(
    card: TitleCard,
    images: ImageLoader,
    onClick: () -> Unit,
    downloadBadge: DownloadBadge,
    actions: List<CardAction>,
    modifier: Modifier = Modifier,
) {
    PosterCard(
        name = card.name,
        detail = yearsText(card.year, card.endYear),
        posterPath = card.posterPath,
        images = images,
        onClick = onClick,
        modifier = modifier.width(CARD_WIDTH),
        downloadBadge = downloadBadge,
        actions = actions,
    )
}

private val CARD_WIDTH = 120.dp

// As many as the other rows have at most (LibraryRepository).
private const val ROW = 20
private const val KEY_CONTINUE = "continue"
private const val KEY_RECENT = "recent"
private const val KEY_RULE = "rule"
private const val KEY_SAVED = "saved"
private const val KEY_SAVED_RULE = "saved-rule"
private const val KEY_COLLECTIONS = "collections"
private const val KEY_COLLECTIONS_RULE = "collections-rule"
private const val TYPE_SECTION = "section"
private const val TYPE_RULE = "rule"
private const val TYPE_CONTINUE = "continue"
private const val TYPE_CARD = "card"
private const val TYPE_COLLECTION = "collection"
