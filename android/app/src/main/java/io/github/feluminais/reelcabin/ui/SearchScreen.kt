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
import androidx.compose.foundation.lazy.LazyListScope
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
import io.github.feluminais.reelcabin.library.SearchPerson
import io.github.feluminais.reelcabin.library.SearchResults
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.ui.downloads.DownloadedTag
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.OnlineNote
import io.github.feluminais.reelcabin.ui.library.OnlineTitleSheet
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PersonPhoto
import io.github.feluminais.reelcabin.ui.library.PosterImage
import io.github.feluminais.reelcabin.ui.library.professionText
import io.github.feluminais.reelcabin.ui.theme.FocusClearContainer
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule

/**
 * Search: a field in the bar, and what matches below it: the library's titles, people, genres, and titles the library
 * doesn't have, which open as a sheet.
 */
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
    onOpenPerson: (id: Int, name: String) -> Unit = { _, _ -> },
    onOpenGenre: (String) -> Unit = {},
) {
    var sheet by remember { mutableStateOf<SearchCandidate?>(null) }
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
                    hitRows(results.hits, images, onOpen, downloadBadges)
                    peopleRows(results, images, onOpenPerson)
                    genreRows(results, onOpenGenre)
                    onlineRows(results, images, onOpen = { sheet = it })
                }
            }
        }
    }
    sheet?.let { OnlineTitleSheet(it, images, onDismiss = { sheet = null }) }
}

private fun LazyListScope.hitRows(
    hits: List<SearchHit>,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    downloadBadges: Map<Int, DownloadBadge>,
) {
    itemsIndexed(hits, key = { _, hit -> hit.titleId }, contentType = { _, _ -> HIT }) { index, hit ->
        if (index > 0) ReelCabinRule(Modifier.padding(start = TEXT_START))
        HitRow(
            hit.name,
            hit.year,
            hit.posterPath,
            images,
            onClick = { onOpen(hit.titleId) },
            downloadBadge = downloadBadges[hit.titleId] ?: DownloadBadge.None,
        )
    }
}

private fun LazyListScope.peopleRows(results: SearchResults.Hits, images: ImageLoader, onOpen: (id: Int, name: String) -> Unit) {
    if (results.people.isEmpty()) return
    heading(R.string.search_people, first = results.hits.isEmpty())
    itemsIndexed(
        results.people,
        key = { _, person -> "person:${person.id}:${person.name}" },
        contentType = { _, _ -> PERSON },
    ) { index, person ->
        if (index > 0) ReelCabinRule(Modifier.padding(start = TEXT_START))
        PersonRow(person, images, onClick = { onOpen(person.id, person.name) })
    }
}

private fun LazyListScope.genreRows(results: SearchResults.Hits, onOpen: (String) -> Unit) {
    if (results.genres.isEmpty()) return
    heading(R.string.search_genres, first = results.hits.isEmpty() && results.people.isEmpty())
    itemsIndexed(results.genres, key = { _, genre -> "genre:$genre" }, contentType = { _, _ -> GENRE }) { index, genre ->
        if (index > 0) ReelCabinRule(Modifier.padding(horizontal = 16.dp))
        Text(
            genre,
            style = MaterialTheme.typography.bodyLarge,
            modifier = Modifier
                .fillMaxWidth()
                .clickable { onOpen(genre) }
                .padding(horizontal = 16.dp, vertical = 14.dp),
        )
    }
}

/** The titles the library doesn't have, or where they will be while the server still looks, or that it couldn't. */
private fun LazyListScope.onlineRows(results: SearchResults.Hits, images: ImageLoader, onOpen: (SearchCandidate) -> Unit) {
    if (results.online.isEmpty() && !results.lookingOnline && !results.onlineFailed) return
    heading(R.string.online_not_in_library, first = results.hits.isEmpty() && results.people.isEmpty() && results.genres.isEmpty())
    if (results.online.isEmpty()) {
        item(key = NOTE, contentType = NOTE) { OnlineNote(looking = results.lookingOnline, Modifier.padding(horizontal = 16.dp)) }
    }
    itemsIndexed(
        results.online,
        key = { _, title -> "online:${title.kind}:${title.tmdbId}" },
        contentType = { _, _ -> HIT },
    ) { index, title ->
        if (index > 0) ReelCabinRule(Modifier.padding(start = TEXT_START))
        HitRow(title.name, title.year, title.posterPath, images, onClick = { onOpen(title) })
    }
}

private fun LazyListScope.heading(text: Int, first: Boolean) {
    item(key = "heading:$text", contentType = HEADING) {
        if (!first) ReelCabinRule(Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
        Text(
            stringResource(text),
            style = MaterialTheme.typography.titleMedium,
            modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 4.dp),
        )
    }
}

@Composable
private fun PersonRow(person: SearchPerson, images: ImageLoader, onClick: () -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        PersonPhoto(person.name, person.profilePath, images, 56.dp)
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(person.name, style = MaterialTheme.typography.bodyLarge, maxLines = 2, overflow = TextOverflow.Ellipsis)
            val inLibrary = person.inLibrary.takeIf { it > 0 }?.let { stringResource(R.string.search_in_library, it) }
            val detail = listOfNotNull(professionText(person.department), inLibrary).joinToString(" · ")
            if (detail.isNotEmpty()) {
                Text(detail, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

@Composable
private fun HitRow(
    name: String,
    year: Int?,
    posterPath: String?,
    images: ImageLoader,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    downloadBadge: DownloadBadge = DownloadBadge.None,
) {
    Row(
        modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        PosterImage(posterPath, images, Modifier.width(56.dp))
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(name, style = MaterialTheme.typography.bodyLarge, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                year?.let {
                    Text(it.toString(), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                if (downloadBadge != DownloadBadge.None) {
                    DownloadedTag(partial = downloadBadge == DownloadBadge.Partial)
                }
            }
        }
    }
}

// Where a row's text starts, past its picture: the rule between rows starts there.
private val TEXT_START = 88.dp
private const val HIT = "hit"
private const val PERSON = "person"
private const val GENRE = "genre"
private const val HEADING = "heading"
private const val NOTE = "note"
