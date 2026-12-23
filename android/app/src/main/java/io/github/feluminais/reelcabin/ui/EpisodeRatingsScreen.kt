package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.EpisodeRatingsState
import io.github.feluminais.reelcabin.library.NoRating
import io.github.feluminais.reelcabin.library.RatedEpisode
import io.github.feluminais.reelcabin.library.RatingsFrom
import io.github.feluminais.reelcabin.library.RatingsProgress
import io.github.feluminais.reelcabin.library.statusOf
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.PageMessage
import io.github.feluminais.reelcabin.ui.library.statusText
import io.github.feluminais.reelcabin.ui.theme.RatingColors
import io.github.feluminais.reelcabin.ui.theme.ReelCabinModeChip
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.title.SeasonTabs
import java.time.format.DateTimeFormatter
import java.util.Locale

/** How every episode of a show is rated: a cell each, in the color of its rating. A tap tells the rest. */
@OptIn(ExperimentalMaterial3Api::class) // TopAppBar is still marked experimental in Material 3 1.4.
@Composable
public fun EpisodeRatingsScreen(
    state: EpisodeRatingsState,
    onSourcePick: (RatingsFrom) -> Unit,
    onSeasonPick: (Int) -> Unit,
    onRetry: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
) {
    // The episode whose sheet is open, by its id: the cell behind it may change as ratings arrive.
    var opened by rememberSaveable { mutableStateOf<Int?>(null) }
    Scaffold(
        modifier,
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = { RatingsTitle(state.name) },
                navigationIcon = { BackButton(onBack) },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                    navigationIconContentColor = MaterialTheme.colorScheme.onSurfaceVariant,
                ),
            )
        },
        contentWindowInsets = WindowInsets(0),
    ) { padding ->
        val page = Modifier.padding(padding)
        when {
            state.failedTitle -> PageMessage(stringResource(R.string.library_load_failed), page, onRetry)
            state.progress == RatingsProgress.Reading -> PageLoading(page)
            state.seasons.isEmpty() -> PageMessage(stringResource(R.string.ratings_no_episodes), page)
            else -> Column(page) {
                if (state.choices.isNotEmpty()) SeasonTabs(state.choices, state.season, onSeasonPick)
                RatingsHeader(state, onSourcePick, onRetry)
                RatingsGrid(state, onOpen = { opened = it })
            }
        }
    }
    state.seasons.flatMap { it.episodes }.firstOrNull { it.episode.episodeId == opened }?.let {
        EpisodeSheet(it, onDismiss = { opened = null })
    }
}

