package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.writeAtomically
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.player.QualityPick
import io.github.feluminais.reelcabin.player.QualitySettings
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import java.io.File

/** Visual theme choices, matching the desktop app's palettes. */
@Serializable
public enum class AppTheme {
    Default,
    Light,
    Dark,
    StarPlatinum,
    PurpleHaze,
    HierophantGreen,
}

/** What plays a file the viewer starts. */
@Serializable
public enum class PlayerChoice { BuiltIn, AnotherPlayer, Ask }

/**
 * How the built-in player answers gestures and playback preferences:
 * - double tap skips [skipSeconds]
 * - [swipes]: vertical swipe on left sets brightness, right sets volume
 * - [horizontalSeek]: horizontal swipe scrubs playback
 * - [holdSpeed]: temporary playback speed while holding the screen
 * - [chapters]: chapter marks and jump controls on the seek bar
 * - [volumeBoost]: allow software volume boost past 100%
 * - [subtitleScale]: subtitle size multiplier (1.0 is default)
 * - [floatOnHome]: going home while a film plays puts it in picture-in-picture
 * - [chatBubbles]: in a watch-together room, what others write and do appears over the video for a few seconds
 * - [endSkipsCredits]: the time a film ends at is when its closing credits start
 */
public data class Gestures(
    val skipSeconds: Int = DEFAULT_SKIP_S,
    val swipes: Boolean = true,
    val horizontalSeek: Boolean = true,
    val holdSpeed: Double = DEFAULT_HOLD_SPEED,
    val chapters: Boolean = true,
    val volumeBoost: Boolean = false,
    val subtitleScale: Double = DEFAULT_SUBTITLE_SCALE,
    val floatOnHome: Boolean = true,
    val chatBubbles: Boolean = true,
    val endSkipsCredits: Boolean = true,
) {
    public companion object {
        public const val DEFAULT_SKIP_S: Int = 10
        public const val DEFAULT_HOLD_SPEED: Double = 2.0
        public const val DEFAULT_SUBTITLE_SCALE: Double = 1.0
        public const val MIN_SUBTITLE_SCALE: Double = 0.5
        public const val MAX_SUBTITLE_SCALE: Double = 2.0

        /** The lengths Settings offers. */
        public val SKIP_CHOICES: List<Int> = listOf(5, 10, 15, 30)

        /** The hold-to-speed rates Settings offers. */
        public val HOLD_SPEED_CHOICES: List<Double> = listOf(1.25, 1.5, 1.75, 2.0, 2.5, 3.0)
    }
}

/** This phone's own settings, as a JSON file in app-private storage. They outlive a sign-out. */
public class Preferences(private val file: File, private val io: CoroutineDispatcher = Dispatchers.IO) {
    private val gate = Any()
    private val _theme = MutableStateFlow(AppTheme.Default)

    /** The active theme, kept live as Settings changes it. */
    public val themeFlow: StateFlow<AppTheme> = _theme.asStateFlow()

    public suspend fun theme(): Outcome<AppTheme> = ioCall {
        withContext(io) {
            synchronized(gate) { load().theme }.also { _theme.value = it }
        }
    }

    public suspend fun setTheme(theme: AppTheme): Outcome<Unit> = change { it.copy(theme = theme) }.also {
        if (it is Outcome.Ok) _theme.value = theme
    }

    public suspend fun player(): Outcome<PlayerChoice> = ioCall { withContext(io) { synchronized(gate) { load().player } } }

    public suspend fun setPlayer(choice: PlayerChoice): Outcome<Unit> = change { it.copy(player = choice) }

    /** The package of the other player that plays a file when the choice is [PlayerChoice.AnotherPlayer], or null. */
    public suspend fun anotherPlayer(): Outcome<String?> = ioCall { withContext(io) { synchronized(gate) { load().anotherPlayer } } }

    /** Plays files in the app [packageName] from now on. */
    public suspend fun setAnotherPlayer(packageName: String): Outcome<Unit> =
        change { it.copy(player = PlayerChoice.AnotherPlayer, anotherPlayer = packageName) }

    public suspend fun tracks(): Outcome<PlaybackTracks> = ioCall { withContext(io) { synchronized(gate) { load().tracks } } }

    public suspend fun setAudioLanguage(language: String?): Outcome<Unit> =
        change { it.copy(tracks = it.tracks.copy(audioLanguage = language)) }

    public suspend fun setSubtitles(choice: String?): Outcome<Unit> =
        change { it.copy(tracks = it.tracks.copy(subtitles = choice)) }

    public suspend fun quality(): Outcome<QualitySettings> = ioCall {
        withContext(io) {
            val saved = synchronized(gate) { load().quality }
            val standard = QualitySettings()
            saved.copy(
                atHome = saved.atHome.takeIf { it in QualityPick.DEFAULTS } ?: standard.atHome,
                away = saved.away.takeIf { it in QualityPick.DEFAULTS } ?: standard.away,
            )
        }
    }

