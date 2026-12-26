package io.github.feluminais.reelcabin.player

import android.content.Context
import android.view.Surface
import dev.jdtech.mpv.MPVLib
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.util.Locale

/** Where a player draws its picture. The screen hands over its surface as it comes and goes. */
public interface VideoOutput {
    public fun attach(surface: Surface)

    public fun resize(width: Int, height: Int)

    public fun detach()

    /** The bottom [heightPx] of the surface is under the controls, 0 when nothing covers it: subtitles go above it. */
    public fun coverBottom(heightPx: Int)
}

/**
 * [Player] over libmpv, which brings FFmpeg and libass: DTS, TrueHD and styled subtitles play with no help from the
 * phone's own decoders. Commands come from the main thread; mpv tells what happens on its own thread, which lands in
 * [state]. Files come from the loopback proxy only.
 *
 * Hardware decoding is auto-safe: mpv picks a MediaCodec decoder it trusts and falls back to software on its own.
 */
public class MpvPlayer(context: Context) : Player, VideoOutput {
    private val gate = Any()
    private val _state = MutableStateFlow(PlayerState())
    override val state: StateFlow<PlayerState> = _state.asStateFlow()

    // Added once the file has loaded: mpv adds a subtitle to the file it is playing.
    @Volatile
    private var subtitles: List<String> = emptyList()

    @Volatile
    private var loaded = false

    // The file open now, and the tracks to pick again once it has loaded: null lets mpv pick.
    private var url: String? = null

    @Volatile
    private var picked: PickedTracks? = null

    // Whether mpv holds a surface, and the video track playing when it last gave one back. Main thread only, as are
    // attach, detach and close.
    private var attached = false
    private var video: String? = null

    // The surface's height and how much of its bottom the controls cover, for where subtitles go.
    private var heightPx = 0
    private var coveredPx = 0

    private val events = object : MPVLib.EventObserver {
        override fun eventProperty(property: String) {
            if (property in TRACK_PROPERTIES) readTracks()
            if (property == CHAPTER_LIST) readChapters()
        }

        override fun eventProperty(property: String, value: Long) = Unit

        override fun eventProperty(property: String, value: Double) {
            when (property) {
                TIME_POS -> _state.update { it.copy(positionS = value) }
                DURATION -> _state.update { it.copy(durationS = value) }
            }
        }

        override fun eventProperty(property: String, value: Boolean) {
            when (property) {
                PAUSE -> _state.update { it.copy(playing = !value) }
                PAUSED_FOR_CACHE -> _state.update { it.copy(buffering = value) }
                EOF_REACHED -> _state.update { it.copy(ended = value) }
            }
        }

        override fun eventProperty(property: String, value: String) = Unit

        override fun event(eventId: Int) {
            when (eventId) {
                MPVLib.MpvEvent.MPV_EVENT_START_FILE -> loaded = false
                MPVLib.MpvEvent.MPV_EVENT_FILE_LOADED -> {
                    loaded = true
                    addSubtitles()
                    pickTracks()
                }
                // A file that ends before it loaded never played.
                MPVLib.MpvEvent.MPV_EVENT_END_FILE -> if (!loaded) _state.update { it.copy(failed = true) }
            }
        }
    }

    // Null once closed, or when libmpv couldn't start on this phone.
    private var mpv: MPVLib? = MPVLib.create(context.applicationContext)?.also(::setUp)

    override fun open(url: String, startS: Double, paused: Boolean, subtitleUrls: List<String>, tracks: PlaybackTracks) {
        val lib = mpv
        if (lib == null) {
            _state.update { it.copy(failed = true) }
            return
        }
        this.url = url
        subtitles = subtitleUrls
        picked = null
        tracks.mpvOptions().forEach { (name, value) -> lib.setOptionString(name, value) }
        load(lib, url, startS, paused)
    }

    override fun reopen(startS: Double, paused: Boolean) {
        val lib = mpv ?: return
        val file = url ?: return
        // A second loss can come before the file has loaded again: the tracks are then still those of the first.
        pickedTracks(_state.value.tracks)?.let { picked = it }
        // mpv says neither of these again for the new load.
        _state.update { it.copy(ended = false, failed = false) }
        load(lib, file, startS, paused)
    }

    private fun load(lib: MPVLib, url: String, startS: Double, paused: Boolean) {
        lib.setOptionString("start", seconds(startS))
        lib.setPropertyBoolean(PAUSE, paused)
        lib.command(arrayOf("loadfile", url))
    }