@Composable
private fun RatingsTitle(show: String) {
    Column {
        Text(stringResource(R.string.ratings_title), style = MaterialTheme.typography.titleLarge)
        if (show.isNotEmpty()) {
            Text(
                show,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

/** Whose ratings the cells show, what the dot on one means, and how far loading got. Takes no space with nothing to say. */
@Composable
private fun RatingsHeader(state: EpisodeRatingsState, onSourcePick: (RatingsFrom) -> Unit, onRetry: () -> Unit) {
    val status = statusLine(state.progress)
    if (!state.canPickSource && status == null) return
    FlowRow(
        Modifier.fillMaxWidth().padding(horizontal = EDGE, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        if (state.canPickSource) {
            RatingsFrom.entries.forEach { ReelCabinModeChip(stringResource(it.label), it == state.from, onClick = { onSourcePick(it) }) }
        }
        state.filledFrom?.let { FilledLegend(it) }
        if (status != null) {
            Row(Modifier.heightIn(min = 38.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(status, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                if ((state.progress as? RatingsProgress.Done)?.canRetry == true) {
                    ReelCabinTextLink(onClick = onRetry) { Text(stringResource(R.string.library_retry)) }
                }
            }
        }
    }
}

@Composable
private fun FilledLegend(source: RatingSource) {
    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
        Spacer(Modifier.size(DOT).background(MaterialTheme.colorScheme.onSurfaceVariant, CircleShape))
        Text(
            stringResource(R.string.ratings_from, stringResource(source.label)),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

@Composable
private fun statusLine(progress: RatingsProgress): String? = when (progress) {
    RatingsProgress.Reading -> null
    is RatingsProgress.Loading -> if (progress.of > 1) {
        stringResource(R.string.ratings_loading_of, progress.season, progress.of)
    } else {
        stringResource(R.string.ratings_loading)
    }
    is RatingsProgress.Done -> when {
        progress.failed > 0 -> pluralStringResource(R.plurals.ratings_failed, progress.failed, progress.failed)
        progress.partial -> stringResource(R.string.ratings_partial)
        progress.none -> stringResource(R.string.ratings_none)
        else -> null
    }
}

@Composable
private fun RatingsGrid(state: EpisodeRatingsState, onOpen: (episodeId: Int) -> Unit) {
    BoxWithConstraints(Modifier.fillMaxSize()) {
        val columns = if (maxWidth < WIDE) FEW else MANY
        val insets = WindowInsets.navigationBars.asPaddingValues()
        LazyColumn(
            Modifier.fillMaxSize(),
            contentPadding = PaddingValues(start = EDGE, end = EDGE, top = 4.dp, bottom = 16.dp + insets.calculateBottomPadding()),
            verticalArrangement = Arrangement.spacedBy(GAP),
        ) {
            state.seasons.forEach { season ->
                // The tabs name the season of a long show.
                if (state.choices.isEmpty()) seasonHeading(season.season.id, season.season.name)
                items(season.episodes.chunked(columns), key = { it.first().episode.episodeId }, contentType = { LINE }) { line ->
                    RatingsLine(line, columns, onOpen)
                }
            }
        }
    }
}

private fun LazyListScope.seasonHeading(id: Int, name: String) {
    item(key = "season$id", contentType = HEADING) {
        Text(
            name,
            style = MaterialTheme.typography.titleMedium,
            modifier = Modifier.padding(top = 12.dp, bottom = 4.dp).semantics { heading() },
        )
    }
}

/** Up to [columns] cells, after the number of the first. */
@Composable
private fun RatingsLine(episodes: List<RatedEpisode>, columns: Int, onOpen: (episodeId: Int) -> Unit) {
    Row(horizontalArrangement = Arrangement.spacedBy(GAP), verticalAlignment = Alignment.CenterVertically) {
        Text(
            episodes.first().episode.number.toString(),
            style = MaterialTheme.typography.labelMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            maxLines = 1,
            modifier = Modifier.widthIn(min = NUMBER),
        )
        episodes.forEach { RatingCell(it, onClick = { onOpen(it.episode.episodeId) }, Modifier.weight(1f)) }
        repeat(columns - episodes.size) { Spacer(Modifier.weight(1f)) }
    }
}

@Composable
private fun RatingCell(rated: RatedEpisode, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val fill = RatingColors.fill(rated.rounded)
    val text = RatingColors.text(fill)
    val label = stringResource(R.string.ratings_cell, rated.episode.number, rated.episode.name, ratingText(rated))
    Box(
        modifier
            .heightIn(min = CELL)
            .clip(RoundedCornerShape(6.dp))
            .background(fill)
            .clickable(role = Role.Button, onClick = onClick)
            .semantics(mergeDescendants = true) { contentDescription = label },
        contentAlignment = Alignment.Center,
    ) {
        Text(ratingText(rated), color = text, style = MaterialTheme.typography.titleSmall, maxLines = 1, softWrap = false)
        if (rated.filled) Spacer(Modifier.align(Alignment.TopEnd).padding(5.dp).size(DOT).background(text, CircleShape))
    }
}

@Composable
private fun ratingText(rated: RatedEpisode): String =
    rated.rounded?.let { String.format(Locale.ROOT, "%.1f", it) }
        ?: stringResource(if (rated.none is NoRating.Airs) R.string.ratings_tbr else R.string.ratings_unknown)

@OptIn(ExperimentalMaterial3Api::class) // ModalBottomSheet is still marked experimental in Material 3 1.4.
@Composable
private fun EpisodeSheet(rated: RatedEpisode, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
    ) {
        EpisodeDetailsPanel(rated)
    }
}

/** The episode, every rating with its source or why there is none, and what it is about. */
@Composable
internal fun EpisodeDetailsPanel(rated: RatedEpisode, modifier: Modifier = Modifier) {
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    Column(
        modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .navigationBarsPadding()
            .padding(start = 16.dp, end = 16.dp, bottom = 24.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(rated.episode.name, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
            Text(
                stringResource(R.string.ratings_place, rated.episode.season, rated.episode.number),
                style = MaterialTheme.typography.bodyMedium,
                color = muted,
            )
            val facts = facts(rated)
            if (facts.isNotEmpty()) Text(facts, style = MaterialTheme.typography.bodyMedium, color = muted)
        }
        rated.ratings.forEach { rating ->
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(String.format(Locale.ROOT, "%.1f", rating.value), style = MaterialTheme.typography.titleMedium)
                val votes = rating.votes.takeIf { it > 0 }?.let {
                    pluralStringResource(R.plurals.ratings_votes, it, String.format(Locale.ROOT, "%,d", it))
                }
                Text(
                    listOfNotNull(stringResource(rating.source.label), votes).joinToString(" · "),
                    style = MaterialTheme.typography.bodyMedium,
                    color = muted,
                )
            }
        }
        rated.none?.let { Text(noteOf(it), style = MaterialTheme.typography.bodyMedium, color = muted) }
        rated.overview?.let { Text(it, style = MaterialTheme.typography.bodyMedium) }
    }
}

@Composable
private fun facts(rated: RatedEpisode): String {
    val episode = rated.episode
    val status = statusText(statusOf(episode.fileId, episode.missing, episode.watched, episode.positionS))
    val minutes = episode.runtimeMin?.let { stringResource(R.string.title_minutes, it) }
    // A date still ahead is said as the reason there is no rating.
    val aired = episode.airDate.takeIf { rated.none !is NoRating.Airs }
    return listOfNotNull(status, aired, minutes).joinToString(" · ")
}

@Composable
private fun noteOf(none: NoRating): String = when (none) {
    is NoRating.Airs -> stringResource(R.string.ratings_airs, AIRS.format(none.date))
    NoRating.Loading -> stringResource(R.string.ratings_loading)
    NoRating.SeasonFailed -> stringResource(R.string.ratings_season_failed)
    NoRating.ImdbFailed -> stringResource(R.string.ratings_imdb_failed)
    NoRating.RefreshFailed -> stringResource(R.string.ratings_refresh_failed)
    NoRating.NotListed -> stringResource(R.string.ratings_not_listed)
    is NoRating.NoneFrom -> stringResource(R.string.ratings_none_from, stringResource(none.source.label))
    NoRating.Unrated -> stringResource(R.string.ratings_unrated)
}

private val RatingsFrom.label: Int
    get() = when (this) {
        RatingsFrom.Auto -> R.string.ratings_auto
        RatingsFrom.Imdb -> R.string.title_imdb
        RatingsFrom.Tmdb -> R.string.title_tmdb
    }

private val RatingSource.label: Int
    get() = if (this == RatingSource.Imdb) R.string.title_imdb else R.string.title_tmdb

private val AIRS = DateTimeFormatter.ofPattern("d MMM yyyy", Locale.ENGLISH)

private const val LINE = "line"
private const val HEADING = "heading"

// Five cells a line on a phone, ten on a tablet: the lines then start at 1, 6, 11 or 1, 11, 21.
private const val FEW = 5
private const val MANY = 10
private val WIDE = 600.dp
private val EDGE = 16.dp
private val GAP = 4.dp
private val CELL = 44.dp
private val NUMBER = 24.dp
private val DOT = 5.dp
