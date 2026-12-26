package io.github.feluminais.reelcabin.player

import org.junit.Test
import kotlin.test.assertEquals

/** What MpvPlayer reads from mpv and tells it, apart from mpv itself. */
class MpvPlayerTest {
    @Test
    fun PickedTracks_AreTheSelectedOnes() {
        val tracks = listOf(
            Track(1, TrackKind.Video, selected = true),
            Track(1, TrackKind.Audio),
            Track(2, TrackKind.Audio, selected = true),
            Track(1, TrackKind.Subtitle),
        )

        assertEquals(PickedTracks(audio = 2, subtitle = null), pickedTracks(tracks))
        assertEquals(3, pickedTracks(tracks + Track(3, TrackKind.Subtitle, selected = true))?.subtitle)
        assertEquals(null, pickedTracks(emptyList()))
    }

    // mpv's track-list as one JSON value: a track without a language or a title simply leaves the key out.
    @Test
    fun TrackList_IsReadFromOneValue() {
        val trackList = """
            [
              {"id":1,"type":"video","src-id":0,"albumart":false,"default":true,"external":false,"selected":true,
               "codec":"h264","demux-w":1280,"demux-h":720},
              {"id":1,"type":"audio","lang":"eng","title":"Stereo","selected":true,"codec":"aac","demux-channel-count":2},
              {"id":2,"type":"audio","selected":false,"codec":"ac3"},
              {"id":1,"type":"sub","lang":"ukr","selected":false,"codec":"subrip","external":true,
               "external-filename":"http://127.0.0.1:1/0/Heat.uk.srt"}
            ]
        """.trimIndent()

        assertEquals(
            listOf(
                Track(1, TrackKind.Video, codec = "h264", selected = true),
                Track(1, TrackKind.Audio, language = "eng", title = "Stereo", codec = "aac", selected = true),
                Track(2, TrackKind.Audio, codec = "ac3"),
                Track(1, TrackKind.Subtitle, language = "ukr", codec = "subrip"),
            ),
            tracksOf(trackList),
        )
    }

    // At a lower quality the film's own subtitles come as files, which mpv would name after their addresses.
    @Test
    fun TrackList_AFilmsOwnSubtitle_KeepsItsTitle() {
        val trackList = """
            [
              {"id":1,"type":"sub","lang":"eng","title":"Signs","external":true,"external-filename":"http://127.0.0.1:1/a/0.ass"},
              {"id":2,"type":"sub","lang":"ukr","title":"1.srt","external":true,"external-filename":"http://127.0.0.1:1/a/1.srt"},
              {"id":3,"type":"sub","title":"Heat.en.srt","external":true,"external-filename":"http://127.0.0.1:1/0/Heat.en.srt"}
            ]
        """.trimIndent()
        val inside = listOf(
            InsideSubtitle("http://127.0.0.1:1/a/0.ass", "eng", "Signs"),
            InsideSubtitle("http://127.0.0.1:1/a/1.srt", "ukr"),
        )

        assertEquals(listOf("Signs", null, "Heat.en.srt"), tracksOf(trackList, inside).map(Track::title))
    }

    // Only the playlist the proxy has checked may name other addresses.
    @Test
    fun Load_OnlyAPlaylistMayOpenOtherAddresses() {
        assertEquals(listOf("loadfile", FILM), loadCommand(FILM, null).toList())
        assertEquals(listOf("loadfile", PLAYLIST, "replace", "-1", "access-references=yes"), loadCommand(PLAYLIST, null).toList())
        assertEquals("no", MPV_OPTIONS.toMap()["access-references"])
    }

    @Test
    fun Load_TurnsThePickedTracksOnFromTheStart() {
        assertEquals("aid=2,sid=no", loadCommand(FILM, PickedTracks(audio = 2, subtitle = null)).last())
        assertEquals("access-references=yes,aid=auto,sid=3", loadCommand(PLAYLIST, PickedTracks(audio = null, subtitle = 3)).last())
    }

    // Found on the emulator: a subtitle picked on pause stayed invisible until the film moved.
    @Test
    fun SubtitlePickedOnPause_IsDrawnByGoingToTheSamePlace() {
        assertEquals(listOf("seek", "12.500", "absolute+exact"), redrawOnPause(paused = true, ended = false, positionS = 12.5)?.toList())
        assertEquals(null, redrawOnPause(paused = false, ended = false, positionS = 12.5))
        assertEquals(null, redrawOnPause(paused = true, ended = true, positionS = 12.5))
        assertEquals(null, redrawOnPause(paused = true, ended = false, positionS = null))
    }

