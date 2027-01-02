package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.FilterOptions
import io.github.feluminais.reelcabin.library.GridState
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.library.SearchHit
import io.github.feluminais.reelcabin.library.SearchResults
import io.github.feluminais.reelcabin.library.Seen
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.ui.library.FilterPanel
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

// Home, Movies and Search in each state they can be in. Previews double as the screenshot tests' cases.

@Composable
private fun Home(state: HomeState) {
    ReelCabinTheme {
        HomeScreen(state, previewImages(), onOpen = {}, onSearch = {}, onRetry = {})
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun HomeLoadingPreview() {
    Home(HomeState(loading = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun HomeEmptyPreview() {
    Home(HomeState(loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun HomeErrorPreview() {
    Home(HomeState(loading = false, failed = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun HomeFullPreview() {
    Home(
        HomeState(
            continueWatching = listOf(
                previewContinue(3, "The Wire", "S01E02", positionS = 1_390.0),
                previewContinue(1, "Heat", null, positionS = 2_700.0),
            ),
            recent = previewCards,
            loading = false,
        ),
    )
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun HomeLongTitlePreview() {
    Home(
        HomeState(
            continueWatching = listOf(previewContinue(9, PREVIEW_LONG_NAME, null, positionS = 600.0)),
            recent = listOf(previewCard(9, PREVIEW_LONG_NAME, 2007)) + previewCards.take(2),
            loading = false,
        ),
    )
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun HomeLargeTextPreview() {
    Home(
        HomeState(
            continueWatching = listOf(previewContinue(3, "The Wire", "S01E02", positionS = 1_390.0)),
            recent = previewCards,
            loading = false,
        ),
    )
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun HomeUpcomingPreview() {
    Home(
        HomeState(
            recent = previewCards,
            upcoming = listOf(
                previewUpcoming(3, "The Wire", inDays = 0, episode = "S04E01-E13"),
                previewUpcoming(5, "Severance", inDays = 1),
                previewUpcoming(7, "Slow Horses", inDays = 6),
            ),
            loading = false,
        ),
    )
}

@Preview(showBackground = true, widthDp = 360, heightDp = 640, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun HomeUpcomingLargeTextPreview() {
    Home(
        HomeState(
            upcoming = listOf(
                previewUpcoming(9, PREVIEW_LONG_NAME, inDays = 14, episode = "S10E21-E22"),
                previewUpcoming(5, "Severance", inDays = 6),
            ),
            loading = false,
        ),
    )
}

@Composable
private fun Movies(state: GridState) {
    ReelCabinTheme {
        GridScreen(
            title = stringResource(R.string.tab_movies),
            empty = stringResource(R.string.library_no_movies),
            state = state,
            images = previewImages(),
            onOpen = {},
            onSearch = {},
            onRetry = {},
            onFilter = {},
        )
    }
}

private val filter = TitleFilter(genre = "Crime", actor = "Philip Seymour Hoffman", minRating = 7.0, seen = Seen.Unwatched)

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun GridFilteredPreview() {
    Movies(GridState(previewCards.take(2), loading = false, filter = filter))
}

@Composable
private fun Panel(filter: TitleFilter, results: Boolean) {
    ReelCabinTheme {
        Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
            FilterPanel(filter, FilterOptions(), onChange = {}, results = results)
        }
    }
}

// What the sheet holds: a screenshot has no window for the sheet itself.
@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun FiltersPreview() {
    Panel(TitleFilter(), results = true)
}

@Preview(showBackground = true, widthDp = 330, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun FiltersLargeTextPreview() {
    Panel(filter, results = false)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun GridLoadingPreview() {
    Movies(GridState(loading = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun GridEmptyPreview() {
    Movies(GridState(loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun GridErrorPreview() {
    Movies(GridState(loading = false, failed = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun GridFullPreview() {
    Movies(GridState(titles = previewCards, loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun GridLongTitlePreview() {
    Movies(GridState(titles = listOf(previewCard(9, PREVIEW_LONG_NAME, 2007)) + previewCards.take(2), loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun GridLargeTextPreview() {
    Movies(GridState(titles = previewCards, loading = false))
}

@Composable
private fun Search(query: String, results: SearchResults) {
    ReelCabinTheme {
        SearchScreen(query, results, previewImages(), onQueryChange = {}, onOpen = {}, onBack = {})
    }
}

private val hits = SearchResults.Hits(
    listOf(
        SearchHit(2, TitleKind.Movie, "Dune", 2021, null),
        SearchHit(7, TitleKind.Movie, "Dune: Part Two", 2024, null),
        SearchHit(8, TitleKind.Show, "Dune: Prophecy", 2024, null),
    ),
)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SearchLoadingPreview() {
    Search("dune", SearchResults.Searching)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SearchEmptyPreview() {
    Search("zzz", SearchResults.NoMatches)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SearchErrorPreview() {
    Search("dune", SearchResults.Failed)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SearchFullPreview() {
    Search("dune", hits)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SearchLongTitlePreview() {
    Search("assassination", SearchResults.Hits(listOf(SearchHit(9, TitleKind.Movie, PREVIEW_LONG_NAME, 2007, null))))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun SearchLargeTextPreview() {
    Search("dune", hits)
}
