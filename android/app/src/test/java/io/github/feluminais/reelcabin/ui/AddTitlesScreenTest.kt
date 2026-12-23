package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.assertHasNoClickAction
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.CollectionsState
import io.github.feluminais.reelcabin.library.GridState
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

/** The page that fills a collection. */
@RunWith(RobolectricTestRunner::class)
class AddTitlesScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val noir = previewCollection(1, "Noir", previewCards.take(1))
    private var toggled = emptyList<String>()
    private var retries = 0

    @Test
    fun ATap_TellsWhichTitle_AndMembersAreTicked() {
        show()

        compose.onNodeWithText("Heat").assertIsOn()
        compose.onNodeWithText("Dune").assertIsOff().performClick()

        assertEquals(listOf("Dune"), toggled)
    }

    @Test
    fun TheField_NarrowsTheList_WhateverTheCase() {
        show()

        compose.onNode(hasSetTextAction()).performTextInput("wIRE")
        compose.onNodeWithText("The Wire").assertExists()
        compose.onNodeWithText("Heat").assertDoesNotExist()

        compose.onNode(hasSetTextAction()).performTextInput("x")
        compose.onNodeWithText(text(R.string.library_no_matches)).assertExists()
    }

    @Test
    fun WithNoConnection_ItSaysWhy_AndTakesNoTaps() {
        show(connected = false)

        compose.onNodeWithText(text(R.string.card_not_connected)).assertExists()
        compose.onNodeWithText("Dune").assertHasNoClickAction()
    }

    @Test
    fun OnlyAListWithoutTheCollection_SaysItIsGone() {
        var collections by mutableStateOf(CollectionsState())
        show(collections = { collections })
        compose.onNodeWithText(text(R.string.collection_gone)).assertDoesNotExist()

        collections = CollectionsState(loading = false, failed = true)
        compose.onNodeWithText(text(R.string.library_load_failed)).assertExists()
        compose.onNodeWithText(text(R.string.library_retry)).performClick()
        assertEquals(1, retries)

        collections = CollectionsState(emptyList(), loading = false)
        compose.onNodeWithText(text(R.string.collection_gone)).assertExists()
    }

    private fun show(connected: Boolean = true, collections: () -> CollectionsState = { CollectionsState(listOf(noir), loading = false) }) {
        compose.setContent {
            ReelCabinTheme {
                AddTitlesScreen(
                    noir.id,
                    collections(),
                    GridState(previewCards, loading = false),
                    previewImages(),
                    onToggle = if (connected) ({ toggled = toggled + it.name }) else null,
                    onRetry = { retries++ },
                    onBack = {},
                )
            }
        }
    }
}
