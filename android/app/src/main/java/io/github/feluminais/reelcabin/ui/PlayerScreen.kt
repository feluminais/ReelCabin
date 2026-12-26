package io.github.feluminais.reelcabin.ui

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.activity.compose.LocalActivity
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import io.github.feluminais.reelcabin.library.Gestures
import io.github.feluminais.reelcabin.player.PlaybackActions
import io.github.feluminais.reelcabin.player.PlaybackTuningActions
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.player.PlayerViewModel
import io.github.feluminais.reelcabin.player.VideoOutput
import io.github.feluminais.reelcabin.ui.player.ChaptersSheet
import io.github.feluminais.reelcabin.ui.player.ControlsCallbacks
import io.github.feluminais.reelcabin.ui.player.EpisodesSheet
import io.github.feluminais.reelcabin.ui.player.GestureCallbacks
import io.github.feluminais.reelcabin.ui.player.PartyDetailsSheet
import io.github.feluminais.reelcabin.ui.player.PartyOverlay
import io.github.feluminais.reelcabin.ui.player.PartyStatusPill
import io.github.feluminais.reelcabin.ui.player.PictureInPicture
import io.github.feluminais.reelcabin.ui.player.PlayerControls
import io.github.feluminais.reelcabin.ui.player.PlayerGestures
import io.github.feluminais.reelcabin.ui.player.PlayerMenu
import io.github.feluminais.reelcabin.ui.player.PlayerProblemPage
import io.github.feluminais.reelcabin.ui.player.SleepTimerSheet
import io.github.feluminais.reelcabin.ui.player.TrackPicker
import io.github.feluminais.reelcabin.ui.player.UnlockLayer
import io.github.feluminais.reelcabin.ui.player.rememberPictureInPicture
import io.github.feluminais.reelcabin.ui.player.rememberPlayerLock
import io.github.feluminais.reelcabin.ui.player.rememberRotate
import io.github.feluminais.reelcabin.ui.player.rememberSleepTimer
import io.github.feluminais.reelcabin.ui.theme.PlayerTheme
import kotlinx.coroutines.delay
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds

private enum class PlayerSheet { Tracks, Chapters, Episodes, Sleep, Party }

/**
 * Full-screen built-in player with gesture controls, thumb-first overlay controls, bottom sheets for tracks/chapters/
 * episodes/sleep timer, and a compact watch-together status pill when in a room.
 */
@Composable
public fun PlayerScreen(
    state: PlayerScreenState,
    playback: PlayerState,
    output: VideoOutput?,
    actions: PlaybackActions,
    onPlayNext: (Int) -> Unit,
    onOpenElsewhere: (() -> Unit)?,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    tuning: PlaybackTuningActions = object : PlaybackTuningActions {},
    party: PartyOverlay? = null,
    gestures: Gestures = Gestures(),
) {
    val pip = rememberPictureInPicture(playback.playing, gestures.floatOnHome, actions::onPlayPause)
    val problem = state.problem
    if (problem != null) {
        PlayerProblemPage(problem, onBack, modifier)
        return
    }
    LaunchedEffect(gestures.subtitleScale) { tuning.onSubtitleScaleChange(gestures.subtitleScale) }
    PlayerBody(
        state = state,
        playback = playback,
        output = output,
        wiring = PlayerWiring(actions, tuning, Exits(onPlayNext, onOpenElsewhere, onBack, pip), party),
        gestures = gestures,
        modifier = modifier,
    )
}

/**
 * Locked, or another app in front: the film waits where it was. The small picture-in-picture window keeps the activity
 * started, so the film plays on in it, and closing that window stops the activity like any other way out.
 */
@Composable
internal fun PlayerInSight(player: PlayerViewModel) {
    val activity = LocalActivity.current
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) {
        if (activity?.isChangingConfigurations != true) player.onLeft()
    }
    LifecycleEventEffect(Lifecycle.Event.ON_START) { player.onShown() }
}

private class PlayerWiring(
    val actions: PlaybackActions,
    val tuning: PlaybackTuningActions,
    val exits: Exits,
    val party: PartyOverlay?,
)