    // What mpv would pick from inside the file, when the film starts at a quality that has none inside.
    @Test
    fun SubtitleAmong_IsWhatTheLanguagesAskFor() {
        val inside = listOf(
            InsideSubtitle("0", "eng"),
            InsideSubtitle("1", "fre"),
            InsideSubtitle("2", "ukr"),
            InsideSubtitle("3", "eng", "Signs", isDefault = true),
        )
        fun among(subtitles: String?, tracks: List<InsideSubtitle> = inside) = PlaybackTracks(subtitles = subtitles).subtitleAmong(tracks)

        assertEquals(3, among("uk"))
        assertEquals(2, among("fr"))
        assertEquals(4, among("de"))
        assertEquals(1, among("de", inside.take(3)))
        assertEquals(4, among(PlaybackTracks.ON))
        assertEquals(1, among(PlaybackTracks.ON, inside.take(3)))
        assertEquals(null, among(PlaybackTracks.OFF))
        assertEquals(4, among(null))
        assertEquals(null, among(null, inside.take(3)))
        assertEquals(null, among(PlaybackTracks.ON, emptyList()))
    }

    @Test
    fun TrackList_NothingOrUnreadable_IsNoTracks() {
        assertEquals(emptyList(), tracksOf(null))
        assertEquals(emptyList(), tracksOf("[]"))
        assertEquals(emptyList(), tracksOf("not json"))
        assertEquals(emptyList(), tracksOf("""[{"id":3,"type":"data"}]"""))
    }

    // mkvmerge names unnamed chapters by their start time. Those read as no title, real names stay.
    @Test
    fun ChapterList_TimeOnlyTitles_AreNoTitle() {
        val chapterList = """
            [
              {"title":"00:07:12.015","time":432.015},
              {"title":"00:00:00.000","time":0.0},
              {"title":"Opening","time":95.5},
              {"title":"  ","time":600.0},
              {"title":"1:02:03","time":3723.0},
              {"time":4000.0}
            ]
        """.trimIndent()

        assertEquals(
            listOf(
                Chapter(null, 0.0),
                Chapter("Opening", 95.5),
                Chapter(null, 432.015),
                Chapter(null, 600.0),
                Chapter(null, 3723.0),
                Chapter(null, 4000.0),
            ),
            chaptersOf(chapterList),
        )
    }

    // With a MediaCodec decoder running, switching vo to null while mpv still holds the surface leaves the main thread
    // waiting on mpv for good: the surface goes first, and vo changes only once the surface is set either way.
    @Test
    fun Surface_IsTakenBackBeforeTheOutputIsSwitchedOff() {
        val mpv = RecordedSurfaceCalls(vid = "1")

        val video = mpv.takeBack()

        // The video track is read while it still holds: once the output is gone, mpv drops it and vid reads "no".
        assertEquals(listOf("vid?", "force-window=no", "detachSurface", "vo=null"), mpv.calls)
        assertEquals("1", video)
    }

    @Test
    fun Surface_IsHandedOverBeforeTheOutputIsSwitchedOn_ThenTheVideoTrackComesBack() {
        val mpv = RecordedSurfaceCalls()

        mpv.handOver("surface", video = "2")

        assertEquals(listOf("attachSurface(surface)", "force-window=yes", "vo=gpu", "vid=2"), mpv.calls)
    }

    // An audio-only file, or a surface taken back before anything played, has no video track to bring back.
    @Test
    fun NoVideoTrack_NoneIsSelectedOnTheWayBack() {
        val mpv = RecordedSurfaceCalls(vid = "no")

        val video = mpv.takeBack()
        mpv.handOver("surface", video)

        assertEquals(null, video)
        assertEquals(
            listOf("vid?", "force-window=no", "detachSurface", "vo=null", "attachSurface(surface)", "force-window=yes", "vo=gpu"),
            mpv.calls,
        )
    }

    private class RecordedSurfaceCalls(private val vid: String? = null) : SurfaceCalls<String> {
        val calls = mutableListOf<String>()

        override fun getPropertyString(name: String): String? {
            calls += "$name?"
            return if (name == "vid") vid else null
        }

        override fun attachSurface(surface: String) {
            calls += "attachSurface($surface)"
        }

        override fun detachSurface() {
            calls += "detachSurface"
        }

        override fun setOptionString(name: String, value: String) {
            calls += "$name=$value"
        }

        override fun setPropertyString(name: String, value: String) {
            calls += "$name=$value"
        }
    }

    // Margins are in mpv's scaled pixels, 720 to the window's height, so a strip covering a quarter of a 1080 px
    // surface puts the subtitles 180 scaled pixels higher than mpv's own 22.
    @Test
    fun SubtitleMargin_RisesAboveWhatCoversTheBottom() {
        assertEquals(22, subtitleMarginY(coveredPx = 0, heightPx = 1080))
        assertEquals(22 + 180, subtitleMarginY(coveredPx = 270, heightPx = 1080))
        assertEquals(22, subtitleMarginY(coveredPx = 270, heightPx = 0))
        assertEquals(600, subtitleMarginY(coveredPx = 1080, heightPx = 1080))
    }

    private companion object {
        const val FILM = "http://127.0.0.1:1/0/Heat.mkv"
        const val PLAYLIST = "http://127.0.0.1:1/a/index.m3u8"
    }
}
