package io.github.feluminais.reelcabin.player

import android.content.Context
import android.view.Surface
import dev.jdtech.mpv.MPVLib
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.util.Locale
import java.util.concurrent.atomic.AtomicInteger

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
 * phone's own decoders. Commands come from the main thread and go to mpv on another, since mpv's core can be busy. What
 * happens comes on mpv's own thread and lands in [state]. Files come from the loopback proxy only.
 *
 * Hardware decoding is auto-safe: mpv picks a MediaCodec decoder it trusts and falls back to software on its own.
 */
public class MpvPlayer(context: Context) : Player, VideoOutput {
    // Held for a moment, and never while mpv is asked something: the main thread takes it too.
    private val gate = Any()

    // Held while mpv is asked on its own thread, so a close can't destroy it then.
    private val reading = Any()
    private val _state = MutableStateFlow(PlayerState())
    override val state: StateFlow<PlayerState> = _state.asStateFlow()

    // One command at a time and in the order they were given. The subtitle files have a line of their own: mpv reads each
    // before it answers, over the network.
    private val commands = Dispatchers.IO.limitedParallelism(1)
    private val files = Dispatchers.IO.limitedParallelism(1)
    private val scope = CoroutineScope(SupervisorJob())

    // What is open, or is being opened, and the subtitle files beside the film. mpv adds a subtitle to the file it plays,
    // so they come once that has loaded.
    @Volatile
    private var source: FilmSource? = null

    @Volatile
    private var subtitles: List<String> = emptyList()
    private var wanted = PlaybackTracks()

    // The tracks to pick once the source has them all, or null when mpv picks. Set until then: what mpv says is picked
    // meanwhile isn't what the viewer did. Under the gate.
    private var picked: PickedTracks? = null

