package io.github.feluminais.reelcabin.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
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
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.FilterEntry
import io.github.feluminais.reelcabin.library.SearchFilters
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
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/**
 * Search: a field in the bar, and what matches below it: the library's titles, people, genres, and titles the library
 * doesn't have, which open as a sheet. With filters on, a row leads to the page of what they let through instead.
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
    narrowing: SearchNarrowing = SearchNarrowing(),
    saved: SavedTitles? = null,
) {
    var sheet by remember { mutableStateOf<SearchCandidate?>(null) }
    val focus = remember { FocusRequester() }
    // Focused when the page opens, not again on the way back from a title.
    var focused by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(focus) {
        if (!focused) focus.requestFocus()
        focused = true
    }

    BackHandler(enabled = narrowing.entry != null) { narrowing.onClose() }
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            Column(Modifier.background(MaterialTheme.colorScheme.surfaceContainerLow)) {
                TopAppBar(
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                        navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                    ),
                    navigationIcon = { BackButton(if (narrowing.entry != null) narrowing.onClose else onBack) },
                    title = { SearchField(query, onQueryChange, narrowing, Modifier.fillMaxWidth().focusRequester(focus)) },
                )
                if (narrowing.entry == null) FilterChips(narrowing) else EntryHint(narrowing.entry, narrowing.onClose)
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
                SearchResults.Idle -> BrowseRow(query, narrowing, Modifier.padding(padding))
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
                    peopleRows(results, images) { if (narrowing.entry == null) onOpenPerson(it.id, it.name) else narrowing.onPick(it) }
                    genreRows(results, onOpenGenre)
                    onlineRows(results, images, onOpen = { sheet = it })
                }
            }
        }
    }
    sheet?.let { OnlineTitleSheet(it, images, onDismiss = { sheet = null }, saved = saved) }
}

/** Leads to the page of what the filters let through. Not there without any, or while one is being typed. */
@Composable
private fun BrowseRow(query: String, narrowing: SearchNarrowing, modifier: Modifier = Modifier) {
    if (narrowing.entry != null || narrowing.filters.isEmpty) return
    ActionRow(stringResource(R.string.search_browse), searchLabel(narrowing.filters, query), narrowing.onBrowse, modifier)
}

/** One field for the query and for a filter's value, so the keyboard stays up between them. */
@Composable
private fun SearchField(query: String, onQueryChange: (String) -> Unit, narrowing: SearchNarrowing, modifier: Modifier = Modifier) {
    val keyboard = LocalSoftwareKeyboardController.current
    val entry = narrowing.entry
    val text = if (entry == null) query else narrowing.entryText
    // The caret goes to the end of a text that wasn't typed here: the query coming back, or digits with a letter left out.
    var typed by remember(entry) { mutableStateOf(TextFieldValue(text, TextRange(text.length))) }
    val shown = if (typed.text == text) typed else TextFieldValue(text, TextRange(text.length))
    val years = entry == FilterEntry.Year || entry == FilterEntry.Years
    TextField(
        value = shown,
        onValueChange = {
            typed = it
            if (it.text != text) (if (entry == null) onQueryChange else narrowing.onType)(it.text)
        },
        placeholder = if (entry == null) ({ Text(stringResource(R.string.library_search)) }) else null,
        prefix = entry?.let { { Text(stringResource(it.label), Modifier.padding(end = 8.dp), MaterialTheme.colorScheme.secondary) } },
        trailingIcon = entry?.let { { ReelCabinTextLink(onClick = narrowing.onAdd) { Text(stringResource(R.string.search_filter_add)) } } },
        singleLine = true,
        visualTransformation = if (entry == FilterEntry.Years) YearsDash else VisualTransformation.None,
        keyboardOptions = KeyboardOptions(
            keyboardType = if (years) KeyboardType.Number else KeyboardType.Text,
            imeAction = if (entry == null) ImeAction.Search else ImeAction.Done,
        ),
        keyboardActions = KeyboardActions(
            onSearch = { if (narrowing.filters.isEmpty) keyboard?.hide() else narrowing.onBrowse() },
            onDone = { narrowing.onAdd() },
        ),
        colors = TextFieldDefaults.colors(
            focusedContainerColor = Color.Transparent,
            unfocusedContainerColor = Color.Transparent,
            focusedIndicatorColor = Color.Transparent,
            unfocusedIndicatorColor = Color.Transparent,
            cursorColor = MaterialTheme.colorScheme.primary,
        ),
        modifier = modifier,
    )
}

