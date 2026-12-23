package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.player.PlaybackTracks
import kotlinx.coroutines.test.runTest
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotEquals

class TitleTracksTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val file: File by lazy { File(folder.root, "title-tracks.json") }

    @Test
    fun WhatIsPicked_IsThereNextTime_AndFillsUpFromSettings() = runTest {
        assertIs<Outcome.Ok<Unit>>(TitleTracks(file).set(7, PlaybackTracks("ja")))

        val again = TitleTracks(file)
        assertEquals(PlaybackTracks("ja", "off"), again.over(7, PlaybackTracks("en", "off")))
        assertEquals(PlaybackTracks("en", "off"), again.over(8, PlaybackTracks("en", "off")))
    }

    @Test
    fun NothingPicked_LeavesNoEntry() = runTest {
        val tracks = TitleTracks(file)
        tracks.set(7, PlaybackTracks("ja"))
        tracks.set(8, PlaybackTracks(subtitles = "off"))

        tracks.set(7, PlaybackTracks())

        assertEquals(setOf(8), TitleTracks(file).load().keys)
    }

    @Test
    fun ADamagedFile_ReadsAsNothingPicked_AndCanBeWrittenOver() = runTest {
        file.writeText("{")
        val tracks = TitleTracks(file)

        assertEquals(emptyMap(), tracks.load())
        tracks.set(7, PlaybackTracks("ja"))
        assertEquals(PlaybackTracks("ja"), TitleTracks(file).load()[7])
    }

    @Test
    fun ARenamedAccount_KeepsItsPicks_InItsNewFile() = runTest {
        val before = TitleTracks.fileIn(folder.root, "AB", "Anna")
        val after = TitleTracks.fileIn(folder.root, "AB", "Anne")
        val tracks = TitleTracks(before)
        tracks.set(7, PlaybackTracks("ja"))

        tracks.moveTo(after)
        tracks.set(8, PlaybackTracks("en"))

        assertEquals(setOf(7, 8), TitleTracks(after).load().keys)
        assertEquals(false, before.exists())
    }

    @Test
    fun EveryAccountOnEveryServer_HasItsOwnFile() {
        val file = TitleTracks.fileIn(folder.root, "AB", "Anna")

        assertNotEquals(file, TitleTracks.fileIn(folder.root, "AB", "Sam"))
        assertNotEquals(file, TitleTracks.fileIn(folder.root, "CD", "Anna"))
        assertEquals("title-tracks-", file.name.take(13))
    }
}
