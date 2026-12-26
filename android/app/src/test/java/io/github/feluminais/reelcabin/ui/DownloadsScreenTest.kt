package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.downloads.DownloadChoice
import io.github.feluminais.reelcabin.downloads.DownloadProblem
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.DownloadsViewModel
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.downloads.source
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.ui.downloads.DownloadQualityPanel
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class DownloadsScreenTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val folder = TemporaryFolder()

    private val scope = TestScope(UnconfinedTestDispatcher())
    private val test = TestLibrary(scope)
    private val store = ViewModelStore()
    private val played = mutableListOf<Pair<Int, Int>>()
    private val opened = mutableListOf<Int>()

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun NothingDownloaded_SaysSo() {
        show(FakeDownloadDb())

        compose.waitForText(text(R.string.library_no_downloads))
    }

    @Test
    fun EachTitle_ListsItsFiles_AndWhereEachStands() {
        show(
            FakeDownloadDb(
                download(fileId = 7, episodeLabel = "S01E02", doneBytes = 1000, state = DownloadState.Done),
                download(
                    fileId = 8,
                    episodeLabel = "S01E03",
                    doneBytes = 500,
                    state = DownloadState.Running,
                    queuedAt = 1,
                ),
                download(
                    fileId = 20,
                    titleId = 9,
                    title = "Heat",
                    episodeLabel = null,
                    state = DownloadState.Failed,
                    queuedAt = 2,
                ),
            ),
        )

        compose.waitForText("The Wire")
        compose.onNodeWithText("Heat").assertExists()
        compose.onNodeWithText("S01E02").assertExists()
        compose.onNodeWithText(text(R.string.downloads_done)).assertExists()
        compose.onNodeWithText(text(R.string.downloads_running, 50)).assertExists()
        compose.onNodeWithText(text(R.string.downloads_failed)).assertExists()
        compose.onNodeWithText(text(R.string.library_no_downloads)).assertDoesNotExist()
    }

    @Test
    fun ASmallerCopy_SaysThePcPreparesIt_AndItsQualityOnceItIsHere() {
        show(
            FakeDownloadDb(
                download(fileId = 7, state = DownloadState.Running, quality = "720p", copyPercent = 34),
                download(fileId = 8, state = DownloadState.Done, doneBytes = 1000, quality = "480p", queuedAt = 1),
            ),
        )

        compose.waitForText(text(R.string.downloads_preparing, 34))
        compose.onNodeWithText(text(R.string.downloads_done_quality, "480p")).assertExists()
    }

    @Test
    fun DownloadQuality_ListsEachWithItsSize_AndATapPicksIt() {
        val original = DownloadChoice(null, null, 8_200_000_000)
        val smaller = DownloadChoice("720p", 720, 1_700_000_000)
        val picked = mutableListOf<DownloadChoice>()
        compose.setContent { ReelCabinTheme { DownloadQualityPanel(listOf(original, smaller), onPick = { picked += it }) } }

        compose.onNodeWithText("8.2 GB").assertExists()
        compose.onNodeWithText(text(R.string.downloads_about_size, "1.7 GB")).assertExists()
        compose.onNodeWithText("720p").performClick()

        assertEquals(listOf(smaller), picked)
    }

    @Test
    fun ADownloadedFile_Plays_AndItsTitleOpens() {
        show(FakeDownloadDb(download(fileId = 7, doneBytes = 1000, state = DownloadState.Done)))
        compose.waitForText("The Wire")

        compose.onNodeWithContentDescription(text(R.string.title_play)).performClick()
        compose.onNodeWithText("The Wire").performClick()

        assertEquals(listOf(TITLE_ID to 7), played)
        assertEquals(listOf(TITLE_ID), opened)
    }

    @Test
    fun Stop_StopsTheRunningFile_WhichThenOffersRetry() {
        val db = FakeDownloadDb(download(fileId = 8, doneBytes = 500, state = DownloadState.Running))
        show(db)
        compose.waitForText(text(R.string.downloads_running, 50))

        compose.onNodeWithContentDescription(text(R.string.downloads_stop)).performClick()

        compose.waitForText(text(R.string.downloads_stopped))
        assertEquals(DownloadProblem.Stopped, db.now.single().reason)
        compose.onNodeWithContentDescription(text(R.string.library_retry)).assertExists()
    }

    @Test
    fun Retry_QueuesAFailedFileAgain() {
        val db = FakeDownloadDb(download(fileId = 8, state = DownloadState.Failed))
        show(db)
        compose.waitForText(text(R.string.downloads_failed))

        compose.onNodeWithContentDescription(text(R.string.library_retry)).performClick()

        compose.waitForText(text(R.string.downloads_queued))
        assertEquals(DownloadState.Queued, db.now.single().state)
    }

    @Test
    fun Delete_TakesTheLastFileAway() {
        val db = FakeDownloadDb(download(fileId = 7, doneBytes = 1000, state = DownloadState.Done))
        show(db)
        compose.waitForText("The Wire")

        compose.onNodeWithContentDescription(text(R.string.downloads_delete)).performClick()

        compose.waitForText(text(R.string.library_no_downloads))
        assertEquals(emptyList<Download>(), db.now)
    }

    private fun show(db: FakeDownloadDb) {
        val repository = DownloadsRepository(
            db,
            folder.root.resolve("downloads"),
            freeBytes = { FREE },
            start = {},
            scope = scope.backgroundScope,
        )
        val downloads = store.make { DownloadsViewModel(repository, source(test.api), notifications = { false }) }
        compose.setContent {
            val state by downloads.state.collectAsStateWithLifecycle()
            ReelCabinTheme {
                DownloadsScreen(
                    state,
                    previewImages(),
                    onPlay = { title, file -> played += title to file },
                    onRetry = downloads::onRetry,
                    onRemove = downloads::onRemove,
                    onStop = downloads::onStop,
                    onOpen = { opened += it },
                )
            }
        }
    }

    private companion object {
        const val TITLE_ID = 3
        const val FREE = 1L shl 40
    }
}
