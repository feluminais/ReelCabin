package io.github.feluminais.reelcabin.ui

import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.semantics.SemanticsProperties.VerticalScrollAxisRange
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.hasAnyDescendant
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasScrollToKeyAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isSelected
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onLast
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.library.FileStatus
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.TitleViewModel
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.NextReply
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import io.github.feluminais.reelcabin.ui.title.FileRow
import io.github.feluminais.reelcabin.ui.title.RowActions
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.test.assertTrue

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class TitleScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val test = TestLibrary(TestScope(UnconfinedTestDispatcher()))
    private val store = ViewModelStore()
    private val played = mutableListOf<Int>()
    private val opened = mutableListOf<Int>()
    private var backs = 0
    private var ratings = 0

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun BeforeTheServerAnswers_ShowsTheSpinner() {
        test.routes.on(TITLE) { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }
        show()

        compose.onNode(spinner).assertExists()
    }

    @Test
    fun TitleThatIsGone_SaysSo_WithoutRetry() {
        test.routes.on(TITLE) { notFound() }
        show()

        compose.waitForText(text(R.string.title_gone))
        compose.onNodeWithText(text(R.string.library_retry)).assertDoesNotExist()
    }

    @Test
    fun FailedRead_OffersRetry_WhichShowsTheTitle() {
        test.routes.on(TITLE) { MockResponse().setResponseCode(SERVER_ERROR) }
            .on(TITLE) { json(twoSeasons()) }
            .on(NEXT) { json(NextReply(21)) }
        show()

        compose.waitForText(text(R.string.library_load_failed))
        compose.onNodeWithText(text(R.string.library_retry)).performClick()

        compose.waitForText("The Wire")
        compose.onNodeWithText(text(R.string.library_load_failed)).assertDoesNotExist()
    }

    @Test
    fun NextEpisode_IsTheSeasonShown_AndThePlayButtonPlaysIt() {
        test.routes.on(TITLE) { json(twoSeasons()) }.on(NEXT) { json(NextReply(21)) }
        show()

        val play = text(R.string.title_play_episode, "S02E01")
        compose.waitForText(play)
        page().performScrollToNode(hasText("Season 2"))
        compose.onNode(hasText("Season 2") and isSelected()).assertExists()
        page().performScrollToNode(hasText("Time After Time"))
        compose.onNodeWithText("The Detail").assertDoesNotExist()

        page().performScrollToNode(hasText(play))
        compose.onNodeWithText(play).performClick()
        assertEquals(listOf(21), played)
    }

    @Test
    fun PickingASeason_ListsItsEpisodes_WhichPlayWhenTapped() {
        test.routes.on(TITLE) { json(twoSeasons()) }.on(NEXT) { json(NextReply(21)) }
        show()
        compose.waitForText(text(R.string.title_play_episode, "S02E01"))
        page().performScrollToNode(hasText("Season 1"))

        compose.onNodeWithText("Season 1").performClick()

        page().performScrollToNode(hasText("The Detail"))
        compose.onNodeWithText("Time After Time").assertDoesNotExist()
        compose.onNodeWithText("The Detail").performClick()
        assertEquals(listOf(12), played)
    }

    // A narrow row cuts the end of the line, and the tile already shows how far the file was watched.
    @Test
    fun AnEpisodeBeingDownloaded_SaysSoBeforeWhereItWasStopped() {
        val actions = RowActions({ _, _ -> }, onPlay = null, onOpenElsewhere = null, onWatchTogether = null, onDownload = {})
        val waiting = download(fileId = 12, state = DownloadState.Queued)
        compose.setContent {
            ReelCabinTheme {
                FileRow(2, "The Detail", FileStatus.StoppedAt("0:10"), 12, false, 0.2f, actions, detail = "45 min", download = waiting)
            }
        }

        val line = listOf(text(R.string.downloads_queued), text(R.string.title_stopped_at, "0:10"), "45 min")
        compose.onNodeWithText(line.joinToString(" · ")).assertExists()
    }

    @Test
    fun MarkWatched_FromTheRowMenu_IsSent() {
        test.routes.on(TITLE) { json(twoSeasons()) }
            .on(NEXT) { json(NextReply(21)) }
            .on("files/21/watched") { MockResponse().setResponseCode(NO_CONTENT) }
        show()
        compose.waitForText(text(R.string.title_play_episode, "S02E01"))
        page().performScrollToNode(hasText("Time After Time"))

        compose.onAllNodes(hasContentDescription(text(R.string.title_more)))[0].performClick()
        compose.onNodeWithText(text(R.string.title_mark_watched)).performClick()

        compose.waitFor { test.routes.count("files/21/watched") == 1 }
        assertEquals("""{"watched":true}""", test.routes.last("files/21/watched").body.readUtf8())
    }

    @Test
    fun ThePagesMenu_IsAboutTheFileThatPlaysNext() {
        test.routes.on(TITLE) { json(twoSeasons()) }.on(NEXT) { json(NextReply(21)) }
        val told = mutableListOf<Int>()
        val picked = mutableListOf<Int>()
        show(files = FileActions({ told += it }, { picked += it }, tracksEdited = true))
        compose.waitForText(text(R.string.title_play_episode, "S02E01"))

        // Drawn over the page, so it comes after the rows.
        compose.onAllNodes(hasContentDescription(text(R.string.title_more))).onLast().performClick()
        compose.onNodeWithText(text(R.string.media_info)).performClick()
        assertEquals(listOf(21), told)

        compose.onAllNodes(hasContentDescription(text(R.string.title_more))).onLast().performClick()
        compose.onNodeWithText(text(R.string.tracks_title_edited)).performClick()
        assertEquals(listOf(21), picked)
    }

    @Test
    fun TheEpisodeRatings_OpenFromTheirHeading() {
        test.routes.on(TITLE) { json(twoSeasons()) }.on(NEXT) { json(NextReply(21)) }
        show()
        compose.waitForText(text(R.string.title_play_episode, "S02E01"))

        page().performScrollToNode(hasText(text(R.string.ratings_title)))
        compose.onNodeWithText(text(R.string.ratings_title)).performClick()

        assertEquals(1, ratings)
    }

    @Test
    fun MoreLikeThis_IsUnderTheEpisodes_AndOpensATitle() {
        test.routes.on(TITLE) { json(twoSeasons()) }.on(NEXT) { json(NextReply(21)) }
            .on("$TITLE/similar") { json(fixtureList("TitleCard")) }
        val title = show()
        compose.waitFor { title.state.value.similar.isNotEmpty() } // they come after the page

        page().performScrollToNode(hasText(text(R.string.title_similar)))
        val episode = compose.onNodeWithText("All Due Respect").fetchSemanticsNode().positionInRoot.y
        assertTrue(compose.onNodeWithText(text(R.string.title_similar)).fetchSemanticsNode().positionInRoot.y > episode)
        page().performScrollToNode(hasAnyDescendant(hasText("Heat")))
        compose.onNodeWithText("Heat").performClick()

        assertEquals(1, opened.size)
    }

    @Test
    fun WithNothingSimilar_ThePageEndsAtTheEpisodes() {
        test.routes.on(TITLE) { json(twoSeasons()) }.on(NEXT) { json(NextReply(21)) }.on("$TITLE/similar") { json("[]") }
        show()
        compose.waitForText(text(R.string.title_play_episode, "S02E01"))

        page().performScrollToNode(hasText("All Due Respect"))
        compose.waitFor { test.routes.count("$TITLE/similar") == 1 }
        compose.onNodeWithText(text(R.string.title_similar)).assertDoesNotExist()
    }

    @Test
    fun Back_LeavesThePage() {
        test.routes.on(TITLE) { notFound() }
        show()

        compose.onNodeWithContentDescription(text(R.string.library_back)).performClick()

        assertEquals(1, backs)
    }

    // The page scrolls down, the season tabs across: only the page has a vertical range.
    private fun page(): SemanticsNodeInteraction =
        compose.onNode(hasScrollToKeyAction() and SemanticsMatcher.keyIsDefined(VerticalScrollAxisRange))

    private fun show(files: FileActions? = null): TitleViewModel {
        val title = store.make { TitleViewModel(test.library, TITLE_ID) }
        compose.setContent {
            val state by title.state.collectAsStateWithLifecycle()
            ReelCabinTheme {
                TitleScreen(
                    state = state,
                    images = previewImages(),
                    snackbars = remember { SnackbarHostState() },
                    onSeasonPick = title::onSeasonPicked,
                    onWatchedChange = title::onWatchedChanged,
                    onRetry = title::onRetry,
                    onBack = { backs++ },
                    onPlay = { played += it },
                    onOpenRatings = { ratings++ },
                    files = files,
                    onOpen = { opened += it },
                )
            }
        }
        return title
    }

    // The desktop's sample show, with an unwatched second season after its one watched episode.
    private fun twoSeasons(): TitleDetailsView {
        val sample = ApiJson.decodeFromString<TitleDetailsView>(fixture("TitleDetailsView"))
        val first = sample.seasons.single()
        val unwatched = first.episodes.single().copy(watched = false, positionS = 0.0)
        val second = first.copy(
            id = first.id + 1,
            number = 2,
            name = "Season 2",
            episodes = listOf(
                unwatched.copy(episodeId = 201, season = 2, number = 1, name = "Time After Time", fileId = 21),
                unwatched.copy(episodeId = 202, season = 2, number = 2, name = "All Due Respect", fileId = 22),
            ),
        )
        return sample.copy(seasons = listOf(first, second))
    }

    private companion object {
        const val TITLE_ID = 7
        const val TITLE = "titles/$TITLE_ID"
        const val NEXT = "titles/$TITLE_ID/next"
        const val SERVER_ERROR = 500
        const val NO_CONTENT = 204
    }
}
