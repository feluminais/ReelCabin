package io.github.feluminais.reelcabin.ui.player

import android.content.Context
import android.media.AudioManager
import android.provider.Settings
import android.view.Window
import android.view.WindowManager
import androidx.activity.compose.LocalActivity
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.VolumeUp
import androidx.compose.material.icons.rounded.BrightnessMedium
import androidx.compose.material.icons.rounded.FastForward
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.AwaitPointerEventScope
import androidx.compose.ui.input.pointer.PointerEvent
import androidx.compose.ui.input.pointer.PointerInputChange
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.Gestures
import io.github.feluminais.reelcabin.library.timeText
import io.github.feluminais.reelcabin.player.Chapter
import kotlinx.coroutines.delay
import java.text.DecimalFormat
import kotlin.math.abs
import kotlin.math.roundToInt
import kotlin.time.Duration.Companion.milliseconds

/**
 * Touch layer over the video surface:
 * - Single tap: toggle controls (or show unlock slider when locked).
 * - Double tap left/right (<35% / >65%): skip backward/forward, accumulating consecutive taps.
 * - Double tap center (35%..65%): play/pause.
 * - Hold anywhere (unlocked, outside watch-together): temporary hold-to-speed until release.
 * - Horizontal drag: velocity-scaled seek with center time + delta HUD.
 *   Without [canSteer], as for a guest whose host has the controls, neither skips nor seeks do anything.
 * - Vertical drag left/right: brightness / volume (extending into software boost when enabled).
 */
@Composable
internal fun PlayerGestures(
    gestures: Gestures,
    positionS: Double,
    durationS: Double,
    volumeBoost: Int,
    chapters: List<Chapter>,
    holdingSpeed: Double?,
    callbacks: GestureCallbacks,
    modifier: Modifier = Modifier,
    locked: Boolean = false,
    inRoom: Boolean = false,
    canSteer: Boolean = true,
) {
    val window = LocalActivity.current?.window
    val audio = LocalContext.current.getSystemService(AudioManager::class.java)
    val context = LocalContext.current
    val currentCallbacks by rememberUpdatedState(callbacks)
    val currentPos by rememberUpdatedState(positionS)
    val currentDur by rememberUpdatedState(durationS)
    val currentBoost by rememberUpdatedState(volumeBoost)
    val currentGestures by rememberUpdatedState(gestures)
    val currentInRoom by rememberUpdatedState(inRoom)
    val currentCanSteer by rememberUpdatedState(canSteer)

    var skipped by remember { mutableStateOf<Skipped?>(null) }
    var level by remember { mutableStateOf<Level?>(null) }
    var draggingLevel by remember { mutableStateOf(false) }
    var scrub by remember { mutableStateOf<ScrubState?>(null) }

    LaunchedEffect(skipped) {
        if (skipped != null) {
            delay(SKIP_SHOWN_FOR)
            skipped = null
        }
    }
    LaunchedEffect(level, draggingLevel) {
        if (level != null && !draggingLevel) {
            delay(LEVEL_SHOWN_FOR)
            level = null
        }
    }
    if (window != null) {
        DisposableEffect(window) { onDispose { window.setBrightness(WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE) } }
    }

    Box(
        modifier
            .fillMaxSize()
            .pointerInput(locked) {
                val env = GestureEnv(
                    host = GestureHost(window, audio, context, EDGE.toPx(), density, size.width.toFloat(), size.height.toFloat()),
                    state = GestureStateAccess(
                        gestures = { currentGestures },
                        positionS = { currentPos },
                        durationS = { currentDur },
                        volumeBoost = { currentBoost },
                        inRoom = { currentInRoom },
                        canSteer = { currentCanSteer },
                        callbacks = { currentCallbacks },
                    ),
                    hud = GestureHudSink(
                        isSkipping = { skipped != null },
                        onSkipped = { delta -> skipped = skipped.adding(delta) },
                        onLevel = { level = it },
                        onDraggingLevel = { draggingLevel = it },
                        onScrub = { scrub = it },
                    ),
                )
                awaitEachGesture { handleGesture(locked, env) }
            },
    ) {
        HoldSpeedPill(holdingSpeed, Modifier.align(Alignment.TopCenter).padding(top = 56.dp))
        SkipText(skipped, Modifier.align(Alignment.Center).offset(y = -SKIP_ABOVE_CENTER))
        ScrubOverlay(
            scrub = scrub,
            chapter = scrub?.let { if (gestures.chapters) chapterAt(chapters, it.targetS) else null },
            modifier = Modifier.align(Alignment.Center).offset(y = -SKIP_ABOVE_CENTER),
        )
        LevelBar(level)
    }
}

