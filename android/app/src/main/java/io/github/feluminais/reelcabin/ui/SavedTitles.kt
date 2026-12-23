package io.github.feluminais.reelcabin.ui

import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.stringResource
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.SavedEvent
import io.github.feluminais.reelcabin.library.SavedState
import io.github.feluminais.reelcabin.library.SavedViewModel
import io.github.feluminais.reelcabin.library.TitleKey
import io.github.feluminais.reelcabin.library.key
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.WatchlistEntry
import io.github.feluminais.reelcabin.ui.library.CardAction
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.OnlineTitleSheet
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.actionsFor
import io.github.feluminais.reelcabin.ui.library.yearsText

/**
 * What the pages do with the account's saved titles. [connected]: the server is there to take a change. Without it every
 * change is off and says so.
 *
 * @property onToggle saves a title or takes it off, for a sheet that shows which it is.
 * @property onRemove takes one off and offers it back.
 */
public class SavedTitles(
    public val state: SavedState,
    public val connected: Boolean,
    public val onToggle: (TitleKey) -> Unit,
    public val onRemove: (TitleKey) -> Unit,
)

/** The Saved row on Home: the titles saved last, and where its heading leads. */
public class HomeSaved(public val titles: SavedTitles, public val onOpenAll: () -> Unit)

/** The menu entry that takes [title] off the list. Null when it isn't on it. */
@Composable
internal fun SavedTitles.removeAction(title: TitleKey): CardAction? {
    val label = stringResource(R.string.saved_remove)
    val note = if (connected) null else stringResource(R.string.card_not_connected)
    return if (state.holds(title)) CardAction(label, connected, note) { onRemove(title) } else null
}

/** Opens a saved title: its page, or a sheet when the library doesn't have it. */
@Composable
internal fun rememberSavedOpener(saved: SavedTitles, images: ImageLoader, onOpen: (titleId: Int) -> Unit): (WatchlistEntry) -> Unit {
    var sheet by remember { mutableStateOf<SearchCandidate?>(null) }
    sheet?.let { OnlineTitleSheet(it, images, onDismiss = { sheet = null }, saved = saved) }
    return { title ->
        val id = title.libraryTitleId
        if (id != null) onOpen(id) else sheet = title.candidate()
    }
}

private fun WatchlistEntry.candidate() = SearchCandidate(
    tmdbId,
    kind,
    name,
    year = year,
    popularity = 0.0,
    rating = rating,
    posterPath = posterPath,
    overview = overview,
    voteCount = tmdbVotes,
    imdbRating = imdbRating,
    tmdbRating = tmdbRating,
    ratingFrom = ratingFrom,
)

/** The poster of a saved title, which says when the library has it. */
@Composable
internal fun SavedCard(
    title: WatchlistEntry,
    images: ImageLoader,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    downloadBadges: Map<Int, DownloadBadge> = emptyMap(),
    actions: List<CardAction> = emptyList(),
) {
    PosterCard(
        name = title.name,
        detail = listOfNotNull(
            yearsText(title.year, title.endYear),
            stringResource(R.string.browse_library).takeIf { title.libraryTitleId != null },
        ).joinToString(" · "),
        posterPath = title.posterPath,
        images = images,
        onClick = onClick,
        modifier = modifier,
        downloadBadge = title.libraryTitleId?.let(downloadBadges::get) ?: DownloadBadge.None,
        actions = actions,
    )
}

/** The menu of a saved title's card. [menu] adds what any library title has. */
@Composable
internal fun SavedTitles.actionsFor(title: WatchlistEntry, menu: CardMenu?): List<CardAction> =
    title.libraryTitleId?.let { menu?.actionsFor(CardTitle(it, title.name, null)) }.orEmpty() + listOfNotNull(removeAction(title.key))

/** The messages after a title was taken off the list. */
@Composable
internal fun SavedMessages(saved: SavedViewModel, snackbars: SnackbarHostState) {
    val resources = LocalResources.current
    LaunchedEffect(saved, resources) {
        saved.events.collect { event ->
            when (event) {
                SavedEvent.NotSaved -> snackbars.showSnackbar(resources.getString(R.string.title_mark_not_saved))
                is SavedEvent.Removed -> {
                    val answer = snackbars.showSnackbar(
                        resources.getString(R.string.saved_removed, event.name),
                        actionLabel = resources.getString(R.string.card_undo),
                        duration = SnackbarDuration.Short,
                    )
                    if (answer == SnackbarResult.ActionPerformed) saved.onUndo(event)
                }
            }
        }
    }
}
