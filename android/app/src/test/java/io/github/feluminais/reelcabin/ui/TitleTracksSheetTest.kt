package io.github.feluminais.reelcabin.ui

import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.TitleTracksState
import io.github.feluminais.reelcabin.library.TrackChoices
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

@RunWith(RobolectricTestRunner::class)
class TitleTracksSheetTest {
    @get:Rule
    val compose = createComposeRule()

    private val audio = mutableListOf<String?>()
    private val subtitles = mutableListOf<String?>()
    private var resets = 0

    @Test
    fun ALanguageOfTheFile_CanBePicked_AndTheDefaultIsKeptAsNone() {
        show(TitleTracksState(choices = TrackChoices.of(previewMediaInfo, PlaybackTracks())))

        compose.onNodeWithText(text(R.string.player_audio)).performClick()
        pick("Ukrainian")
        assertEquals(listOf<String?>("uk"), audio)

        compose.onNodeWithText(text(R.string.player_audio)).performClick()
        pick("English")
        assertEquals(listOf("uk", null), audio)
    }

    @Test
    fun WhatWasPicked_Shows_AndCanBeReset() {
        show(TitleTracksState(PlaybackTracks(subtitles = "uk"), choices = TrackChoices.of(previewMediaInfo, PlaybackTracks())))

        compose.onNodeWithText("Ukrainian").assertExists()
        compose.onNodeWithText(text(R.string.tracks_reset)).performClick()
        assertEquals(1, resets)
    }

    @Test
    fun TracksThatCouldNotBeRead_OfferEveryLanguage_WithTheOneInSettingsAsDefault() {
        show(TitleTracksState(defaults = PlaybackTracks("en"), choices = TrackChoices(null, null)))

        compose.onNodeWithText(text(R.string.tracks_unread)).assertExists()
        compose.onNodeWithText(text(R.string.tracks_reset)).assertDoesNotExist()
        compose.onNodeWithText("English").assertExists()
        compose.onNodeWithText(text(R.string.player_subtitles)).performClick()
        pick(text(R.string.player_subtitles_off))
        assertEquals(listOf<String?>(PlaybackTracks.OFF), subtitles)
    }

    private fun pick(label: String) {
        compose.onNode(hasText(label) and hasAnyAncestor(isDialog())).performClick()
    }

    private fun show(state: TitleTracksState) {
        compose.setContent {
            ReelCabinTheme {
                TitleTracksPanel("Heat", state, TitleTrackActions({ audio += it }, { subtitles += it }, { resets++ }))
            }
        }
    }
}
