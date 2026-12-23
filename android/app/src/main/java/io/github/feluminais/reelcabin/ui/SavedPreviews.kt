package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.library.SavedSort
import io.github.feluminais.reelcabin.library.SavedState
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.library.TitleKey
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.ui.library.OnlineTitleDetails
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

// The Saved page, its row on Home and its button in the sheet. Previews double as the screenshot tests' cases.

@Composable
private fun Saved(state: SavedState) {
    ReelCabinTheme {
        SavedScreen(
            previewSavedTitles(state),
            previewImages(),
            onOpen = {},
            onSort = {},
            onFilter = {},
            onRetry = {},
            onBack = {},
            downloadBadges = mapOf(1 to DownloadBadge.Full),
        )
    }
}

private val all = SavedState(previewSaved, previewSaved, loading = false)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SavedPreview() {
    Saved(all)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 400, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun SavedEmptyPreview() {
    Saved(SavedState(emptyList(), loading = false))
}

@Preview(showBackground = true, widthDp = 360, heightDp = 640, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun SavedLargeTextPreview() {
    Saved(all.copy(sort = SavedSort.Rating, filter = TitleFilter(kind = TitleKind.Movie)))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun HomeSavedPreview() {
    ReelCabinTheme {
        HomeScreen(
            HomeState(recent = previewCards, loading = false),
            previewImages(),
            onOpen = {},
            onSearch = {},
            onRetry = {},
            saved = HomeSaved(previewSavedTitles(all), onOpenAll = {}),
        )
    }
}

@Composable
private fun Sheet(state: SavedState, connected: Boolean = true) {
    ReelCabinTheme {
        Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
            OnlineTitleDetails(previewOnline, previewImages(), saved = previewSavedTitles(state, connected))
        }
    }
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun OnlineTitleSavePreview() {
    Sheet(all)
}

@Preview(showBackground = true, widthDp = 360, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun OnlineTitleNotSavedPreview() {
    Sheet(all.copy(notSaved = TitleKey(previewOnline.kind, previewOnline.tmdbId)))
}