@Composable
private fun PlayerBody(
    state: PlayerScreenState,
    playback: PlayerState,
    output: VideoOutput?,
    wiring: PlayerWiring,
    gestures: Gestures,
    modifier: Modifier = Modifier,
) {
    var controls by rememberSaveable { mutableStateOf(true) }
    var sheet by rememberSaveable { mutableStateOf<PlayerSheet?>(null) }
    var holdingOverlay by remember { mutableStateOf(false) }
    var interactionTick by remember { mutableIntStateOf(0) }
    var fitToastRes by remember { mutableStateOf<Int?>(null) }
    val lock = rememberPlayerLock(state.ended)
    val rotate = rememberRotate()
    val sleep = rememberSleepTimer(playback.playing, state.ended, onExpire = { if (playback.playing) wiring.actions.onPlayPause() })

    val canAutoHide = playback.playing && sheet == null && !holdingOverlay && state.holdingSpeed == null
    HideWhilePlaying(controls, canAutoHide, interactionTick, onHide = { controls = false })
    val shown = !lock.locked && (controls || state.ended)
    SystemBarsWithControls(shown)
    var covered by remember { mutableIntStateOf(0) }
    LaunchedEffect(output, shown, covered) { output?.coverBottom(if (shown) covered else 0) }

    PlayerTheme {
        Box(modifier.fillMaxSize().background(MaterialTheme.colorScheme.scrim)) {
            VideoSurface(
                output,
                keepScreenOn = playback.playing,
                Modifier.fillMaxSize().onGloballyPositioned { wiring.exits.pip.onBounds(it.boundsInWindow()) },
            )
            if (state.loading || playback.buffering) CircularProgressIndicator(Modifier.align(Alignment.Center))
            if (wiring.exits.pip.small) return@Box
            PlayerGestures(
                gestures = gestures,
                positionS = playback.positionS,
                durationS = playback.durationS,
                volumeBoost = state.volumeBoost,
                chapters = playback.chapters,
                holdingSpeed = state.holdingSpeed,
                callbacks = GestureCallbacks(
                    onTap = { if (lock.locked) lock.onTap() else controls = !controls },
                    onPlayPause = wiring.actions::onPlayPause,
                    onSkip = wiring.actions::onSkip,
                    onSeek = wiring.actions::onSeek,
                    onHoldSpeed = { active -> wiring.tuning.onHoldSpeed(active, gestures.holdSpeed) },
                    onVolumeBoost = wiring.tuning::onVolumeBoostChange,
                ),
                locked = lock.locked,
                inRoom = state.inRoom,
                canSteer = state.canSteer,
            )
            wiring.party?.takeIf { shouldShowFloatingPartyPill(shown, lock.locked, it) }?.let { party ->
                PartyStatusPill(
                    bar = party.bar,
                    onClick = { sheet = PlayerSheet.Party },
                    modifier = Modifier.align(Alignment.TopEnd).safeDrawingPadding().padding(12.dp),
                )
            }
            AnimatedVisibility(shown, enter = fadeIn(tween(FADE_IN_MS)), exit = fadeOut(tween(FADE_OUT_MS))) {
                PlayerControls(
                    state = state,
                    playback = playback,
                    actions = wiring.actions,
                    menu = playerMenuOf(wiring, gestures, lock, rotate, sleep, onSheet = { sheet = it }),
                    callbacks = ControlsCallbacks(
                        onPlayNext = wiring.exits.onPlayNext,
                        onBack = wiring.exits.onBack,
                        onBottomCover = { covered = it },
                        onInteract = { interactionTick++ },
                        onHoldOpenChange = { holdingOverlay = it },
                        onFitToast = { fitToastRes = it },
                        partyBar = wiring.party?.bar,
                        onPartyClick = { sheet = PlayerSheet.Party },
                    ),
                    modifier = Modifier.fillMaxSize(),
                )
            }
            FitToast(fitToastRes, onExpire = { fitToastRes = null }, Modifier.align(Alignment.Center).padding(top = 128.dp))
            UnlockLayer(lock, onUnlock = { controls = true })
            PlayerActiveSheet(sheet, state, playback, wiring, sleep, onDismiss = { sheet = null })
        }
    }
}

private fun playerMenuOf(
    wiring: PlayerWiring,
    gestures: Gestures,
    lock: io.github.feluminais.reelcabin.ui.player.PlayerLock,
    rotate: () -> Unit,
    sleep: io.github.feluminais.reelcabin.ui.player.SleepTimerState,
    onSheet: (PlayerSheet) -> Unit,
): PlayerMenu = PlayerMenu(
    onTracks = { onSheet(PlayerSheet.Tracks) },
    onEpisodes = { onSheet(PlayerSheet.Episodes) },
    onChapters = { onSheet(PlayerSheet.Chapters) },
    onSleepTimer = { onSheet(PlayerSheet.Sleep) },
    onOpenElsewhere = wiring.exits.onOpenElsewhere,
    onLock = lock::lock,
    onRotate = rotate,
    skipSeconds = gestures.skipSeconds,
    chaptersEnabled = gestures.chapters,
    sleepRemainingMin = sleep.remainingMinutes,
    onPictureInPicture = wiring.exits.pip.enter,
)