    override fun play() {
        mpv?.setPropertyBoolean(PAUSE, false)
    }

    override fun pause() {
        mpv?.setPropertyBoolean(PAUSE, true)
    }

    override fun seek(positionS: Double) {
        mpv?.command(arrayOf("seek", seconds(positionS), "absolute"))
    }

    override fun selectAudio(id: Int) {
        mpv?.setPropertyInt("aid", id)
    }

    override fun selectSubtitle(id: Int?) {
        if (id == null) mpv?.setPropertyString("sid", "no") else mpv?.setPropertyInt("sid", id)
    }

    override fun setSpeed(speed: Double) {
        mpv?.setPropertyString("speed", speed.toString())
    }

    override fun setFit(fit: VideoFit) {
        val lib = mpv ?: return
        lib.setPropertyString("keepaspect", if (fit == VideoFit.Stretch) "no" else "yes")
        lib.setPropertyString("panscan", if (fit == VideoFit.Crop) "1.0" else "0.0")
    }

    override fun setAudioDelay(seconds: Double) {
        mpv?.setPropertyString("audio-delay", String.format(Locale.ROOT, "%.2f", seconds))
    }

    override fun setSubtitleDelay(seconds: Double) {
        mpv?.setPropertyString("sub-delay", String.format(Locale.ROOT, "%.2f", seconds))
    }

    override fun setSubtitleScale(scale: Double) {
        mpv?.setPropertyString("sub-scale", String.format(Locale.ROOT, "%.2f", scale.coerceIn(MIN_SUB_SCALE, MAX_SUB_SCALE)))
    }

    override fun setSubtitlePos(pos: Int) {
        mpv?.setPropertyInt("sub-pos", pos.coerceIn(0, MAX_SUB_POS))
    }

    override fun setVolumeBoost(percent: Int) {
        mpv?.setPropertyInt("volume", percent.coerceIn(NORMAL_VOLUME, MAX_VOLUME))
    }

    // Under the gate, as every read off the main thread is.
    override suspend fun readConnectionStats(): ConnectionStats? = withContext(Dispatchers.IO) {
        synchronized(gate) {
            mpv?.let { lib ->
                ConnectionStats(
                    bytesPerS = (lib.getPropertyDouble("cache-speed") ?: 0.0).toLong().coerceAtLeast(0L),
                    bufferedS = (lib.getPropertyDouble("demuxer-cache-duration") ?: 0.0).coerceAtLeast(0.0),
                )
            }
        }
    }

    // A surface still held is taken back first, in the order that can't hang, so destroy has no decoder on it to wait for.
    override fun close() {
        val lib = synchronized(gate) { mpv.also { mpv = null } } ?: return
        if (attached) SurfaceOf(lib).takeBack()
        attached = false
        lib.removeObserver(events)
        lib.destroy()
    }

    override fun attach(surface: Surface) {
        val lib = mpv ?: return
        SurfaceOf(lib).handOver(surface, video)
        attached = true
    }

    override fun resize(width: Int, height: Int) {
        mpv?.setPropertyString("android-surface-size", "${width}x$height")
        heightPx = height
        placeSubtitles()
    }

    override fun coverBottom(heightPx: Int) {
        coveredPx = heightPx
        placeSubtitles()
    }

    // mpv keeps the file open with no surface, so the picture comes back where it was when the screen returns.
    override fun detach() {
        val lib = mpv ?: return
        if (!attached) return
        video = SurfaceOf(lib).takeBack()
        attached = false
    }

    private class SurfaceOf(private val lib: MPVLib) : SurfaceCalls<Surface> {
        override fun attachSurface(surface: Surface) = lib.attachSurface(surface)

        override fun detachSurface() = lib.detachSurface()

        override fun setOptionString(name: String, value: String) {
            lib.setOptionString(name, value)
        }

        override fun setPropertyString(name: String, value: String) = lib.setPropertyString(name, value)

        override fun getPropertyString(name: String): String? = lib.getPropertyString(name)
    }

    private fun setUp(lib: MPVLib) {
        MPV_OPTIONS.forEach { (name, value) -> lib.setOptionString(name, value) }
        lib.init()
        lib.addObserver(events)
        MPV_OBSERVED.forEach { (name, format) -> lib.observeProperty(name, format) }
    }

    // On mpv's thread. Under the gate, so a close can't destroy mpv while it is asked.
    private fun addSubtitles() {
        synchronized(gate) {
            val lib = mpv ?: return
            subtitles.forEach { lib.command(arrayOf("sub-add", it, "auto")) }
        }
    }