    // Counts what was asked to be opened. Then, on the line of commands, the last one mpv was told of and the last it opened.
    private val asked = AtomicInteger()
    private var told = 0
    private var opened = 0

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
                MPVLib.MpvEvent.MPV_EVENT_FILE_LOADED -> send(::noteLoaded)
                MPVLib.MpvEvent.MPV_EVENT_END_FILE -> send(::noteFailure)
            }
        }
    }

    // The subtitle files of the last load on their way. Under the gate.
    private var adding: Job? = null
    private var destroyed = false

    // Null once closed, or when libmpv couldn't start on this phone.
    @Volatile
    private var mpv: MPVLib? = MPVLib.create(context.applicationContext)?.also(::setUp)

    override fun open(source: FilmSource, startS: Double, paused: Boolean, subtitleUrls: List<String>, tracks: PlaybackTracks) {
        if (mpv == null) {
            _state.update { it.copy(failed = true) }
            return
        }
        subtitles = subtitleUrls
        wanted = tracks
        synchronized(gate) {
            picked = if (source.inside.isEmpty()) null else PickedTracks(source.audio, tracks.subtitleAmong(source.inside))
        }
        send { lib -> tracks.mpvOptions().forEach { (name, value) -> lib.setOptionString(name, value) } }
        load(source, startS, paused)
    }

    override fun reopen(startS: Double, paused: Boolean) {
        val source = source ?: return
        keepPicks()
        load(source, startS, paused)
    }

    override fun change(source: FilmSource, startS: Double, paused: Boolean) {
        if (this.source == null) return
        keepPicks()
        synchronized(gate) {
            picked = picked?.copy(audio = source.audio)
                ?: PickedTracks(source.audio, wanted.subtitleAmong(source.inside)).takeIf { source.inside.isNotEmpty() }
        }
        load(source, startS, paused)
    }

    // Another load can come before all tracks of the last are there. Those to pick are then still the same.
    private fun keepPicks() {
        synchronized(gate) { if (picked == null) picked = pickedTracks(_state.value.tracks) }
    }

    private fun load(source: FilmSource, startS: Double, paused: Boolean) {
        val (number, tracks) = synchronized(gate) {
            this.source = source
            // mpv says none of these again for the new load.
            _state.update { it.copy(open = null, ended = false, failed = false) }
            asked.incrementAndGet() to picked
        }
        send { lib ->
            told = number
            lib.setOptionString("start", seconds(startS))
            lib.setPropertyBoolean(PAUSE, paused)
            lib.command(loadCommand(source.url, tracks))
        }
    }

    // Off the main thread, in order, and never on a player already closed.
    private fun send(command: (MPVLib) -> Unit) {
        synchronized(gate) {
            val lib = mpv ?: return
            scope.launch(commands) { command(lib) }
        }
    }

    override fun play(): Unit = send { it.setPropertyBoolean(PAUSE, false) }

    override fun pause(): Unit = send { it.setPropertyBoolean(PAUSE, true) }

    override fun seek(positionS: Double): Unit = send { it.command(arrayOf("seek", seconds(positionS), "absolute")) }

    override fun selectAudio(id: Int) {
        synchronized(gate) { picked = picked?.copy(audio = id) }
        send { it.setPropertyInt("aid", id) }
    }

    override fun selectSubtitle(id: Int?) {
        synchronized(gate) { picked = picked?.copy(subtitle = id) }
        send { it.pickSubtitle(id) }
    }

    override fun setSpeed(speed: Double): Unit = send { it.setPropertyString("speed", speed.toString()) }

    override fun setFit(fit: VideoFit): Unit = send { lib ->
        lib.setPropertyString("keepaspect", if (fit == VideoFit.Stretch) "no" else "yes")
        lib.setPropertyString("panscan", if (fit == VideoFit.Crop) "1.0" else "0.0")
    }

    override fun setAudioDelay(seconds: Double): Unit = send {
        it.setPropertyString("audio-delay", String.format(Locale.ROOT, "%.2f", seconds))
    }

    override fun setSubtitleDelay(seconds: Double): Unit = send {
        it.setPropertyString("sub-delay", String.format(Locale.ROOT, "%.2f", seconds))
    }

    override fun setSubtitleScale(scale: Double): Unit = send {
        it.setPropertyString("sub-scale", String.format(Locale.ROOT, "%.2f", scale.coerceIn(MIN_SUB_SCALE, MAX_SUB_SCALE)))
    }

    override fun setSubtitlePos(pos: Int): Unit = send { it.setPropertyInt("sub-pos", pos.coerceIn(0, MAX_SUB_POS)) }

    override fun setVolumeBoost(percent: Int): Unit = send { it.setPropertyInt("volume", percent.coerceIn(NORMAL_VOLUME, MAX_VOLUME)) }

    override suspend fun readConnectionStats(): ConnectionStats? = withContext(commands) {
        mpv?.let { lib ->
            ConnectionStats(
                bytesPerS = (lib.getPropertyDouble("cache-speed") ?: 0.0).toLong().coerceAtLeast(0L),
                bufferedS = (lib.getPropertyDouble("demuxer-cache-duration") ?: 0.0).coerceAtLeast(0.0),
            )
        }
    }

    // A surface still held is taken back first, in the order that can't hang, so destroy has no decoder on it to wait for.
    // The rest waits for what is under way: a stop ends a subtitle file that is being read.
    override fun close() {
        val (lib, lastFiles) = synchronized(gate) { mpv.also { mpv = null } to adding }
        if (lib == null) return
        if (attached) SurfaceOf(lib).takeBack()
        attached = false
        lib.removeObserver(events)
        scope.launch(commands) {
            lib.command(arrayOf("stop"))
            lastFiles?.join()
            synchronized(reading) { destroyed = true }
            lib.destroy()
        }
    }

    override fun attach(surface: Surface) {
        val lib = mpv ?: return
        SurfaceOf(lib).handOver(surface, video)
        attached = true
    }

    override fun resize(width: Int, height: Int) {
        send { it.setPropertyString("android-surface-size", "${width}x$height") }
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

    // On mpv's thread. Null once mpv is closed.
    private fun <T> read(ask: (MPVLib) -> T?): T? = synchronized(reading) { mpv?.takeUnless { destroyed }?.let(ask) }

    // The event doesn't say which file loaded, and after another was asked for it can be an older one.
    private fun noteLoaded(lib: MPVLib) {
        if (opened == told || lib.getPropertyInt("playlist-playing-pos") != 0 || (lib.getPropertyInt("track-list/count") ?: 0) == 0) return
        opened = told
        val number = told
        synchronized(gate) {
            val source = source
            if (source == null || asked.get() != number) return
            _state.update { it.copy(open = source.url) }
            adding = scope.launch(files) { complete(lib, source, number) }
        }
    }

    // Has the source just loaded take what else belongs to the film, unless another one is asked for meanwhile.
    private fun complete(lib: MPVLib, source: FilmSource, number: Int) {
        // Only a playlist of ours needs it, to open its parts. A subtitle file could name any address.
        lib.setPropertyString(FOLLOWS_REFERENCES, "no")
        val inside = source.inside.map { arrayOf("sub-add", it.url, "auto", it.title.orEmpty(), it.language.orEmpty()) }
        (inside + subtitles.map { arrayOf("sub-add", it, "auto") }).forEach { if (asked.get() == number) lib.command(it) }
        synchronized(gate) {
            if (asked.get() != number) return
            picked.also { picked = null }
        }?.let { tracks ->
            tracks.audio?.let { lib.setPropertyInt("aid", it) }
            lib.pickSubtitle(tracks.subtitle)
        }
    }

    private fun MPVLib.pickSubtitle(id: Int?) {
        if (id == null) {
            setPropertyString("sid", "no")
            return
        }
        setPropertyInt("sid", id)
        redrawOnPause(getPropertyBoolean(PAUSE), getPropertyBoolean(EOF_REACHED), getPropertyDouble(TIME_POS))?.let { command(it) }
    }

    // A file that couldn't be opened leaves mpv with nothing to do. Asked in turn with the loads: one that was only
    // replaced has the next behind it.
    private fun noteFailure(lib: MPVLib) {
        val over = told > 0 && told == asked.get() && lib.getPropertyBoolean(IDLE) == true
        if (over) _state.update { if (it.open == null) it.copy(failed = true) else it }
    }

    // On mpv's thread, once per change of the list or of the tracks picked.
    private fun readTracks() {
        val trackList = read { it.getPropertyString(TRACK_LIST) } ?: return
        _state.update { it.copy(tracks = tracksOf(trackList, source?.inside.orEmpty())) }
    }

    // On mpv's thread, when the file's chapter list changes. A lower quality has none, and stays the same film.
    private fun readChapters() {
        val chapters = chaptersOf(read { it.getPropertyString(CHAPTER_LIST) } ?: return)
        if (chapters.isNotEmpty()) _state.update { it.copy(chapters = chapters) }
    }

    // Called on the main thread, as are attach and resize.
    private fun placeSubtitles() {
        val margin = subtitleMarginY(coveredPx, heightPx).toString()
        send { it.setPropertyString("sub-margin-y", margin) }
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
    // A log may not hold the files it opens, by the proxy's URL or a download's path. This doesn't keep them out of
    // logcat: the binding asks for verbose messages itself, and only 1.1.0 lets the app choose (see libs.versions.toml).
    "msg-level" to "all=warn",
    "vo" to VIDEO_OUTPUT,
    "gpu-context" to "android",
    "opengl-es" to "yes",
    "ao" to "audiotrack",
    "hwdec" to "auto-safe",
    // Without it a file that fails to open spends seconds trying to start yt-dlp.
    "ytdl" to "no",
    // What arrives is a server's word for a film: it can't make the player open other files or addresses.
    FOLLOWS_REFERENCES to "no",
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
private const val IDLE = "idle-active"
private const val FOLLOWS_REFERENCES = "access-references"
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

/**
 * The command that opens [url] with [tracks] on from the start, or with those mpv picks. An HLS playlist has to open other
 * addresses, and is told by its name: only the proxy gives one that name, once it has checked every line.
 */
internal fun loadCommand(url: String, tracks: PickedTracks?): Array<String> {
    val options = buildList {
        if (url.endsWith(".m3u8")) add("$FOLLOWS_REFERENCES=yes")
        if (tracks != null) {
            add("aid=${tracks.audio ?: "auto"}")
            add("sid=${tracks.subtitle ?: "no"}")
        }
    }
    return if (options.isEmpty()) arrayOf("loadfile", url) else arrayOf("loadfile", url, "replace", "-1", options.joinToString(","))
}

/**
 * On pause mpv draws once when a subtitle is picked, and the lines it reads after that stay invisible. Going to the same
 * place draws them. Null when the film draws by itself, or has ended, where going anywhere would undo the end.
 */
internal fun redrawOnPause(paused: Boolean?, ended: Boolean?, positionS: Double?): Array<String>? =
    if (paused != true || ended == true || positionS == null) null else arrayOf("seek", seconds(positionS), "absolute+exact")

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

/**
 * mpv's `track-list` read as one JSON value. Asking for a field a track lacks, such as its language, logs an error. One of
 * [inside] keeps the title it has in the film, where mpv would name it after its file.
 */
internal fun tracksOf(trackList: String?, inside: List<InsideSubtitle> = emptyList()): List<Track> {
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
        val file = track.file?.let { url -> inside.firstOrNull { it.url == url } }
        Track(track.id, kind, track.lang, if (file != null) file.title else track.title, track.codec, track.selected)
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
 * So does "(unnamed)", which mpv itself gives a chapter of an .mkv without one.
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
        .map { Chapter(title = it.title?.trim()?.takeUnless(::isNoTitle), timeS = it.time) }
}

private fun isNoTitle(title: String): Boolean = title.isEmpty() || title == "(unnamed)" || TIME_ONLY.matches(title)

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
    @SerialName("external-filename") val file: String? = null,
)

@Serializable
private data class MpvChapter(val title: String? = null, val time: Double = 0.0)

private val TRACK_JSON = Json { ignoreUnknownKeys = true }
private const val SUB_MARGIN_Y = 22
private const val MOST_SUB_MARGIN_Y = 600
private const val SCALED_HEIGHT = 720
