package io.github.feluminais.reelcabin.ui

import androidx.compose.ui.test.assertHasNoClickAction
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import io.github.feluminais.reelcabin.R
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

    private fun show(connected: Boolean = true) {
        compose.setContent {
            ReelCabinTheme {
                AddTitlesScreen(
                    noir,
                    GridState(previewCards, loading = false),
                    previewImages(),
                    connected,
                    onToggle = { toggled = toggled + it.name },
                    onRetry = {},
                    onBack = {},
                )
            }
        }
    }
}