private class GestureHost(
    val window: Window?,
    val audio: AudioManager?,
    val context: Context,
    val edgePx: Float,
    val density: Float,
    val widthPx: Float,
    val heightPx: Float,
)

private class GestureStateAccess(
    val gestures: () -> Gestures,
    val positionS: () -> Double,
    val durationS: () -> Double,
    val volumeBoost: () -> Int,
    val inRoom: () -> Boolean,
    val canSteer: () -> Boolean,
    val callbacks: () -> GestureCallbacks,
)

private class GestureHudSink(
    val isSkipping: () -> Boolean,
    val onSkipped: (Int) -> Unit,
    val onLevel: (Level) -> Unit,
    val onDraggingLevel: (Boolean) -> Unit,
    val onScrub: (ScrubState?) -> Unit,
)

private class GestureEnv(val host: GestureHost, val state: GestureStateAccess, val hud: GestureHudSink)

private suspend fun AwaitPointerEventScope.handleGesture(locked: Boolean, env: GestureEnv) {
    val down = awaitFirstDown(requireUnconsumed = true)
    if (locked) {
        val up = waitForUpOrCancellation()
        if (up != null) {
            up.consume()
            env.state.callbacks().onTap()
        }
        return
    }
    val slop = viewConfiguration.touchSlop
    val canHold = !env.state.inRoom()
    val startPos = down.position
    val outcome = awaitInitialOutcome(down, slop, canHold)
    when (outcome) {
        is InitialOutcome.Held -> runHoldSpeed(down.id.value, env)
        is InitialOutcome.Dragged -> runDrag(down.id.value, startPos, outcome.change, env)
        is InitialOutcome.Tapped -> handleTap(outcome.position, env)
        InitialOutcome.Cancelled -> Unit
    }
}

private sealed interface InitialOutcome {
    data class Tapped(val position: Offset) : InitialOutcome
    data class Dragged(val change: PointerInputChange) : InitialOutcome
    data object Held : InitialOutcome
    data object Cancelled : InitialOutcome
}

private suspend fun AwaitPointerEventScope.awaitInitialOutcome(
    down: PointerInputChange,
    slop: Float,
    canHold: Boolean,
): InitialOutcome {
    var result: InitialOutcome = InitialOutcome.Cancelled
    val timedOut = withTimeoutOrNull(if (canHold) HOLD_TIMEOUT_MS else Long.MAX_VALUE) {
        while (true) {
            val event = awaitPointerEvent()
            val change = event.changes.firstOrNull { it.id == down.id } ?: return@withTimeoutOrNull
            if (!change.pressed) {
                change.consume()
                result = InitialOutcome.Tapped(change.position)
                return@withTimeoutOrNull
            }
            val dist = (change.position - down.position).getDistance()
            if (dist > slop) {
                result = InitialOutcome.Dragged(change)
                return@withTimeoutOrNull
            }
        }
    }
    return if (timedOut == null && canHold) InitialOutcome.Held else result
}

private suspend fun AwaitPointerEventScope.runHoldSpeed(pointerId: Long, env: GestureEnv) {
    env.state.callbacks().onHoldSpeed(true)
    try {
        var held = true
        while (held) {
            val event: PointerEvent = awaitPointerEvent()
            val change = event.changes.firstOrNull { it.id.value == pointerId }
            change?.consume()
            held = change != null && change.pressed
        }
    } finally {
        env.state.callbacks().onHoldSpeed(false)
    }
}

private suspend fun AwaitPointerEventScope.handleTap(position: Offset, env: GestureEnv) {
    val g = env.state.gestures()
    val zone = tapZone(position.x, env.host.widthPx)
    if (env.hud.isSkipping() && zone != TapZone.Center) {
        applySkip(zone, g.skipSeconds, env)
        return
    }
    val secondDown = withTimeoutOrNull(DOUBLE_TAP_WAIT_MS) { awaitFirstDown(requireUnconsumed = true) }
    if (secondDown == null) {
        env.state.callbacks().onTap()
        return
    }
    val secondUp = waitForUpOrCancellation() ?: return
    secondUp.consume()
    when (val secondZone = tapZone(secondUp.position.x, env.host.widthPx)) {
        TapZone.Center -> env.state.callbacks().onPlayPause()
        TapZone.Left, TapZone.Right -> applySkip(secondZone, g.skipSeconds, env)
    }
}

