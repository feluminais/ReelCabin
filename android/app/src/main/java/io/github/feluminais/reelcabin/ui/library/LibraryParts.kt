package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.calculateEndPadding
import androidx.compose.foundation.layout.calculateStartPadding
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridScope
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Star
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import coil3.compose.AsyncImage
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.FileStatus
import io.github.feluminais.reelcabin.library.Poster
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton
import java.util.Locale

/** A poster at the card width, loaded by [images]. A plain tile when the title has none. */
@Composable
internal fun PosterImage(path: String?, images: ImageLoader, modifier: Modifier = Modifier) {
    PosterFill(path, images, modifier.aspectRatio(POSTER_RATIO).clip(MaterialTheme.shapes.small))
}

/** A poster cut to the size [modifier] gives it. */
@Composable
internal fun PosterFill(path: String?, images: ImageLoader, modifier: Modifier = Modifier) {
    val poster = remember(path) { Poster.of(path) }
    AsyncImage(
        model = poster,
        contentDescription = null,
        imageLoader = images,
        contentScale = ContentScale.Crop,
        modifier = modifier.background(MaterialTheme.colorScheme.surfaceVariant),
    )
}

/** A heading that opens a page of its own. */
@Composable
internal fun HeadingLink(heading: String, onOpen: () -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .clickable(role = Role.Button, onClick = onOpen)
            .padding(horizontal = 16.dp, vertical = 12.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(heading, style = MaterialTheme.typography.titleMedium)
        Icon(
            ReelCabinIcons.ChevronRight,
            contentDescription = null,
            tint = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.size(18.dp),
        )
    }
}

/** A page with nothing to list: one line, and Retry when asking again can help. */
@Composable
internal fun PageMessage(text: String, modifier: Modifier = Modifier, onRetry: (() -> Unit)? = null) {
    Column(
        modifier
            .fillMaxSize()
            .padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp, Alignment.CenterVertically),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            text,
            style = MaterialTheme.typography.bodyLarge,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = TextAlign.Center,
        )
        if (onRetry != null) ReelCabinSecondaryButton(onClick = onRetry) { Text(stringResource(R.string.library_retry)) }
    }
}

@Composable
internal fun PageLoading(modifier: Modifier = Modifier) {
    Box(modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
}

/** [this], the insets a list scrolls under, with [space] added on every side. */
@Composable
internal fun PaddingValues.plusSpace(space: Dp): PaddingValues {
    val direction = LocalLayoutDirection.current
    return PaddingValues(
        start = calculateStartPadding(direction) + space,
        top = calculateTopPadding() + space,
        end = calculateEndPadding(direction) + space,
        bottom = calculateBottomPadding() + space,
    )
}

/** What a row says about its file, or null when the watched mark beside it says it all. */
@Composable
internal fun statusText(status: FileStatus): String? = when (status) {
    FileStatus.NoFile -> stringResource(R.string.title_no_file)
    FileStatus.Missing -> stringResource(R.string.title_file_missing)
    is FileStatus.StoppedAt -> stringResource(R.string.title_stopped_at, status.time)
    FileStatus.Watched, FileStatus.Unwatched -> null
}

/** "1995", or "2008–2013" for a show that ended in a later year. */
@Composable
internal fun yearsText(year: Int?, endYear: Int?): String? = when {
    year == null -> null
    endYear == null || endYear == year -> year.toString()
    else -> stringResource(R.string.title_years, year, endYear)
}

/** The scores that are known, each beside its source. Takes no space when there is none. */
@Composable
internal fun RatingsRow(imdb: Double?, tmdb: Double?, modifier: Modifier = Modifier) {
    val scores = listOfNotNull(
        imdb?.let { it to stringResource(R.string.title_imdb) },
        tmdb?.let { it to stringResource(R.string.title_tmdb) },
    )
    if (scores.isEmpty()) return
    Row(modifier, horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
        scores.forEach { (score, source) ->
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    Icons.Filled.Star,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(16.dp),
                )
                Text(String.format(Locale.ROOT, "%.1f", score), style = MaterialTheme.typography.labelLarge)
                Text(source, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

/** The grid every page of cards has. */
@Composable
internal fun CardGrid(
    padding: PaddingValues,
    modifier: Modifier = Modifier,
    state: LazyGridState = rememberLazyGridState(),
    scrolls: Boolean = true,
    content: LazyGridScope.() -> Unit,
) {
    LazyVerticalGrid(
        columns = GridCells.Adaptive(MIN_CARD_WIDTH),
        state = state,
        userScrollEnabled = scrolls,
        modifier = modifier
            .fillMaxSize()
            .consumeWindowInsets(padding),
        contentPadding = padding.plusSpace(GRID_EDGE),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
        content = content,
    )
}

/** An item as wide as the grid. */
internal fun LazyGridScope.wide(key: String, content: @Composable () -> Unit) {
    item(key = key, span = { GridItemSpan(maxLineSpan) }, contentType = key) { content() }
}

internal const val POSTER_RATIO = 2f / 3f
private val MIN_CARD_WIDTH = 108.dp

/** The space between the grid and the page's edges. */
internal val GRID_EDGE = 16.dp
