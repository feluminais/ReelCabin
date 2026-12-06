package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.party.PartyRoomRow
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.TabBar
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/**
 * Home: the watch-together sessions to join, then Continue watching and Recently added, each a row of posters. [rooms]
 * are the sessions this phone isn't in.
 */
@Composable
public fun HomeScreen(
    state: HomeState,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    onSearch: () -> Unit,
    onRetry: () -> Unit,
    modifier: Modifier = Modifier,
    rooms: List<PartyRoomRow> = emptyList(),
    onJoin: (id: String) -> Unit = {},
    status: ConnectionStatus? = null,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
) {
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = { TabBar(stringResource(R.string.tab_home), onSearch = onSearch, status = status, showMark = true) },
    ) { padding ->
        val page = Modifier
            .padding(padding)
            .consumeWindowInsets(padding)
        when {
            state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
            state.isEmpty && rooms.isEmpty() -> PageMessage(stringResource(R.string.library_nothing_shared), page)
            state.loading && state.continueWatching.isEmpty() && state.recent.isEmpty() -> PageLoading(page)
            else -> HomeRows(state, images, onOpen, padding, rooms, onJoin, downloadBadges)
        }
    }
}

@Composable
private fun HomeRows(
    state: HomeState,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    padding: PaddingValues,
    rooms: List<PartyRoomRow>,
    onJoin: (id: String) -> Unit,
    downloadBadges: Map<Int, DownloadBadge>,
    modifier: Modifier = Modifier,
) {
    LazyColumn(
        modifier
            .fillMaxSize()
            .consumeWindowInsets(padding),
        contentPadding = padding,
    ) {
        items(rooms, key = { "$KEY_ROOM-${it.id}" }, contentType = { TYPE_ROOM }) { room -> RoomRow(room, onJoin) }
        if (state.continueWatching.isNotEmpty()) {
            item(key = KEY_CONTINUE, contentType = TYPE_SECTION) {
                Section(stringResource(R.string.library_continue)) {
                    items(state.continueWatching, key = { it.fileId }, contentType = { TYPE_CONTINUE }) { item ->
                        ContinueCard(
                            item,
                            images,
                            onClick = { onOpen(item.titleId) },
                            downloadBadge = downloadBadges[item.titleId] ?: DownloadBadge.None,
                        )
                    }
                }
            }
        }
        if (state.continueWatching.isNotEmpty() && state.recent.isNotEmpty()) {
            item(key = KEY_RULE, contentType = TYPE_RULE) {
                ReelCabinRule(Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
            }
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
                        )
                    }
                }
            }
        }
    }
}

/** A heading over one row of cards that scrolls sideways. */
@Composable
private fun Section(
    heading: String,
    modifier: Modifier = Modifier,
    content: LazyListScope.() -> Unit,
) {
    Column(modifier.padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(heading, style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(horizontal = 16.dp))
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
    )
}

/** "Anna is watching Dune", with Join. */
@Composable
private fun RoomRow(room: PartyRoomRow, onJoin: (id: String) -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .padding(start = 16.dp, end = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            stringResource(R.string.party_watching, room.hostName, room.title),
            style = MaterialTheme.typography.bodyLarge,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f),
        )
        ReelCabinTextLink(onClick = { onJoin(room.id) }) { Text(stringResource(R.string.party_join)) }
    }
}

@Composable
private fun RecentCard(
    card: TitleCard,
    images: ImageLoader,
    onClick: () -> Unit,
    downloadBadge: DownloadBadge,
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
    )
}

private val CARD_WIDTH = 120.dp
private const val KEY_CONTINUE = "continue"
private const val KEY_RECENT = "recent"
private const val KEY_RULE = "rule"
private const val KEY_ROOM = "room"
private const val TYPE_ROOM = "room"
private const val TYPE_SECTION = "section"
private const val TYPE_RULE = "rule"
private const val TYPE_CONTINUE = "continue"
private const val TYPE_CARD = "card"