private fun applySkip(zone: TapZone, skipSeconds: Int, env: GestureEnv) {
    if (!env.state.canSteer()) return
    val delta = if (zone == TapZone.Left) -skipSeconds else skipSeconds
    env.state.callbacks().onSkip(delta.toDouble())
    env.hud.onSkipped(delta)
}

private enum class TapZone { Left, Center, Right }

private fun tapZone(x: Float, widthPx: Float): TapZone {
    if (widthPx <= 0f) return TapZone.Center
    val fraction = x / widthPx
    return when {
        fraction < LEFT_ZONE_END -> TapZone.Left
        fraction > RIGHT_ZONE_START -> TapZone.Right
        else -> TapZone.Center
    }
}

private suspend fun AwaitPointerEventScope.runDrag(
    pointerId: Long,
    startPos: Offset,
    firstMove: PointerInputChange,
    env: GestureEnv,
) {
    if (startPos.y < env.host.edgePx || startPos.y > env.host.heightPx - env.host.edgePx) return
    val dx = firstMove.position.x - startPos.x
    val dy = firstMove.position.y - startPos.y
    val g = env.state.gestures()
    if (abs(dx) > abs(dy)) {
        if (g.horizontalSeek && env.state.canSteer() && env.state.durationS() > 0.0) runHorizontalSeek(pointerId, startPos, firstMove, env)
    } else {
        if (g.swipes) runVerticalLevel(pointerId, startPos, firstMove, env)
    }
}

private suspend fun AwaitPointerEventScope.runHorizontalSeek(
    pointerId: Long,
    startPos: Offset,
    firstMove: PointerInputChange,
    env: GestureEnv,
) {
    val startS = env.state.positionS()
    val durationS = env.state.durationS()
    var lastX = firstMove.position.x
    var lastTimeMs = firstMove.uptimeMillis
    var deltaS = smartSeekStepS((lastX - startPos.x) / env.host.density, INITIAL_DT_S, (lastX - startPos.x) / env.host.density, durationS)
    firstMove.consume()
    var targetS = (startS + deltaS).coerceIn(0.0, durationS)
    env.hud.onScrub(ScrubState(targetS, targetS - startS))

    try {
        var dragging = true
        while (dragging) {
            val event = awaitPointerEvent()
            val change = event.changes.firstOrNull { it.id.value == pointerId }
            if (change == null) {
                dragging = false
            } else if (!change.pressed) {
                change.consume()
                env.state.callbacks().onSeek(targetS)
                dragging = false
            } else {
                val dxPx = change.position.x - lastX
                val dtS = ((change.uptimeMillis - lastTimeMs).coerceAtLeast(1L)) / MS_PER_S
                val totalDp = (change.position.x - startPos.x) / env.host.density
                deltaS += smartSeekStepS(dxPx / env.host.density, dtS, totalDp, durationS)
                targetS = (startS + deltaS).coerceIn(0.0, durationS)
                lastX = change.position.x
                lastTimeMs = change.uptimeMillis
                change.consume()
                env.hud.onScrub(ScrubState(targetS, targetS - startS))
            }
        }
    } finally {
        env.hud.onScrub(null)
    }
}

private suspend fun AwaitPointerEventScope.runVerticalLevel(
    pointerId: Long,
    startPos: Offset,
    firstMove: PointerInputChange,
    env: GestureEnv,
) {
    val isLeft = startPos.x < env.host.widthPx / 2f
    val kind = when {
        isLeft -> LevelKind.Brightness.takeIf { env.host.window != null }
        else -> LevelKind.Volume.takeIf { env.host.audio != null && !env.host.audio.isVolumeFixed }
    } ?: return
    val boostAllowed = kind == LevelKind.Volume && env.state.gestures().volumeBoost
    val maxLevel = if (boostAllowed) MAX_BOOST_LEVEL else 1f
    var value = when (kind) {
        LevelKind.Brightness -> env.host.window?.brightness(env.host.context) ?: 0f
        LevelKind.Volume -> {
            val sys = env.host.audio?.musicLevel() ?: 0f
            if (boostAllowed && env.state.volumeBoost() > NORMAL_VOLUME_PCT) {
                env.state.volumeBoost() / PERCENT_FLOAT
            } else {
                sys
            }
        }
    }
    var lastY = firstMove.position.y
    env.hud.onDraggingLevel(true)
    try {
        value = applyVerticalStep(kind, value, firstMove.position.y - startPos.y, maxLevel, env)
        firstMove.consume()
        var dragging = true
        while (dragging) {
            val event = awaitPointerEvent()
            val change = event.changes.firstOrNull { it.id.value == pointerId }
            if (change == null || !change.pressed) {
                change?.consume()
                dragging = false
            } else {
                val dy = change.position.y - lastY
                lastY = change.position.y
                change.consume()
                value = applyVerticalStep(kind, value, dy, maxLevel, env)
            }
        }
    } finally {
        env.hud.onDraggingLevel(false)
    }
}

