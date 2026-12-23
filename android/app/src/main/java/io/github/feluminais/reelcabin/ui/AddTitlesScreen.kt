package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.CollectionsState
import io.github.feluminais.reelcabin.library.GridState
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.CardGrid
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.wide
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.FocusClearContainer
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors

/**
 * Every library title by name, with a tick on those in the collection. A tap adds one or takes it out at once, so Done
 * only leads back. [onToggle] is null while there is no connection to keep a change.
 */
@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
public fun AddTitlesScreen(
    collectionId: Int,
    collections: CollectionsState,
    state: GridState,
    images: ImageLoader,
    onToggle: ((TitleCard) -> Unit)?,
    onRetry: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
) {
    var find by rememberSaveable { mutableStateOf("") }
    val shown = remember(state.titles, find) { state.titles.filter { it.name.contains(find.trim(), ignoreCase = true) } }
    val collection = collections.list?.firstOrNull { it.id == collectionId }
    val inside = remember(collection) { collection?.titles.orEmpty().mapTo(mutableSetOf()) { it.titleId } }
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            Column {
                TopAppBar(
                    title = { Text(stringResource(R.string.add_titles), maxLines = 1, overflow = TextOverflow.Ellipsis) },
                    navigationIcon = { BackButton(onBack) },
                    actions = { ReelCabinTextLink(onClick = onBack) { Text(stringResource(R.string.done)) } },
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = MaterialTheme.colorScheme.background,
                        scrolledContainerColor = MaterialTheme.colorScheme.background,
                        navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                    ),
                )
                FindField(find, onChange = { find = it }, Modifier.padding(horizontal = 16.dp).padding(bottom = 8.dp))
            }
        },
    ) { padding ->
        FocusClearContainer {
            val page = Modifier
                .padding(padding)
                .consumeWindowInsets(padding)
                .imePadding()
            LoadedCollections(collections, onRetry, page) {
                when {
                    collection == null -> PageMessage(stringResource(R.string.collection_gone), page)
                    state.failed -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
                    state.isEmpty -> PageMessage(stringResource(R.string.library_nothing_shared), page)
                    state.loading && state.titles.isEmpty() -> PageLoading(page)
                    shown.isEmpty() -> PageMessage(stringResource(R.string.library_no_matches), page)
                    else -> Choices(shown, inside, images, padding, onToggle)
                }
            }
        }
    }
}

@Composable
private fun Choices(
    titles: List<TitleCard>,
    inside: Set<Int>,
    images: ImageLoader,
    padding: PaddingValues,
    onToggle: ((TitleCard) -> Unit)?,
) {
    CardGrid(padding, Modifier.imePadding()) {
        wide(KEY_HINT) {
            Text(
                stringResource(if (onToggle != null) R.string.add_titles_hint else R.string.card_not_connected),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        items(titles, key = { it.titleId }, contentType = { CARD }) { card ->
            PosterCard(
                name = card.name,
                detail = yearsText(card.year, card.endYear),
                posterPath = card.posterPath,
                images = images,
                onClick = onToggle?.let { { it(card) } },
                picked = card.titleId in inside,
            )
        }
    }
}

@Composable
private fun FindField(text: String, onChange: (String) -> Unit, modifier: Modifier = Modifier) {
    val keyboard = LocalSoftwareKeyboardController.current
    OutlinedTextField(
        value = text,
        onValueChange = onChange,
        placeholder = { Text(stringResource(R.string.add_titles_find)) },
        leadingIcon = { Icon(ReelCabinIcons.Search, contentDescription = null, Modifier.size(20.dp)) },
        singleLine = true,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
        colors = reelCabinFieldColors(),
        modifier = modifier.fillMaxWidth(),
    )
}

private const val KEY_HINT = "hint"
private const val CARD = "card"
