package io.github.feluminais.reelcabin.player

import kotlinx.coroutines.flow.StateFlow

public enum class TrackKind { Video, Audio, Subtitle }

/** How the picture fills the screen: whole with bars, cropped to fill it, or stretched to fill it. */
public enum class VideoFit { Fit, Crop, Stretch }

/** A track of the open file. [id] is the player's number for it within its [kind]. */
public data class Track(
    val id: Int,
    val kind: TrackKind,
    val language: String? = null,
    val title: String? = null,
    val codec: String? = null,
    val selected: Boolean = false,
)

/** A chapter marker in the open file. */
public data class Chapter(val title: String? = null, val timeS: Double)

/**
 * What a player opens of a film: the file itself, or a playback of it at a lower quality.
 *
 * @param audio the number of the audio track to turn on, or null to leave it to the languages the film started with.
 * @param inside the subtitles inside the film, in its order, for a source that has them as files.
 */
public data class FilmSource(val url: String, val audio: Int? = null, val inside: List<InsideSubtitle> = emptyList())

/** A subtitle from inside a film, as a file. [language] is as the film gives it, and [isDefault] means it asks to be shown. */
public data class InsideSubtitle(val url: String, val language: String? = null, val title: String? = null, val isDefault: Boolean = false)

/**
 * What the player is doing. [open]: the URL it has open, or null while it opens one. [ended]: it reached the end of the
 * file and holds the last frame. [failed]: the file couldn't be opened or played at all, before any of it was shown.
 */
public data class PlayerState(
    val open: String? = null,
    val playing: Boolean = false,
    val positionS: Double = 0.0,
    val durationS: Double = 0.0,
    val buffering: Boolean = false,
    val ended: Boolean = false,
    val failed: Boolean = false,
    val tracks: List<Track> = emptyList(),
    val chapters: List<Chapter> = emptyList(),
)

/** How the film is arriving now. [bufferedS]: how much of it is read ahead of what plays. */
public data class ConnectionStats(val bytesPerS: Long = 0L, val bufferedS: Double = 0.0)

/** Says how the film is arriving, each time it is asked and never by itself. Ask only while somebody looks at it. */
public fun interface ConnectionReader {
    /** Null when there is no player left to ask. Waits off the caller's thread. */
    public suspend fun readConnectionStats(): ConnectionStats?
}

/** How the picture, sound and subtitles play. */
public interface PlaybackTuning {
    /** Plays at [speed] times the normal rate, the sound kept at its pitch. */
    public fun setSpeed(speed: Double)

    public fun setFit(fit: VideoFit)

    public fun setAudioDelay(seconds: Double) {}

    public fun setSubtitleDelay(seconds: Double) {}

    public fun setSubtitleScale(scale: Double) {}

    public fun setSubtitlePos(pos: Int) {}

    public fun setVolumeBoost(percent: Int) {}
}

/** What the player plays: a film from a URL, and the same film again or from another one. */
public interface FilmOpener {
    /** Opens a film at [startS] seconds, with [subtitleUrls] offered as extra subtitle tracks. */
    public fun open(
        source: FilmSource,
        startS: Double,
        paused: Boolean,
        subtitleUrls: List<String>,
        tracks: PlaybackTracks = PlaybackTracks(),
    )

    /**
     * Opens the source already open again, at [startS] seconds on the same URLs and with the same tracks picked, after the
     * stream behind it broke. Does nothing before [open].
     */
    public fun reopen(startS: Double, paused: Boolean)

    /**
     * Goes on with another source of the open film, at [startS] seconds, with the audio it names and the same subtitle and
     * tuning. The picture stays until the new one is there. Does nothing before [open].
     */
    public fun change(source: FilmSource, startS: Double, paused: Boolean)
}

/** Plays one file at a time from a URL. Kept as an interface so everything that drives it is tested on the JVM. */
public interface Player : FilmOpener, PlaybackTuning, ConnectionReader {
    public val state: StateFlow<PlayerState>

    public fun play()

    public fun pause()

    public fun seek(positionS: Double)

    public fun selectAudio(id: Int)

    /** Null turns subtitles off. */
    public fun selectSubtitle(id: Int?)

    /** Ends playback for good. Calling it again does nothing. */
    public fun close()
}

/** What the player screen's controls ask of playback. */
public interface PlaybackActions {
    public fun onPlayPause()

    /** Goes to [positionS] seconds, kept within the file. */
    public fun onSeek(positionS: Double)

    /** Back or forward from where the player is now, as a double tap asks. */
    public fun onSkip(deltaS: Double)

    public fun onAudioPicked(id: Int)

    /** Null turns subtitles off. */
    public fun onSubtitlePicked(id: Int?)

    /** Ignored while a watch-together room drives the player: the room plays at one speed. */
    public fun onSpeedPicked(speed: Double)

    public fun onFitPicked(fit: VideoFit)
}

/** Delay, subtitle appearance, volume boost and temporary hold-to-speed actions. */
public interface PlaybackTuningActions {
    public fun onAudioDelayChange(seconds: Double) {}

    public fun onSubtitleDelayChange(seconds: Double) {}

    public fun onSubtitleScaleChange(scale: Double) {}

    public fun onSubtitlePosChange(pos: Int) {}

    public fun onVolumeBoostChange(percent: Int) {}

    public fun onHoldSpeed(active: Boolean, holdSpeed: Double) {}
}