private fun shouldShowFloatingPartyPill(shown: Boolean, locked: Boolean, party: PartyOverlay?): Boolean {
    if (shown || locked || party == null) return false
    val bar = party.bar
    return !bar.playing || bar.line != null || bar.showStart
}

@Composable
private fun PlayerActiveSheet(
    sheet: PlayerSheet?,
    state: PlayerScreenState,
    playback: PlayerState,
    wiring: PlayerWiring,
    sleep: io.github.feluminais.reelcabin.ui.player.SleepTimerState,
    onDismiss: () -> Unit,
) {
    when (sheet) {
        PlayerSheet.Tracks -> TrackPicker(
            playback.tracks,
            state,
            wiring.actions::onAudioPicked,
            wiring.actions::onSubtitlePicked,
            wiring.tuning,
            onDismiss,
        )
        PlayerSheet.Chapters ->
            ChaptersSheet(playback.chapters, playback.positionS, wiring.actions::onSeek, onDismiss, canSeek = state.canSteer)
        PlayerSheet.Episodes -> EpisodesSheet(state.episodes, state.currentFileId, wiring.exits.onPlayNext, onDismiss)
        PlayerSheet.Sleep -> SleepTimerSheet(sleep.mode, sleep::select, onDismiss)
        PlayerSheet.Party -> wiring.party?.let { PartyDetailsSheet(it.bar, playback, it.actions, onDismiss) }
        null -> Unit
    }
}

/** The fit just picked, shown for a moment. [onExpire] clears it. */
@Composable
private fun FitToast(labelRes: Int?, onExpire: () -> Unit, modifier: Modifier = Modifier) {
    val expire by rememberUpdatedState(onExpire)
    LaunchedEffect(labelRes) {
        if (labelRes != null) {
            delay(FIT_TOAST_MS.milliseconds)
            expire()
        }
    }
    var last by remember { mutableStateOf(labelRes) }
    if (labelRes != null) last = labelRes
    AnimatedVisibility(labelRes != null, modifier, enter = fadeIn(), exit = fadeOut()) {
        val res = last ?: return@AnimatedVisibility
        val toastShape = RoundedCornerShape(8.dp)
        Text(
            stringResource(res),
            style = MaterialTheme.typography.labelLarge,
            color = Color.White,
            modifier = Modifier
                .clip(toastShape)
                .background(Color.Black.copy(alpha = 0.72f))
                .border(1.dp, Color.White.copy(alpha = 0.16f), toastShape)
                .padding(horizontal = 14.dp, vertical = 8.dp),
        )
    }
}

/** Hides the controls after a few seconds of playing with no interaction or open overlay. */
@Composable
private fun HideWhilePlaying(shown: Boolean, playing: Boolean, interactionTick: Int, onHide: () -> Unit) {
    val hide by rememberUpdatedState(onHide)
    LaunchedEffect(shown, playing, interactionTick) {
        if (shown && playing) {
            delay(HIDE_CONTROLS_AFTER)
            hide()
        }
    }
}

private class Exits(
    val onPlayNext: (Int) -> Unit,
    val onOpenElsewhere: (() -> Unit)?,
    val onBack: () -> Unit,
    val pip: PictureInPicture,
)

@Composable
private fun VideoSurface(output: VideoOutput?, keepScreenOn: Boolean, modifier: Modifier = Modifier) {
    AndroidView(
        factory = { context ->
            SurfaceView(context).apply {
                holder.addCallback(
                    object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) {
                            output?.attach(holder.surface)
                        }

                        override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                            output?.resize(width, height)
                        }

                        override fun surfaceDestroyed(holder: SurfaceHolder) {
                            output?.detach()
                        }
                    },
                )
            }
        },
        modifier = modifier,
        update = { it.keepScreenOn = keepScreenOn },
    )
}

/**
 * The phone's status and navigation bars come and go with the controls, as in VLC: a tap shows both, and they hide
 * again with the controls. A swipe from the edge still shows them for a moment while the controls are hidden.
 */
@Composable
private fun SystemBarsWithControls(shown: Boolean) {
    val window = LocalActivity.current?.window ?: return
    val controller = remember(window) { WindowCompat.getInsetsController(window, window.decorView) }
    DisposableEffect(controller) {
        controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        onDispose { controller.show(WindowInsetsCompat.Type.systemBars()) }
    }
    LaunchedEffect(controller, shown) {
        if (shown) controller.show(WindowInsetsCompat.Type.systemBars()) else controller.hide(WindowInsetsCompat.Type.systemBars())
    }
}

private val HIDE_CONTROLS_AFTER = 3.seconds
private const val FADE_IN_MS = 150
private const val FADE_OUT_MS = 300
private const val FIT_TOAST_MS = 900L
