package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.SavedSort
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.CardGrid
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.FilterSheet
import io.github.feluminais.reelcabin.ui.library.FiltersButton
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.SortButton
import io.github.feluminais.reelcabin.ui.library.wide

/** Every title the account saved, in the library or not. */
@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
public fun SavedScreen(
    saved: SavedTitles,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    onSort: (SavedSort) -> Unit,
    onFilter: (TitleFilter) -> Unit,
    onRetry: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    val state = saved.state
    var filtering by rememberSaveable { mutableStateOf(false) }
    val open = rememberSavedOpener(saved, images, onOpen)
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = { Text(stringResource(R.string.saved)) },
                navigationIcon = { BackButton(onBack) },
                actions = { if (!state.list.isNullOrEmpty()) FiltersButton(state.filter, onClick = { filtering = true }) },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                    navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                    actionIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                ),
            )
        },
    ) { padding ->
        val page = Modifier.padding(padding)
        when {
            state.list == null && state.loading -> PageLoading(page)
            state.list == null && state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
            state.list == null -> PageMessage(stringResource(R.string.connection_server_behind), page)
            state.list.isEmpty() -> PageMessage(stringResource(R.string.saved_none), page)
            else -> CardGrid(padding) {
                // Its icon stands above the posters' edge, without the link's own padding.
                wide(KEY_SORT) { SortButton(SavedSort.entries, state.sort, { it.label }, onSort, Modifier.offset(x = (-12).dp)) }
                if (state.shown.isEmpty()) wide(KEY_NOTE) { NoMatches() }
                items(state.shown, key = { "${it.kind}:${it.tmdbId}" }, contentType = { CARD }) { title ->
                    SavedCard(
                        title,
                        images,
                        onClick = { open(title) },
                        downloadBadges = downloadBadges,
                        actions = saved.actionsFor(title, menu),
                    )
                }
            }
        }
    }
    if (filtering) FilterSheet(state.filter, state.options, onFilter, onDismiss = { filtering = false }, results = true)
}

@Composable
private fun NoMatches() {
    Text(
        stringResource(R.string.library_no_matches),
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

private val SavedSort.label: Int
    get() = when (this) {
        SavedSort.Added -> R.string.sort_added
        SavedSort.Name -> R.string.sort_name
        SavedSort.Year -> R.string.sort_year
        SavedSort.Rating -> R.string.sort_rating
    }

private const val KEY_SORT = "sort"
private const val KEY_NOTE = "note"
private const val CARD = "card"
