package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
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
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.BrowseState
import io.github.feluminais.reelcabin.library.BrowseTarget
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.net.PersonDetails
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.CardGrid
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.FilterSheet
import io.github.feluminais.reelcabin.ui.library.FiltersButton
import io.github.feluminais.reelcabin.ui.library.OnlineNote
import io.github.feluminais.reelcabin.ui.library.OnlineTitleSheet
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.PersonPhoto
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.professionText
import io.github.feluminais.reelcabin.ui.library.wide
import io.github.feluminais.reelcabin.ui.library.yearsText
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.title.Overview
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException
import java.time.format.FormatStyle

/**
 * The page of a person, a genre or a filtered search: for a person their photo and who they are, then the library's
 * titles and the ones the library doesn't have, which open as a sheet. The filters apply to both.
 */
@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
public fun BrowseScreen(
    target: BrowseTarget,
    state: BrowseState,
    images: ImageLoader,
    onOpen: (titleId: Int) -> Unit,
    onRetry: () -> Unit,
    onFilter: (TitleFilter) -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
    saved: SavedTitles? = null,
) {
    var sheet by remember { mutableStateOf<SearchCandidate?>(null) }
    var filtering by rememberSaveable { mutableStateOf(false) }
    val filtered = state.filter.count > 0
    val nothing = stringResource(if (filtered) R.string.library_no_matches else R.string.browse_nothing)
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = {
                    when (target) {
                        is BrowseTarget.Genre -> Text(target.name, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        is BrowseTarget.Person -> Unit
                        is BrowseTarget.Search -> Text(
                            searchLabel(target.filters, target.text),
                            style = MaterialTheme.typography.titleMedium,
                            maxLines = 2,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                },
                navigationIcon = { BackButton(onBack) },
                actions = {
                    if (filtered || state.library.isNotEmpty() || state.online.isNotEmpty()) {
                        FiltersButton(state.filter, onClick = { filtering = true })
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                    navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                ),
            )
        },
    ) { padding ->
        when {
            state.loading -> PageLoading(Modifier.padding(padding))
            state.isEmpty && target !is BrowseTarget.Person -> PageMessage(nothing, Modifier.padding(padding))
            else -> BrowseGrid(
                target,
                state,
                images,
                padding,
                onOpen,
                onRetry,
                onOpenOnline = { sheet = it },
                downloadBadges = downloadBadges,
                menu = menu,
            )
        }
    }
    sheet?.let { OnlineTitleSheet(it, images, onDismiss = { sheet = null }, saved = saved) }
    if (filtering) FilterSheet(state.filter, state.options, onFilter, onDismiss = { filtering = false }, results = true)
}

@Composable
private fun BrowseGrid(
    target: BrowseTarget,
    state: BrowseState,
    images: ImageLoader,
    padding: PaddingValues,
    onOpen: (titleId: Int) -> Unit,
    onRetry: () -> Unit,
    onOpenOnline: (SearchCandidate) -> Unit,
    modifier: Modifier = Modifier,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    menu: CardMenu? = null,
) {
    CardGrid(padding, modifier) {
        if (target is BrowseTarget.Person) {
            wide(KEY_PERSON) { PersonHeader(target.name, state.person, images) }
        }
        if (state.library.isNotEmpty()) {
            wide(KEY_LIBRARY) { Heading(stringResource(R.string.browse_library), rule = target is BrowseTarget.Person) }
            items(state.library, key = { it.card.titleId }, contentType = { CARD }) { title ->
                val card = title.card
                PosterCard(
                    name = card.name,
                    detail = listOfNotNull(yearsText(card.year, card.endYear), title.role).joinToString(" · "),
                    posterPath = card.posterPath,
                    images = images,
                    onClick = { onOpen(card.titleId) },
                    downloadBadge = downloadBadges[card.titleId] ?: DownloadBadge.None,
                    actions = menu?.actionsFor(CardTitle(card.titleId, card.name, card.state)).orEmpty(),
                )
            }
        }
        if (state.online.isNotEmpty() || state.lookingOnline || state.onlineFailed) {
            wide(KEY_ONLINE) {
                Heading(stringResource(R.string.online_heading), rule = target is BrowseTarget.Person || state.library.isNotEmpty())
            }
        }
        if (state.online.isEmpty() && (state.lookingOnline || state.onlineFailed)) {
            wide(KEY_NOTE) { OnlineNote(looking = state.lookingOnline, onRetry = onRetry) }
        }
        if (state.isEmpty && state.filter.count > 0) {
            wide(KEY_NOTE) { Heading(stringResource(R.string.library_no_matches), rule = true) }
        }
        items(state.online, key = { "${it.kind}:${it.tmdbId}" }, contentType = { CARD }) { title ->
            PosterCard(
                name = title.name,
                detail = listOfNotNull(title.year?.toString(), title.role).joinToString(" · "),
                posterPath = title.posterPath,
                images = images,
                onClick = { onOpenOnline(title) },
            )
        }
    }
}

@Composable
private fun Heading(text: String, rule: Boolean, modifier: Modifier = Modifier) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(16.dp)) {
        if (rule) ReelCabinRule()
        Text(text, style = MaterialTheme.typography.titleMedium)
    }
}

@Composable
private fun PersonHeader(name: String, person: PersonDetails?, images: ImageLoader, modifier: Modifier = Modifier) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp), verticalAlignment = Alignment.CenterVertically) {
            PersonPhoto(name, person?.profilePath, images, PHOTO)
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(name, style = MaterialTheme.typography.headlineSmall)
                val facts = listOfNotNull(
                    professionText(person?.department),
                    listOfNotNull(
                        person?.birthday?.let { stringResource(R.string.person_born, dateText(it)) },
                        person?.birthplace,
                    ).joinToString(", ").takeIf { it.isNotEmpty() },
                    person?.deathday?.let { stringResource(R.string.person_died, dateText(it)) },
                )
                facts.forEach {
                    Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
        person?.biography?.let { Overview(it, contentPadding = PaddingValues(vertical = 4.dp)) }
    }
}

/** The server's date, such as 1970-01-02, as this phone writes dates. */
private fun dateText(date: String): String = try {
    LocalDate.parse(date).format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM))
} catch (_: DateTimeParseException) {
    date
}

private val PHOTO = 112.dp
private const val KEY_PERSON = "person"
private const val KEY_LIBRARY = "library"
private const val KEY_ONLINE = "online"
private const val KEY_NOTE = "note"
private const val CARD = "card"