    public suspend fun setQualityShown(on: Boolean): Outcome<Unit> = change { it.copy(quality = it.quality.copy(shown = on)) }

    public suspend fun setQualityAtHome(pick: String): Outcome<Unit> = change { it.copy(quality = it.quality.copy(atHome = pick)) }

    public suspend fun setQualityAway(pick: String): Outcome<Unit> = change { it.copy(quality = it.quality.copy(away = pick)) }

    public suspend fun gestures(): Outcome<Gestures> = ioCall {
        withContext(io) {
            synchronized(gate) {
                val saved = load()
                Gestures(
                    skipSeconds = saved.skipSeconds.takeIf { it > 0 } ?: Gestures.DEFAULT_SKIP_S,
                    swipes = saved.swipes,
                    horizontalSeek = saved.horizontalSeek,
                    holdSpeed = saved.holdSpeed.takeIf { it in Gestures.HOLD_SPEED_CHOICES } ?: Gestures.DEFAULT_HOLD_SPEED,
                    chapters = saved.chapters,
                    volumeBoost = saved.volumeBoost,
                    subtitleScale = saved.subtitleScale.coerceIn(Gestures.MIN_SUBTITLE_SCALE, Gestures.MAX_SUBTITLE_SCALE),
                    floatOnHome = saved.floatOnHome,
                    chatBubbles = saved.chatBubbles,
                    endSkipsCredits = saved.endSkipsCredits,
                )
            }
        }
    }

    public suspend fun setSkipSeconds(seconds: Int): Outcome<Unit> = change { it.copy(skipSeconds = seconds) }

    public suspend fun setSwipes(on: Boolean): Outcome<Unit> = change { it.copy(swipes = on) }

    public suspend fun setHorizontalSeek(on: Boolean): Outcome<Unit> = change { it.copy(horizontalSeek = on) }

    public suspend fun setHoldSpeed(speed: Double): Outcome<Unit> = change { it.copy(holdSpeed = speed) }

    public suspend fun setChapters(on: Boolean): Outcome<Unit> = change { it.copy(chapters = on) }

    public suspend fun setVolumeBoost(on: Boolean): Outcome<Unit> = change { it.copy(volumeBoost = on) }

    public suspend fun setSubtitleScale(scale: Double): Outcome<Unit> =
        change { it.copy(subtitleScale = scale.coerceIn(Gestures.MIN_SUBTITLE_SCALE, Gestures.MAX_SUBTITLE_SCALE)) }

    public suspend fun setFloatOnHome(on: Boolean): Outcome<Unit> = change { it.copy(floatOnHome = on) }

    public suspend fun setChatBubbles(on: Boolean): Outcome<Unit> = change { it.copy(chatBubbles = on) }

    public suspend fun setEndSkipsCredits(on: Boolean): Outcome<Unit> = change { it.copy(endSkipsCredits = on) }

    private suspend fun change(edit: (Saved) -> Saved): Outcome<Unit> = ioCall {
        withContext(io) {
            synchronized(gate) { file.writeAtomically(JSON.encodeToString(edit(load())).encodeToByteArray()) }
        }
    }

    private fun load(): Saved {
        if (!file.exists()) return Saved()
        return try {
            JSON.decodeFromString<Saved>(file.readText())
        } catch (e: SerializationException) {
            // Damaged, or written by a version with a choice this one lacks: the defaults stand in.
            Log.w(TAG, "The settings can't be read: ${e.javaClass.simpleName}")
            Saved()
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "The settings can't be read: ${e.javaClass.simpleName}")
            Saved()
        }
    }

    @Serializable
    private data class Saved(
        val theme: AppTheme = AppTheme.Default,
        val player: PlayerChoice = PlayerChoice.BuiltIn,
        val anotherPlayer: String? = null,
        val skipSeconds: Int = Gestures.DEFAULT_SKIP_S,
        val swipes: Boolean = true,
        val horizontalSeek: Boolean = true,
        val holdSpeed: Double = Gestures.DEFAULT_HOLD_SPEED,
        val chapters: Boolean = true,
        val volumeBoost: Boolean = false,
        val subtitleScale: Double = Gestures.DEFAULT_SUBTITLE_SCALE,
        val floatOnHome: Boolean = true,
        val chatBubbles: Boolean = true,
        val endSkipsCredits: Boolean = true,
        val tracks: PlaybackTracks = PlaybackTracks(),
        val quality: QualitySettings = QualitySettings(),
    )

    private companion object {
        const val TAG = "Settings"
        val JSON = Json { ignoreUnknownKeys = true }
    }
}
