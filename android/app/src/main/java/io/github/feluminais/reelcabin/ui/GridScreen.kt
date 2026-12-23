package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.GridState
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.ui.library.CardGrid
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.FilterSheet
import io.github.feluminais.reelcabin.ui.library.FiltersButton
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.TabBar
import io.github.feluminais.reelcabin.ui.library.WatchingStatus
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.yearsText

/** Movies or Shows: the titles of one kind as a grid of posters, with their filters. [empty] is the line shown when there are none. */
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
    onFilter: (TitleFilter) -> Unit = {},
    status: ConnectionStatus? = null,
    watching: WatchingStatus? = null,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    var filtering by rememberSaveable { mutableStateOf(false) }
    val filtered = state.filter.count > 0
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TabBar(
                title,
                onSearch = onSearch,
                status = status,
                watching = watching,
                filters = if (filtered || state.titles.isNotEmpty()) {
                    { FiltersButton(state.filter, onClick = { filtering = true }) }
                } else {
                    null
                },
            )
        },
    ) { padding ->
        val page = Modifier
            .padding(padding)
            .consumeWindowInsets(padding)
        when {
            state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
            state.isEmpty -> PageMessage(if (filtered) stringResource(R.string.library_no_matches) else empty, page)
            state.loading && state.titles.isEmpty() -> PageLoading(page)
            else -> CardGrid(padding) {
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
    if (filtering) FilterSheet(state.filter, state.options, onFilter, onDismiss = { filtering = false })
}

private const val CARD = "card"
