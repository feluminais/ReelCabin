package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.runtime.Composable
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.library.CollectionsState
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

// The collections on Home, their page and one collection's. Previews double as the screenshot tests' cases.

internal fun previewEdits(connected: Boolean = true): CollectionEdits =
    CollectionEdits(connected, onNew = {}, onRename = {}, onDelete = {}, onRemove = { _, _ -> })

@Composable
private fun Collections(list: List<CollectionView>, connected: Boolean = true) {
    ReelCabinTheme {
        CollectionsScreen(
            CollectionsState(list, loading = false),
            previewImages(),
            previewEdits(connected),
            onOpen = {},
            onRetry = {},
            onBack = {},
        )
    }
}

@Composable
private fun Collection(id: Int) {
    ReelCabinTheme {
        CollectionScreen(
            id,
            CollectionsState(previewCollections, loading = false),
            previewImages(),
            previewEdits(),
            onOpen = {},
            onRetry = {},
            onBack = {},
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 1100)
@Composable
internal fun HomeCollectionsPreview() {
    ReelCabinTheme {
        HomeScreen(
            HomeState(recent = previewCards, loading = false),
            previewImages(),
            onOpen = {},
            onSearch = {},
            onRetry = {},
            collections = HomeCollections(previewCollections, previewEdits(), onOpen = {}, onOpenAll = {}),
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun CollectionsPreview() {
    Collections(previewCollections)
}

@Preview(showBackground = true, widthDp = 844, heightDp = 390, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun CollectionsLandscapePreview() {
    Collections(previewCollections)
}

@Preview(showBackground = true, widthDp = 800, heightDp = 1280, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun CollectionsTabletPreview() {
    Collections(previewCollections)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun CollectionsOfflinePreview() {
    Collections(emptyList(), connected = false)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun CollectionPreview() {
    Collection(1)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun CollectionEmptyPreview() {
    Collection(4)
}