private val FilterEntry.label: Int
    get() = when (this) {
        FilterEntry.Director -> R.string.search_director
        FilterEntry.Year -> R.string.search_year
        FilterEntry.Years -> R.string.search_years
    }

/** The filters that are on, each taken off by a tap, then the ones that can be added. */
@Composable
private fun FilterChips(narrowing: SearchNarrowing, modifier: Modifier = Modifier) {
    val filters = narrowing.filters
    Row(
        modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        filters.director?.let { SearchChip(directorLabel(it), on = true, onClick = { narrowing.onChange(filters.copy(director = null)) }) }
        filters.years?.let { SearchChip(yearsLabel(it), on = true, onClick = { narrowing.onChange(filters.copy(years = null)) }) }
        FilterEntry.entries.forEach { entry ->
            val open = if (entry == FilterEntry.Director) filters.director == null else filters.years == null
            if (open) SearchChip(stringResource(entry.label), on = false, onClick = { narrowing.onOpen(entry) })
        }
    }
}

@Composable
private fun SearchChip(text: String, on: Boolean, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    val remove = stringResource(R.string.search_filter_remove)
    Box(
        modifier
            .heightIn(min = 48.dp)
            .clickable(onClickLabel = remove.takeIf { on }, role = Role.Button, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Row(
            Modifier
                .background(if (on) colors.surfaceContainerHighest else Color.Transparent, MaterialTheme.shapes.small)
                .border(1.dp, colors.outlineVariant, MaterialTheme.shapes.small)
                .padding(horizontal = 12.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(text, style = MaterialTheme.typography.labelLarge, color = if (on) colors.onSurface else colors.secondary)
            if (on) Icon(ReelCabinIcons.Close, contentDescription = null, tint = colors.onSurfaceVariant, modifier = Modifier.size(14.dp))
        }
    }
}

/** What the filter being typed takes, and the way back to the query. */
@Composable
private fun EntryHint(entry: FilterEntry, onCancel: () -> Unit, modifier: Modifier = Modifier) {
    val hint = when (entry) {
        FilterEntry.Director -> R.string.search_director_hint
        FilterEntry.Year -> R.string.search_year_hint
        FilterEntry.Years -> R.string.search_years_hint
    }
    Row(
        modifier
            .heightIn(min = 48.dp)
            .padding(start = 16.dp, end = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            stringResource(hint),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.weight(1f),
        )
        ReelCabinTextLink(onClick = onCancel) { Text(stringResource(R.string.settings_cancel)) }
    }
}

/** What a filtered search looks for, such as "Director: Michael Mann · Years: 1990–1999 · heat". */
@Composable
internal fun searchLabel(filters: SearchFilters, text: String): String = listOfNotNull(
    filters.director?.let { directorLabel(it) },
    filters.years?.let { yearsLabel(it) },
    text.trim().takeIf { it.isNotEmpty() },
).joinToString(" · ")

@Composable
private fun directorLabel(director: SearchFilters.Director): String = stringResource(R.string.search_director_value, director.name)

@Composable
private fun yearsLabel(years: IntRange): String =
    if (years.first == years.last) {
        stringResource(R.string.search_year_value, years.first)
    } else {
        stringResource(R.string.search_years_value, years.first, years.last)
    }

// A dash between the two years. A number pad may have none to type.
private object YearsDash : VisualTransformation {
    override fun filter(text: AnnotatedString): TransformedText {
        val dash = SearchFilters.YEAR_LENGTH
        if (text.length <= dash) return TransformedText(text, OffsetMapping.Identity)
        return TransformedText(
            AnnotatedString(text.text.take(dash) + "–" + text.text.drop(dash)),
            object : OffsetMapping {
                override fun originalToTransformed(offset: Int): Int = if (offset <= dash) offset else offset + 1

                override fun transformedToOriginal(offset: Int): Int = if (offset <= dash) offset else offset - 1
            },
        )
    }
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

private fun LazyListScope.peopleRows(results: SearchResults.Hits, images: ImageLoader, onOpen: (SearchPerson) -> Unit) {
    if (results.people.isEmpty()) return
    heading(R.string.search_people, first = results.hits.isEmpty())
    itemsIndexed(
        results.people,
        key = { _, person -> "person:${person.id}:${person.name}" },
        contentType = { _, _ -> PERSON },
    ) { index, person ->
        if (index > 0) ReelCabinRule(Modifier.padding(start = TEXT_START))
        PersonRow(person, images, onClick = { onOpen(person) })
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
    heading(R.string.online_heading, first = results.hits.isEmpty() && results.people.isEmpty() && results.genres.isEmpty())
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
