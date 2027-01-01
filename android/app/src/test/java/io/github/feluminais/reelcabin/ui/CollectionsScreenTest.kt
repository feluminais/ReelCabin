package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.getUnclippedBoundsInRoot
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performCustomAccessibilityActionWithLabel
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.performTouchInput
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.CollectionsViewModel
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.CollectionLook
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** The collections' pages with their dialogs and messages, over a server that answers by route. */
// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class CollectionsScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val test = TestLibrary(TestScope(UnconfinedTestDispatcher()))
    private val store = ViewModelStore()
    private val deleted = mutableListOf<Int>()
    private val noir = previewCollection(1, "Noir", previewCards.take(2))

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun ARenameMadeOnAnOldName_SaysItWasNotSaved_AndShowsTheNewOne() {
        answer(listOf(noir), listOf(noir.copy(name = "Crime", revision = 2)))
        test.routes.on("collections/1") { MockResponse().setResponseCode(409).setBody("""{"code":"CollectionChanged"}""") }
        showOne()

        more(R.string.collection_rename)
        compose.onNode(hasSetTextAction()).performTextReplacement("Thrillers")
        compose.onNodeWithText(text(R.string.settings_rename_save)).performClick()

        compose.waitForText(text(R.string.collection_changed_elsewhere))
        compose.onNodeWithText("Crime").assertExists()
    }

    @Test
    fun Delete_AsksFirst_ThenLeaves() {
        answer(listOf(noir), emptyList())
        test.routes.on("collections/1") { MockResponse().setResponseCode(204) }
        showOne()

        more(R.string.collection_delete)
        compose.onNodeWithText(text(R.string.collection_delete_question, "Noir")).assertExists()
        assertEquals(0, test.routes.count("collections/1"))
        compose.onNodeWithText(text(R.string.collection_delete_confirm)).performClick()

        compose.waitFor { deleted == listOf(1) }
        compose.waitForText(text(R.string.collection_gone))
    }

    @Test
    fun ALongPress_AddsTheTitleToANewCollection() {
        val made = previewCollection(2, "Crime", previewCards.take(1))
        // The list, the answer to making one, and the list again.
        test.routes.replace("collections", { json(listOf(noir)) }, { json(made) }, { json(listOf(noir, made)) })
        showOne()

        compose.onNodeWithText("Heat").performTouchInput { longClick() }
        compose.onNodeWithText(text(R.string.collection_add)).performClick()
        compose.onNodeWithText(text(R.string.collection_new)).performClick()
        compose.onNodeWithText(text(R.string.collection_create)).assertIsNotEnabled()
        compose.onNode(hasSetTextAction()).performTextInput("noir")
        compose.onNodeWithText(text(R.string.collection_name_used)).assertExists()
        compose.onNodeWithText(text(R.string.collection_create)).assertIsNotEnabled()
        compose.onNode(hasSetTextAction()).performTextReplacement("Crime")
        compose.onNodeWithText(text(R.string.collection_create)).performClick()

        compose.waitForText(text(R.string.collection_added, "Crime"))
        val sent = test.routes.requests.single { it.method == "POST" }.body.readUtf8()
        assertTrue("Crime" in sent && "[1]" in sent, sent)
    }

    @Test
    fun ReorderMode_ADrag_PutsTheTitleWhereItIsDropped() {
        answer(listOf(noir))
        test.routes.on("collections/1/order") { json(noir) }
        showOne()

        compose.onNodeWithText(text(R.string.reorder)).performClick()
        val from = compose.onNodeWithText("Heat").getUnclippedBoundsInRoot()
        val to = compose.onNodeWithText("Dune").getUnclippedBoundsInRoot()
        compose.onNodeWithText("Heat").performTouchInput {
            down(center)
            advanceEventTime(viewConfiguration.longPressTimeoutMillis + 100)
            val way = Offset((to.left - from.left).toPx(), (to.top - from.top).toPx())
            repeat(STEPS) { moveBy(way / STEPS.toFloat()) }
            up()
        }

        compose.waitFor { test.routes.count("collections/1/order") == 1 }
        assertEquals("""{"ids":[2,1]}""", test.routes.last("collections/1/order").body.readUtf8())
        // Done leads back to the page with its own actions.
        compose.onNodeWithText(text(R.string.done)).performClick()
        compose.onNodeWithText(text(R.string.add_titles)).assertExists()
    }

    @Test
    @OptIn(ExperimentalTestApi::class) // Custom actions are still marked experimental in the test library.
    fun ReorderMode_WithTalkBack_MovesATitleByItsActions() {
        answer(listOf(noir))
        test.routes.on("collections/1/order") { json(noir) }
        showOne()

        compose.onNodeWithText(text(R.string.reorder)).performClick()
        val later = text(R.string.reorder_later)
        compose.onNodeWithText("Heat").performCustomAccessibilityActionWithLabel(later)

        compose.waitFor { test.routes.count("collections/1/order") == 1 }
        assertEquals("""{"ids":[2,1]}""", test.routes.last("collections/1/order").body.readUtf8())
    }

    @Test
    fun ByName_ThereIsNothingToReorder() {
        answer(listOf(noir))
        showOne()

        compose.onNodeWithContentDescription(text(R.string.sort)).performClick()
        compose.onNodeWithText(text(R.string.sort_name)).performClick()

        compose.onNodeWithText(text(R.string.reorder)).assertDoesNotExist()
    }

    @Test
    fun FolderColor_IsPicked_AndSaved() {
        val red = noir.copy(look = CollectionLook("#C9483F"))
        answer(listOf(noir), listOf(red))
        test.routes.on("collections/1/look") { json(red) }
        showOne()

        more(R.string.folder_color)
        compose.onNodeWithText(text(R.string.folder_default)).assertIsNotEnabled()
        compose.onNodeWithContentDescription(text(R.string.folder_red)).performClick()
        compose.onNodeWithContentDescription(text(R.string.folder_red)).assertIsSelected()
        compose.onNodeWithText(text(R.string.settings_rename_save)).performClick()

        compose.waitFor { test.routes.count("collections/1/look") == 1 }
        assertEquals("""{"color":"#C9483F"}""", test.routes.last("collections/1/look").body.readUtf8())
    }

    @Test
    fun FolderColor_TakesACodeOfOnesOwn() {
        answer(listOf(noir))
        test.routes.on("collections/1/look") { json(noir) }
        showOne()

        more(R.string.folder_color)
        compose.onNodeWithContentDescription(text(R.string.folder_custom)).performScrollTo().performClick()
        compose.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("12ab")
        compose.onNode(hasSetTextAction()).performTextReplacement("12ab34")
        compose.onNodeWithText(text(R.string.settings_rename_save)).performClick()

        compose.waitFor { test.routes.count("collections/1/look") == 1 }
        assertEquals("""{"color":"#12AB34"}""", test.routes.last("collections/1/look").body.readUtf8())
    }

    @Test
    fun WithNoConnection_TheTitlesShow_AndEveryEditIsOff_AndSaysWhy() {
        answer(listOf(noir))
        showOne(connected = false)

        compose.onNodeWithText("Heat").performTouchInput { longClick() }
        compose.onNodeWithText(text(R.string.collection_remove)).assertIsNotEnabled()
        compose.onAllNodesWithText(text(R.string.card_not_connected), substring = true).onFirst().assertExists()
        compose.onNodeWithText("Dune").assertExists()
    }

    private fun answer(vararg lists: List<CollectionView>) {
        test.routes.replace("collections", *lists.map { list -> { json(list) } }.toTypedArray())
    }

    private fun more(entry: Int) {
        compose.onNodeWithContentDescription(text(R.string.title_more)).performClick()
        compose.onNodeWithText(text(entry)).performClick()
    }

    private fun showOne(connected: Boolean = true) {
        val collections = store.make { CollectionsViewModel(test.library) }
        compose.setContent {
            ReelCabinTheme {
                val snackbars = remember { SnackbarHostState() }
                val state by collections.state.collectAsStateWithLifecycle()
                val actions = rememberCollectionActions(collections, previewImages(), snackbars, connected, onDelete = { deleted += it })
                Scaffold(snackbarHost = { SnackbarHost(snackbars) }) { padding ->
                    Box(Modifier.padding(padding)) {
                        CollectionScreen(
                            1,
                            state,
                            previewImages(),
                            actions.edits,
                            onOpen = {},
                            onAddTitles = {},
                            onRetry = {},
                            onBack = {},
                            menu = CardMenu(
                                connected,
                                onResetProgress = {},
                                onRemoveFromContinue = {},
                                onRemoveFromRecent = {},
                                onAddToCollection = actions.onAdd,
                            ),
                        )
                    }
                }
            }
        }
        compose.waitForText("Heat")
    }

    private companion object {
        const val STEPS = 10
    }
}
