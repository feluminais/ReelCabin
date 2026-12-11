package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.GridState
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.TabBar
import io.github.feluminais.reelcabin.ui.library.WatchingStatus
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.plusSpace
import io.github.feluminais.reelcabin.ui.library.yearsText

/** Movies or Shows: every title of one kind as a grid of posters. [empty] is the line shown when there are none. */
@Composable
public fun GridScreen(
    title: String,
    empty: String,
    state: GridState,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    onSearch: () -> Unit,
    onRetry: () -> Unit,
    modifier: Modifier = Modifier,
    status: ConnectionStatus? = null,
    watching: WatchingStatus? = null,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = { TabBar(title, onSearch = onSearch, status = status, watching = watching) },
    ) { padding ->
        val page = Modifier
            .padding(padding)
            .consumeWindowInsets(padding)
        when {
            state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
            state.isEmpty -> PageMessage(empty, page)
            state.loading && state.titles.isEmpty() -> PageLoading(page)
            else -> LazyVerticalGrid(
                columns = GridCells.Adaptive(MIN_CARD_WIDTH),
                modifier = Modifier
                    .fillMaxSize()
                    .consumeWindowInsets(padding),
                contentPadding = padding.plusSpace(16.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                items(state.titles, key = { it.titleId }, contentType = { CARD }) { card ->
                    PosterCard(
                        name = card.name,
                        detail = yearsText(card.year, card.endYear),
                        posterPath = card.posterPath,
                        images = images,
                        onClick = { onOpen(card.titleId) },
                        downloadBadge = downloadBadges[card.titleId] ?: DownloadBadge.None,
                        actions = menu?.actionsFor(CardTitle(card.titleId, card.name, card.state)).orEmpty(),
                    )
                }
            }
        }
    }
}

private val MIN_CARD_WIDTH = 108.dp
private const val CARD = "card"