private fun applyVerticalStep(kind: LevelKind, current: Float, dy: Float, maxLevel: Float, env: GestureEnv): Float {
    val next = (current - dy / (env.host.heightPx * SWIPE_SPAN)).coerceIn(0f, maxLevel)
    val shown = when (kind) {
        LevelKind.Brightness -> next.also { env.host.window?.setBrightness(it.coerceAtLeast(MIN_BRIGHTNESS)) }
        LevelKind.Volume -> {
            if (next <= 1f) {
                if (env.state.volumeBoost() > NORMAL_VOLUME_PCT) env.state.callbacks().onVolumeBoost(NORMAL_VOLUME_PCT)
                env.host.audio?.setMusicLevel(next) ?: next
            } else {
                env.host.audio?.setMusicLevel(1f)
                val pct = (next * PERCENT).roundToInt().coerceIn(NORMAL_VOLUME_PCT, MAX_VOLUME_PCT)
                env.state.callbacks().onVolumeBoost(pct)
                pct / PERCENT_FLOAT
            }
        }
    }
    env.hud.onLevel(Level(kind, shown, boosted = shown > 1f))
    return next
}

@Composable
private fun HoldSpeedPill(speed: Double?, modifier: Modifier = Modifier) {
    var last by remember { mutableStateOf(speed) }
    if (speed != null) last = speed
    AnimatedVisibility(speed != null, modifier, enter = fadeIn(), exit = fadeOut()) {
        val shown = last ?: return@AnimatedVisibility
        Row(
            Modifier
                .clip(RoundedCornerShape(50))
                .background(Color.Black.copy(alpha = SHADE))
                .padding(horizontal = 14.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                stringResource(R.string.player_speed_value, DecimalFormat("0.##").format(shown)),
                style = MaterialTheme.typography.labelLarge,
                color = Color.White,
            )
            Icon(Icons.Rounded.FastForward, contentDescription = null, tint = Color.White, modifier = Modifier.size(18.dp))
        }
    }
}

