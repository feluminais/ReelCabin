package io.github.feluminais.reelcabin.net

import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** What a server may say in a playlist. The cases are those of QualityPlaybackTests.cs, for the joined PC. */
class QualityPlaylistTest {
    @Test
    fun PlaylistOfAServerOfOurs_GoesThrough() {
        assertEquals(PLAYLIST, QualityPlaylist.check(PLAYLIST))
        assertEquals(PLAYLIST, QualityPlaylist.check(PLAYLIST.replace("\n", "\r\n")))
    }

    @Test
    fun PlaylistWithAnythingElse_IsRefused() {
        listOf(
            "http://example.com/0.m4s",
            "//example.com/0.m4s",
            "file:///sdcard/Download/a.mp4",
            """\\host\share\0.m4s""",
            "../0.m4s",
            "/0.m4s",
            "a/0.m4s",
            "0.m4s?x=1",
            "0.m4s ",
            "00.m4s",
            "0.srt",
            "index.m3u8",
            "#EXT-X-MAP:URI=\"http://example.com/init.mp4\"",
            "#EXT-X-MAP:URI=\"init.mp4\",BYTERANGE=\"1@0\"",
            "#EXT-X-KEY:METHOD=AES-128,URI=\"http://example.com/key\"",
            "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",NAME=\"a\",URI=\"http://example.com/a.m3u8\"",
            "#EXT-X-STREAM-INF:BANDWIDTH=1",
            "#EXTINF:4,Heat",
            "#EXTINF:,",
            "#EXTINF:",
            "#EXTINF:4.,",
            "#EXTINF:4.0.0,",
            "#EXT-X-VERSION:",
            "#EXT-X-VERSION:7\",URI=\"x",
            "#EXT-X-VERSION:٧",
            "# a comment",
            "#EXTM3U",
        ).forEach { line -> assertNull(QualityPlaylist.check("#EXTM3U\n$line\n#EXT-X-ENDLIST\n"), line) }
    }

    @Test
    fun WhatIsNoPlaylist_IsRefused() {
        listOf("", "0.m4s\n", "<html>", " #EXTM3U\n", "# mpv EDL v0\nhttp://example.com/a.mkv\n").forEach {
            assertNull(QualityPlaylist.check(it), it)
        }
    }

    @Test
    fun Names_AreTheOnesAPlaybackHas() {
        listOf("0123456789abcdefABCDEF", "a", "a".repeat(64)).forEach { assertTrue(QualityNames.isSession(it), it) }
        listOf("", "a".repeat(65), "a/b", "../me", "a.b", "a b", "é").forEach { assertFalse(QualityNames.isSession(it), it) }
        listOf("0.m4s", "999999.m4s").forEach { assertTrue(QualityNames.isPart(it), it) }
        listOf("1000000.m4s", "-1.m4s", ".m4s", "0.m4s\n", "0.mp4").forEach { assertFalse(QualityNames.isPart(it), it) }
        listOf("0.ass", "12.srt", "3.sup", "4.mks").forEach { assertTrue(QualityNames.isSubtitle(it), it) }
        listOf("0.vtt", "0.idx", "a.srt", "01.srt", "0.srt/..").forEach { assertFalse(QualityNames.isSubtitle(it), it) }
    }

    private companion object {
        val PLAYLIST = """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:4
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-PLAYLIST-TYPE:VOD
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-MAP:URI="init.mp4"
            #EXTINF:4.000,
            0.m4s
            #EXTINF:2.5,
            1.m4s
            #EXT-X-ENDLIST

        """.trimIndent()
    }
}
