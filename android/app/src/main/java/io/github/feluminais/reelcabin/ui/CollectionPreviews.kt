package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.library.CollectionsState
import io.github.feluminais.reelcabin.library.GridState
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.net.CollectionLook
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.library.FolderColorPicker
import io.github.feluminais.reelcabin.ui.library.PosterCard
import io.github.feluminais.reelcabin.ui.library.ReorderGrid
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

// The collections on Home, their page and one collection's. Previews double as the screenshot tests' cases.

internal fun previewEdits(connected: Boolean = true): CollectionEdits =
    CollectionEdits(
        connected,
        onNew = {},
        onRename = {},
        onDelete = {},
        onRemove = { _, _ -> },
        onFolderColor = {},
        order = CollectionOrder(onSort = {}, onReorder = {}, onReorderTitles = { _, _ -> }),
    )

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
            onAddTitles = {},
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

@Preview(showBackground = true, widthDp = 360, heightDp = 640, fontScale = 1.3f)
@Composable
internal fun CollectionLargeTextPreview() {
    Collection(1)
}

/** Folders in their own colors, one with a color of no swatch. */
@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun CollectionsColorsPreview() {
    val colors = listOf("#C9483F", "theme", "#3F8F50", "#12AB34")
    Collections(previewCollections.zip(colors) { one, color -> one.copy(look = CollectionLook(color)) })
}

@Composable
private fun AddTitles() {
    ReelCabinTheme {
        AddTitlesScreen(
            previewCollections[1].id,
            CollectionsState(previewCollections, loading = false),
            GridState(previewCards, loading = false),
            previewImages(),
            onToggle = {},
            onRetry = {},
            onBack = {},
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 600, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun ReorderPreview() {
    ReelCabinTheme {
        Surface {
            ReorderGrid(previewCards, { it.titleId }, PaddingValues(), onReorder = {}) { card, placed ->
                PosterCard(card.name, card.year?.toString(), card.posterPath, previewImages(), onClick = null, placed)
            }
        }
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun AddTitlesPreview() {
    AddTitles()
}

@Preview(showBackground = true, widthDp = 360, heightDp = 640, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun AddTitlesLargeTextPreview() {
    AddTitles()
}

@Composable
private fun FolderColor(color: String?) {
    ReelCabinTheme {
        Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
            FolderColorPicker(previewCollections[0], previewImages(), color, onPick = {}, Modifier.padding(24.dp))
        }
    }
}

// What the dialog holds: a screenshot has no window for the dialog itself.
@Preview(showBackground = true, widthDp = 330)
@Composable
internal fun FolderColorPreview() {
    FolderColor(null)
}

@Preview(showBackground = true, widthDp = 330, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun FolderColorCustomPreview() {
    FolderColor("#12AB34")
}