    // On mpv's thread, after the subtitle files are back, under their old numbers.
    private fun pickTracks() {
        synchronized(gate) {
            val lib = mpv ?: return
            val tracks = picked ?: return
            tracks.audio?.let { lib.setPropertyInt("aid", it) }
            if (tracks.subtitle == null) lib.setPropertyString("sid", "no") else lib.setPropertyInt("sid", tracks.subtitle)
        }
    }

    // On mpv's thread, once per change of the list or of the tracks picked.
    private fun readTracks() {
        val trackList = synchronized(gate) {
            val lib = mpv ?: return
            lib.getPropertyString(TRACK_LIST)
        }
        _state.update { it.copy(tracks = tracksOf(trackList)) }
    }

    // On mpv's thread, when the file's chapter list changes.
    private fun readChapters() {
        val chapterList = synchronized(gate) {
            val lib = mpv ?: return
            lib.getPropertyString(CHAPTER_LIST)
        }
        _state.update { it.copy(chapters = chaptersOf(chapterList)) }
    }

    // Called on the main thread, as are attach and resize.
    private fun placeSubtitles() {
        mpv?.setPropertyString("sub-margin-y", subtitleMarginY(coveredPx, heightPx).toString())
    }
}

// What the desktop's built-in player shares: PlayerSpecTest holds these to tests/fixtures/player/player-spec.json.
internal const val MIN_SUB_SCALE = 0.5
internal const val MAX_SUB_SCALE = 2.0
internal const val MAX_SUB_POS = 100

internal val MPV_OPTIONS = listOf(
    // No config files, no terminal: everything mpv does is set here.
    "config" to "no",
    "terminal" to "no",
    // Its messages reach logcat, and at the default level it prints each file it opens: the proxy's URL or a
    // download's path, neither of which a log may hold.
    "msg-level" to "all=warn",
    "vo" to VIDEO_OUTPUT,
    "gpu-context" to "android",
    "opengl-es" to "yes",
    "ao" to "audiotrack",
    "hwdec" to "auto-safe",
    // Without it a file that fails to open spends seconds trying to start yt-dlp.
    "ytdl" to "no",
    // Holds the last frame at the end, so the end is a state the screen can show and offer the next episode from.
    "keep-open" to "yes",
    "idle" to "yes",
    "force-window" to "no",
    // A phone's memory, rather than mpv's desktop defaults of 150 and 50 MiB.
    "demuxer-max-bytes" to "64MiB",
    "demuxer-max-back-bytes" to "32MiB",
    "volume-max" to MAX_VOLUME.toString(),
)

private const val TIME_POS = "time-pos"
private const val DURATION = "duration"
private const val PAUSE = "pause"
private const val PAUSED_FOR_CACHE = "paused-for-cache"
private const val EOF_REACHED = "eof-reached"
private const val TRACK_LIST = "track-list"
private const val CHAPTER_LIST = "chapter-list"
private val TRACK_PROPERTIES = setOf(TRACK_LIST, "aid", "sid")

// Nothing here changes every second but the place: what a sheet shows of the connection, readConnectionStats reads.
internal val MPV_OBSERVED = listOf(
    TIME_POS to MPVLib.MpvFormat.MPV_FORMAT_DOUBLE,
    DURATION to MPVLib.MpvFormat.MPV_FORMAT_DOUBLE,
    PAUSE to MPVLib.MpvFormat.MPV_FORMAT_FLAG,
    PAUSED_FOR_CACHE to MPVLib.MpvFormat.MPV_FORMAT_FLAG,
    EOF_REACHED to MPVLib.MpvFormat.MPV_FORMAT_FLAG,
    TRACK_LIST to MPVLib.MpvFormat.MPV_FORMAT_NONE,
    CHAPTER_LIST to MPVLib.MpvFormat.MPV_FORMAT_NONE,
    "aid" to MPVLib.MpvFormat.MPV_FORMAT_NONE,
    "sid" to MPVLib.MpvFormat.MPV_FORMAT_NONE,
)

internal fun seconds(value: Double): String = String.format(Locale.ROOT, "%.3f", value.coerceAtLeast(0.0))

/** The libmpv calls that hand mpv a surface or take it back. */
internal interface SurfaceCalls<S> {
    fun attachSurface(surface: S)

    fun detachSurface()

    fun setOptionString(name: String, value: String)

