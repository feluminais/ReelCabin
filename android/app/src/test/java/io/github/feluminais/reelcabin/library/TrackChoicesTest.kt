package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.MediaAudioTrack
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.MediaSubtitleTrack
import io.github.feluminais.reelcabin.player.PlaybackTracks
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

/** What a title's file offers, by the same rules as the desktop (TitleTracksViewModelTests.cs). */
class TrackChoicesTest {
    @Test
    fun AudioLanguages_AreOfferedOnce_WithTheOneThatPlaysMarked() {
        val info = info(audio = listOf(audio("en", "Commentary"), audio("uk", isDefault = true), audio("EN"), audio("ru"), audio(null)))

        assertEquals(
            listOf(TrackChoice("en", "Commentary · 5.1"), TrackChoice("uk", "5.1", isDefault = true)),
            TrackChoices.of(info, PlaybackTracks()).audio,
        )
        assertEquals("en", TrackChoices.of(info, PlaybackTracks("en")).audio?.single { it.isDefault }?.code)
        assertEquals("uk", TrackChoices.of(info, PlaybackTracks("ja")).audio?.single { it.isDefault }?.code)
    }

    @Test
    fun Subtitles_HaveOffFirst_AndTheOneThatPlaysMarked() {
        val info = info(subtitles = listOf(subtitle("en"), subtitle("uk", isDefault = true)))
        fun playing(wanted: String?) = TrackChoices.of(info, PlaybackTracks(subtitles = wanted)).subtitles?.single { it.isDefault }?.code

        assertEquals(listOf("off", "en", "uk"), TrackChoices.of(info, PlaybackTracks()).subtitles?.map { it.code })
        assertEquals("uk", playing(null))
        assertEquals("uk", playing(PlaybackTracks.ON))
        assertEquals("off", playing(PlaybackTracks.OFF))
        assertEquals("en", playing("en"))
    }

    @Test
    fun AFileWithNoSubtitles_OffersOff() {
        assertEquals(listOf(TrackChoice("off", isDefault = true)), TrackChoices.of(info(), PlaybackTracks(subtitles = "on")).subtitles)
    }

    @Test
    fun WithoutWhatIsInTheFile_NothingIsListed() {
        assertNull(TrackChoices.of(null, PlaybackTracks()).audio)
        assertNull(TrackChoices.of(null, PlaybackTracks()).subtitles)
        assertNull(TrackChoices.of(info(probed = false), PlaybackTracks()).subtitles)
    }

    private fun info(
        audio: List<MediaAudioTrack> = emptyList(),
        subtitles: List<MediaSubtitleTrack> = emptyList(),
        probed: Boolean = true,
    ) = MediaInfoReply(
        "Heat.mkv",
        1,
        videoTracks = emptyList(),
        audioTracks = audio,
        subtitleTracks = subtitles,
        probedWithFfprobe = probed,
    )

    private fun audio(language: String?, title: String? = null, isDefault: Boolean = false) =
        MediaAudioTrack(0, language, title, "AC3", 6, isDefault = isDefault, isExternal = false)

    private fun subtitle(language: String, isDefault: Boolean = false) =
        MediaSubtitleTrack(0, language, isDefault = isDefault, isForced = false, isExternal = false)
}