@Composable
private fun ScrubOverlay(scrub: ScrubState?, chapter: Chapter?, modifier: Modifier = Modifier) {
    var last by remember { mutableStateOf(scrub) }
    if (scrub != null) last = scrub
    AnimatedVisibility(scrub != null, modifier, enter = fadeIn(), exit = fadeOut()) {
        val shown = last ?: return@AnimatedVisibility
        val absDelta = abs(shown.deltaS)
        val deltaLabel = stringResource(
            if (shown.deltaS >= 0) R.string.player_seek_delta_forward else R.string.player_seek_delta_back,
            timeText(absDelta),
        )
        Column(
            Modifier
                .clip(RoundedCornerShape(16.dp))
                .background(Color.Black.copy(alpha = SHADE))
                .padding(horizontal = 20.dp, vertical = 10.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(timeText(shown.targetS), style = MaterialTheme.typography.headlineSmall, color = Color.White)
            Text(deltaLabel, style = MaterialTheme.typography.labelLarge, color = Color.White.copy(alpha = 0.8f))
            chapter?.title?.let { name ->
                Text(
                    name,
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.secondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

/** "+30 s" or "−10 s" in the middle, fading out. */
@Composable
private fun SkipText(skipped: Skipped?, modifier: Modifier = Modifier) {
    var last by remember { mutableStateOf(skipped) }
    if (skipped != null) last = skipped
    AnimatedVisibility(skipped != null, modifier, enter = fadeIn(), exit = fadeOut()) {
        val seconds = last?.seconds ?: 0
        Text(
            stringResource(if (seconds >= 0) R.string.player_skipped_forward else R.string.player_skipped_back, abs(seconds)),
            style = MaterialTheme.typography.headlineMedium,
            color = Color.White,
            modifier = Modifier
                .clip(RoundedCornerShape(50))
                .background(Color.Black.copy(alpha = SHADE))
                .padding(horizontal = 20.dp, vertical = 8.dp),
        )
    }
}

/** A tall bar on the side being swiped, filled to the level, with its icon under it. */
@Composable
private fun LevelBar(level: Level?, modifier: Modifier = Modifier) {
    var last by remember { mutableStateOf(level) }
    if (level != null) last = level
    val side = if (last?.kind == LevelKind.Volume) Alignment.CenterEnd else Alignment.CenterStart
    Box(modifier.fillMaxSize(), contentAlignment = side) { LevelPill(level, last) }
}

@Composable
private fun LevelPill(level: Level?, last: Level?, modifier: Modifier = Modifier) {
    AnimatedVisibility(level != null, modifier.padding(horizontal = 32.dp), enter = fadeIn(), exit = fadeOut()) {
        val shown = last ?: return@AnimatedVisibility
        val label = stringResource(if (shown.kind == LevelKind.Volume) R.string.player_volume else R.string.player_brightness)
        val percent = (shown.value * PERCENT).roundToInt()
        val barFill = (shown.value / if (shown.boosted) MAX_BOOST_LEVEL else 1f).coerceIn(0f, 1f)
        val fillColor = if (shown.boosted) MaterialTheme.colorScheme.tertiary else MaterialTheme.colorScheme.primary
        Column(
            Modifier
                .clip(RoundedCornerShape(24.dp))
                .background(Color.Black.copy(alpha = SHADE))
                .padding(12.dp)
                .semantics { contentDescription = "$label $percent%" },
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Text(stringResource(R.string.player_boost_percent, percent), style = MaterialTheme.typography.labelSmall, color = Color.White)
            Box(
                Modifier
                    .width(6.dp)
                    .height(BAR_HEIGHT)
                    .clip(RoundedCornerShape(3.dp))
                    .background(Color.White.copy(alpha = TRACK)),
                contentAlignment = Alignment.BottomCenter,
            ) {
                Box(
                    Modifier
                        .fillMaxWidth()
                        .fillMaxHeight(barFill)
                        .background(fillColor),
                )
            }
            Icon(
                if (shown.kind == LevelKind.Volume) Icons.AutoMirrored.Rounded.VolumeUp else Icons.Rounded.BrightnessMedium,
                contentDescription = null,
                tint = Color.White,
                modifier = Modifier.size(20.dp),
            )
        }
    }
}

private data class ScrubState(val targetS: Double, val deltaS: Double)

private data class Skipped(val seconds: Int)

private fun Skipped?.adding(seconds: Int): Skipped =
    if (this != null && (this.seconds > 0) == (seconds > 0)) Skipped(this.seconds + seconds) else Skipped(seconds)

private enum class LevelKind { Brightness, Volume }

private data class Level(val kind: LevelKind, val value: Float, val boosted: Boolean = false)

private fun Window.brightness(context: Context): Float {
    val set = attributes.screenBrightness
    if (set >= 0f) return set
    val system = Settings.System.getInt(context.contentResolver, Settings.System.SCREEN_BRIGHTNESS, SYSTEM_MAX / 2)
    return (system.toFloat() / SYSTEM_MAX).coerceIn(0f, 1f)
}

private fun Window.setBrightness(value: Float) {
    attributes = attributes.apply { screenBrightness = value }
}

private fun AudioManager.musicLevel(): Float {
    val most = getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
    return getStreamVolume(AudioManager.STREAM_MUSIC).toFloat() / most
}

private fun AudioManager.setMusicLevel(value: Float): Float {
    val most = getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
    val step = (value * most).roundToInt()
    if (step != getStreamVolume(AudioManager.STREAM_MUSIC)) {
        runCatching { setStreamVolume(AudioManager.STREAM_MUSIC, step, 0) }
    }
    return musicLevel()
}

private val SKIP_SHOWN_FOR = 700.milliseconds
private val LEVEL_SHOWN_FOR = 800.milliseconds
private const val HOLD_TIMEOUT_MS = 350L
private const val DOUBLE_TAP_WAIT_MS = 210L
private const val LEFT_ZONE_END = 0.35f
private const val RIGHT_ZONE_START = 0.65f
private const val INITIAL_DT_S = 0.05f
private const val MS_PER_S = 1000f
private val EDGE = 40.dp
private val SKIP_ABOVE_CENTER = 96.dp
private val BAR_HEIGHT = 132.dp
private const val SWIPE_SPAN = 0.8f
private const val MIN_BRIGHTNESS = 0.01f
private const val SYSTEM_MAX = 255
private const val SHADE = 0.6f
private const val TRACK = 0.3f
private const val PERCENT = 100
private const val PERCENT_FLOAT = 100f
private const val NORMAL_VOLUME_PCT = 100
private const val MAX_VOLUME_PCT = 200
private const val MAX_BOOST_LEVEL = 2f