    fun setPropertyString(name: String, value: String)

    fun getPropertyString(name: String): String?
}

/**
 * The surface is in place before mpv is told to draw on it. Then the [video] track that [takeBack] gave back is picked
 * again: mpv drops the video track when its output goes, so without it the sound plays on over a black picture.
 */
internal fun <S> SurfaceCalls<S>.handOver(surface: S, video: String?) {
    attachSurface(surface)
    setOptionString("force-window", "yes")
    setPropertyString("vo", VIDEO_OUTPUT)
    if (video != null) setPropertyString(VID, video)
}

/**
 * The surface goes before the video output. With a MediaCodec decoder running, `vo=null` first makes mpv reopen the
 * decoder on the surface it still holds, and the detach then waits on mpv for good, on the main thread.
 *
 * @return the video track playing until now, read while it still is, or null when there is none.
 */
internal fun SurfaceCalls<*>.takeBack(): String? {
    val video = getPropertyString(VID)?.takeUnless { it == "no" }
    setOptionString("force-window", "no")
    detachSurface()
    setPropertyString("vo", "null")
    return video
}

private const val VIDEO_OUTPUT = "gpu"
private const val VID = "vid"

/** mpv's `track-list` read as one JSON value. Asking for a field a track lacks, such as its language, logs an error. */
internal fun tracksOf(trackList: String?): List<Track> {
    val entries = try {
        TRACK_JSON.decodeFromString<List<MpvTrack>>(trackList ?: return emptyList())
    } catch (_: IllegalArgumentException) {
        return emptyList() // what isn't a track list (SerializationException is one)
    }
    return entries.mapNotNull { track ->
        val kind = when (track.type) {
            "video" -> TrackKind.Video
            "audio" -> TrackKind.Audio
            "sub" -> TrackKind.Subtitle
            else -> return@mapNotNull null
        }
        Track(track.id, kind, track.lang, track.title, track.codec, track.selected)
    }
}

/** The tracks playing. A null [subtitle] is subtitles turned off. */
internal data class PickedTracks(val audio: Int?, val subtitle: Int?)

/** Which of [tracks] are picked, or null when no file is loaded. */
internal fun pickedTracks(tracks: List<Track>): PickedTracks? {
    if (tracks.isEmpty()) return null
    fun picked(kind: TrackKind) = tracks.firstOrNull { it.kind == kind && it.selected }?.id
    return PickedTracks(picked(TrackKind.Audio), picked(TrackKind.Subtitle))
}

/**
 * mpv's `chapter-list` read as one JSON value, ordered by start time. A title that is only a time ("00:07:12.015", which
 * muxers write for unnamed chapters) counts as no title, so the chapter shows as "Chapter 2" instead of its time twice.
 */
internal fun chaptersOf(chapterList: String?): List<Chapter> {
    val entries = try {
        TRACK_JSON.decodeFromString<List<MpvChapter>>(chapterList ?: return emptyList())
    } catch (_: IllegalArgumentException) {
        return emptyList()
    }
    return entries
        .filter { it.time >= 0.0 }
        .sortedBy { it.time }
        .map { Chapter(title = it.title?.trim()?.takeIf { title -> title.isNotEmpty() && !TIME_ONLY.matches(title) }, timeS = it.time) }
}

private val TIME_ONLY = Regex("""\d{1,2}(:\d{2}){1,2}([.,]\d+)?""")

/**
 * mpv's sub-margin-y that keeps subtitles above the bottom [coveredPx] of a surface [heightPx] tall. The margin is in
 * scaled pixels, 720 to the window's height, on top of mpv's own.
 */
internal fun subtitleMarginY(coveredPx: Int, heightPx: Int): Int {
    if (heightPx <= 0) return SUB_MARGIN_Y
    return (SUB_MARGIN_Y + coveredPx.toLong() * SCALED_HEIGHT / heightPx).toInt().coerceIn(SUB_MARGIN_Y, MOST_SUB_MARGIN_Y)
}

@Serializable
private data class MpvTrack(
    val id: Int,
    val type: String,
    val lang: String? = null,
    val title: String? = null,
    val codec: String? = null,
    val selected: Boolean = false,
)

@Serializable
private data class MpvChapter(val title: String? = null, val time: Double = 0.0)

private val TRACK_JSON = Json { ignoreUnknownKeys = true }
private const val SUB_MARGIN_Y = 22
private const val MOST_SUB_MARGIN_Y = 600
private const val SCALED_HEIGHT = 720
