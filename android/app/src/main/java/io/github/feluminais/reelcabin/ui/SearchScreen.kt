package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.SearchHit
import io.github.feluminais.reelcabin.library.SearchResults
import io.github.feluminais.reelcabin.ui.downloads.DownloadedTag
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PosterImage
import io.github.feluminais.reelcabin.ui.theme.FocusClearContainer
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule

/** Search: a field in the bar, and the library's titles that match it below. */
@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
public fun SearchScreen(
    query: String,
    results: SearchResults,
    images: ImageLoader,
    onQueryChange: (String) -> Unit,
    onOpen: (titleId: Int) -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
) {
    val focus = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    // Focused when the page opens, not again on the way back from a title.
    var focused by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(focus) {
        if (!focused) focus.requestFocus()
        focused = true
    }

    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            Column {
                TopAppBar(
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                        navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                    ),
                    navigationIcon = { BackButton(onBack) },
                    title = {
                        TextField(
                            value = query,
                            onValueChange = onQueryChange,
                            placeholder = { Text(stringResource(R.string.library_search)) },
                            singleLine = true,
                            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                            keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
                            colors = TextFieldDefaults.colors(
                                focusedContainerColor = Color.Transparent,
                                unfocusedContainerColor = Color.Transparent,
                                focusedIndicatorColor = Color.Transparent,
                                unfocusedIndicatorColor = Color.Transparent,
                                cursorColor = MaterialTheme.colorScheme.primary,
                            ),
                            modifier = Modifier
                                .fillMaxWidth()
                                .focusRequester(focus),
                        )
                    },
                )
                ReelCabinRule()
            }
        },
    ) { padding ->
        FocusClearContainer {
            val page = Modifier
                .padding(padding)
                .consumeWindowInsets(padding)
                .imePadding()
            when (results) {
                SearchResults.Idle -> Unit
                SearchResults.Searching -> PageLoading(page)
                SearchResults.NoMatches -> PageMessage(stringResource(R.string.library_no_matches), page)
                SearchResults.Failed -> PageMessage(stringResource(R.string.library_search_failed), page)
                is SearchResults.Hits -> LazyColumn(
                    Modifier
                        .fillMaxSize()
                        .consumeWindowInsets(padding)
                        .imePadding(),
                    contentPadding = padding,
                ) {
                    itemsIndexed(results.hits, key = { _, hit -> hit.titleId }, contentType = { _, _ -> HIT }) { index, hit ->
                        if (index > 0) ReelCabinRule(Modifier.padding(start = 88.dp))
                        HitRow(
                            hit,
                            images,
                            onClick = { onOpen(hit.titleId) },
                            downloadBadge = downloadBadges[hit.titleId] ?: DownloadBadge.None,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun HitRow(
    hit: SearchHit,
    images: ImageLoader,
    onClick: () -> Unit,
    downloadBadge: DownloadBadge,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        PosterImage(hit.posterPath, images, Modifier.width(56.dp))
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(hit.name, style = MaterialTheme.typography.bodyLarge, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                hit.year?.let {
                    Text(it.toString(), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                if (downloadBadge != DownloadBadge.None) {
                    DownloadedTag(partial = downloadBadge == DownloadBadge.Partial)
                }
            }
        }
    }
}

private const val HIT = "hit"
