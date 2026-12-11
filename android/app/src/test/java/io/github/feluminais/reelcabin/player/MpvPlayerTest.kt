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
}
