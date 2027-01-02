package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.downloads.DownloadChoice
import io.github.feluminais.reelcabin.downloads.DownloadProblem
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadedTitle
import io.github.feluminais.reelcabin.downloads.DownloadsState
import io.github.feluminais.reelcabin.library.TitlePerson
import io.github.feluminais.reelcabin.library.TitleState
import io.github.feluminais.reelcabin.ui.downloads.DownloadQualityPanel
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

// A title's page and the Downloads page in each state they can be in. Previews double as the screenshot tests' cases.

@Composable
private fun Title(state: TitleState, everyAction: Boolean = false) {
    ReelCabinTheme {
        TitleScreen(
            state = state,
            images = previewImages(),
            snackbars = remember { SnackbarHostState() },
            onSeasonPick = {},
            onWatchedChange = { _, _ -> },
            onRetry = {},
            onBack = {},
            onPlay = {},
            onDownload = {},
            onWatchTogether = {},
            onOpenElsewhere = if (everyAction) ({}) else null,
            onAddToCollection = if (everyAction) ({}) else null,
            onOpenRatings = if (everyAction) ({}) else null,
            files = if (everyAction) FileActions(onMediaInfo = {}, onTracks = {}, tracksEdited = true) else null,
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun TitleLoadingPreview() {
    Title(TitleState())
}

/** The title is no longer shared: the page has nothing to show. */
@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun TitleEmptyPreview() {
    Title(TitleState(loading = false, gone = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun TitleErrorPreview() {
    Title(TitleState(loading = false, failed = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun TitlePeoplePreview() {
    Title(
        TitleState(
            previewShow(),
            season = 1,
            nextFileId = 102,
            loading = false,
            people = listOf(
                TitlePerson(1, "David Simon", director = true),
                TitlePerson(2, "Dominic West", "Jimmy McNulty"),
                TitlePerson(3, "Sonja Sohn", "Kima Greggs"),
                TitlePerson(4, "Lawrence Gilliard Jr.", "D'Angelo Barksdale"),
            ),
        ),
    )
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun TitleFullPreview() {
    Title(TitleState(previewShow(), season = 1, nextFileId = 102, loading = false))
}

@Preview(showBackground = true, widthDp = 360, heightDp = 640, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun TitleEveryActionPreview() {
    Title(TitleState(previewShow(), season = 1, nextFileId = 102, loading = false), everyAction = true)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun TitleLongTitlePreview() {
    Title(TitleState(previewShow(PREVIEW_LONG_NAME, PREVIEW_LONG_NAME), season = 1, nextFileId = 102, loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun TitleLargeTextPreview() {
    Title(TitleState(previewShow(), season = 1, nextFileId = 102, loading = false))
}

/** Tall enough for what is under the episodes. */
@Preview(showBackground = true, widthDp = 390, heightDp = 1020)
@Composable
internal fun TitleSimilarPreview() {
    val similar = listOf(previewCard(9, PREVIEW_LONG_NAME, 2007)) + previewCards.takeLast(3)
    Title(TitleState(previewShow(), season = 1, nextFileId = 102, loading = false, similar = similar))
}

@Preview(showBackground = true, widthDp = 360, heightDp = 1060, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun TitleSimilarLargeTextPreview() {
    Title(TitleState(previewShow(), season = 1, nextFileId = 102, loading = false, similar = previewCards.takeLast(3)))
}

@Composable
private fun Downloads(titles: List<DownloadedTitle>) {
    ReelCabinTheme {
        DownloadsScreen(
            DownloadsState(titles),
            previewImages(),
            onPlay = { _, _ -> },
            onRetry = {},
            onRemove = {},
            onOpen = {},
        )
    }
}

private fun download(
    fileId: Int,
    title: String,
    episode: String?,
    state: DownloadState,
    doneBytes: Long = SIZE,
): Download =
    Download(
        fileId = fileId,
        titleId = fileId / 100,
        title = title,
        episodeLabel = episode,
        sizeBytes = SIZE,
        doneBytes = doneBytes,
        version = "1",
        state = state,
        reason = DownloadProblem.NoSpace.takeIf { state == DownloadState.Failed },
        account = "Anna",
        fingerprint = "fp",
        fileName = "$title.mkv",
    )

private val wire = DownloadedTitle(
    titleId = 3,
    name = "The Wire",
    year = 2002,
    endYear = 2008,
    poster = null,
    files = listOf(
        download(301, "The Wire", "S01E01", DownloadState.Done),
        download(302, "The Wire", "S01E02", DownloadState.Running, doneBytes = SIZE * 2 / 5),
        download(303, "The Wire", "S01E03", DownloadState.Queued, doneBytes = 0),
    ),
)

private val heat = DownloadedTitle(
    titleId = 1,
    name = "Heat",
    year = 1995,
    endYear = null,
    poster = null,
    files = listOf(download(101, "Heat", null, DownloadState.Failed, doneBytes = SIZE / 4)),
)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun DownloadsEmptyPreview() {
    Downloads(emptyList())
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun DownloadsFullPreview() {
    Downloads(listOf(wire, heat))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun DownloadsLongTitlePreview() {
    val long = heat.copy(
        titleId = 9,
        name = PREVIEW_LONG_NAME,
        files = listOf(download(901, PREVIEW_LONG_NAME, null, DownloadState.Done)),
    )
    Downloads(listOf(long, wire))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun DownloadsLargeTextPreview() {
    Downloads(listOf(wire, heat))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun DownloadsSmallerPreview() {
    val episodes = listOf(
        download(301, "The Wire", "S01E01", DownloadState.Done).copy(quality = "720p"),
        download(302, "The Wire", "S01E02", DownloadState.Running).copy(quality = "720p", copyPercent = 34),
        download(303, "The Wire", "S01E03", DownloadState.Queued, doneBytes = 0).copy(quality = "720p"),
    )
    Downloads(listOf(wire.copy(files = episodes)))
}

@Composable
private fun DownloadQuality() {
    val choices = listOf(
        DownloadChoice(null, null, 8_240_000_000),
        DownloadChoice("1080p", 1080, 3_420_000_000),
        DownloadChoice("720p", 720, 1_710_000_000),
        DownloadChoice("480p", 480, 640_000_000),
    )
    ReelCabinTheme {
        Surface(color = MaterialTheme.colorScheme.surfaceContainer) { DownloadQualityPanel(choices, onPick = {}) }
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 280)
@Composable
internal fun DownloadQualityPreview() {
    DownloadQuality()
}

@Preview(showBackground = true, widthDp = 390, heightDp = 320, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun DownloadQualityLargeTextPreview() {
    DownloadQuality()
}

private const val SIZE = 2_000_000_000L
