package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.Fixtures
import io.github.feluminais.reelcabin.ui.player.EARLY_NEXT_WINDOW_S
import io.github.feluminais.reelcabin.ui.player.SPEEDS
import io.github.feluminais.reelcabin.ui.player.chapterIndexAt
import io.github.feluminais.reelcabin.ui.player.nextChapterTimeS
import io.github.feluminais.reelcabin.ui.player.previousChapterTimeS
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.boolean
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.double
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.int
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

/**
 * The phone's player against tests/fixtures/player, which the desktop's PlayerSpecTests.cs checks its built-in player
 * against, so the two don't drift apart.
 */
class PlayerSpecTest {
    private val spec = Fixtures.json("player/player-spec.json")
    private val lists = Fixtures.json("player/mpv-parse-fixtures.json")

    @Test
    fun Mpv_IsSetUpTheSame() {
        val set = MPV_OPTIONS.toMap()
        spec.of("options").jsonObject.forEach { (name, value) -> assertEquals(value.jsonPrimitive.content, set[name], name) }
        val followed = MPV_OBSERVED.map { it.first }
        spec.list("observed").forEach { assertTrue(it.jsonPrimitive.content in followed, "$it isn't followed") }
    }

    // They change every second all film long. The desktop follows them, and the phone asks while a sheet shows them.
    @Test
    fun TheConnection_IsNeverFollowed() {
        val followed = MPV_OBSERVED.map { it.first }
        listOf("cache-speed", "demuxer-cache-duration").forEach { assertFalse(it in followed, "$it is followed") }
    }

    @Test
    fun Tracks_ArePreferredTheSame() = spec.list("trackOptions").forEach { wish ->
        val tracks = PlaybackTracks(wish.text("audioLanguage"), wish.text("subtitles"))
        assertEquals(wish.of("options").jsonObject.mapValues { it.value.jsonPrimitive.content }, tracks.mpvOptions())
    }

    @Test
    fun Values_HaveTheSameTextAndRange() {
        spec.list("seconds").forEach { assertEquals(it.text("text"), seconds(it.number("value"))) }
        assertEquals(spec.of("subtitleScale").number("min"), MIN_SUB_SCALE)
        assertEquals(spec.of("subtitleScale").number("max"), MAX_SUB_SCALE)
        assertEquals(spec.of("maxSubtitlePosition").jsonPrimitive.int, MAX_SUB_POS)
        assertEquals(spec.of("volume").of("normal").jsonPrimitive.int, NORMAL_VOLUME)
        assertEquals(spec.of("volume").of("max").jsonPrimitive.int, MAX_VOLUME)
        assertEquals(spec.list("speeds").map { it.jsonPrimitive.double }, SPEEDS)
        assertEquals(spec.number("nextEpisodeWindowS"), EARLY_NEXT_WINDOW_S)
    }

    @Test
    fun Chapters_AreSteppedThroughTheSame() {
        val chapters = spec.list("chapterStartsS").map { Chapter(timeS = it.jsonPrimitive.double) }
        spec.list("chapterMoves").forEach { move ->
            val at = move.number("positionS")
            assertEquals(move.of("index").jsonPrimitive.int, chapterIndexAt(chapters, at), "index at $at")
            assertEquals(move.of("previousS").jsonPrimitive.doubleOrNull, previousChapterTimeS(chapters, at), "previous at $at")
            assertEquals(move.of("nextS").jsonPrimitive.doubleOrNull, nextChapterTimeS(chapters, at), "next at $at")
        }
    }

    @Test
    fun Film_CountsAsWatchedAtTheSamePlace() {
        spec.list("watched").forEach {
            val counts = WatchRules.isWatched(it.number("positionS"), it.number("durationS"))
            assertEquals(it.of("watched").jsonPrimitive.boolean, counts, "$it")
        }
        spec.list("endedCountsAsWatched").forEach {
            val counts = WatchRules.endedCountsAsWatched(it.of("positionS").jsonPrimitive.doubleOrNull, it.number("durationS"))
            assertEquals(it.of("watched").jsonPrimitive.boolean, counts, "$it")
        }
    }

    @Test
    fun TrackLists_AreReadTheSame() = lists.list("trackLists").forEach { list ->
        val expected = list.list("tracks").map {
            Track(
                id = it.of("id").jsonPrimitive.int,
                kind = TrackKind.valueOf(checkNotNull(it.text("kind"))),
                language = it.text("language"),
                title = it.text("title"),
                codec = it.text("codec"),
                selected = it.of("selected").jsonPrimitive.boolean,
            )
        }
        val tracks = tracksOf(list.text("text"))
        assertEquals(expected, tracks, list.text("name"))
        val picked = (list.of("picked") as? JsonObject)?.let {
            PickedTracks(it.of("audio").jsonPrimitive.intOrNull, it.of("subtitle").jsonPrimitive.intOrNull)
        }
        assertEquals(picked, pickedTracks(tracks), list.text("name"))
    }

    @Test
    fun ChapterLists_AreReadTheSame() = lists.list("chapterLists").forEach { list ->
        val expected = list.list("chapters").map { Chapter(it.text("title"), it.number("timeS")) }
        assertEquals(expected, chaptersOf(list.text("text")), list.text("name"))
    }

    private fun JsonElement.of(name: String): JsonElement = jsonObject.getValue(name)

    private fun JsonElement.list(name: String): List<JsonElement> = of(name).jsonArray

    private fun JsonElement.text(name: String): String? = of(name).jsonPrimitive.contentOrNull

    private fun JsonElement.number(name: String): Double = of(name).jsonPrimitive.double
}
