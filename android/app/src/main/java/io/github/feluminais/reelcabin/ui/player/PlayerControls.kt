package io.github.feluminais.reelcabin.ui.player

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBarsIgnoringVisibility
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.List
import androidx.compose.material.icons.automirrored.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Bedtime
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.MoreHoriz
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PictureInPictureAlt
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.ScreenRotation
import androidx.compose.material.icons.rounded.SkipNext
import androidx.compose.material.icons.rounded.SkipPrevious
import androidx.compose.material.icons.rounded.Subtitles
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.layout.findRootCoordinates
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.timeText
import io.github.feluminais.reelcabin.player.Chapter
import io.github.feluminais.reelcabin.player.PlaybackActions
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.ui.library.BackButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import kotlin.math.roundToInt

/**
 * Ergonomic thumb-first player controls:
 * - Top gradient bar: Back, title/episode, watch-together pill, sleep badge, PiP, and More menu.
 * - Center transport: tight circular Skip / Play-Pause / Skip cluster.
 * - Bottom gradient bar: optional chapter bar + early Next episode, seek bar with tappable remaining time,
 *   and bottom thumb row (Lock, Tracks, Speed, Episodes on left; Fit, Rotate on right).
 */
@Composable
internal fun PlayerControls(
    state: PlayerScreenState,
    playback: PlayerState,
    actions: PlaybackActions,
    menu: PlayerMenu,
    callbacks: ControlsCallbacks,
    modifier: Modifier = Modifier,
) {
    var episodesFit by remember { mutableStateOf(true) }

    CompositionLocalProvider(LocalContentColor provides Color.White) {
        Box(modifier.fillMaxSize()) {
            TopGradientBar(
                state = state,
                menu = menu,
                callbacks = callbacks,
                episodesInMenu = !episodesFit,
                modifier = Modifier.align(Alignment.TopCenter),
            )
            if (!state.loading) {
                CenterTransport(
                    playing = playback.playing,
                    enabled = state.canSteer,
                    skipSeconds = menu.skipSeconds,
                    onSkipBack = {
                        callbacks.onInteract()
                        actions.onSkip(-menu.skipSeconds.toDouble())
                    },
                    onPlayPause = {
                        callbacks.onInteract()
                        actions.onPlayPause()
                    },
                    onSkipForward = {
                        callbacks.onInteract()
                        actions.onSkip(menu.skipSeconds.toDouble())
                    },
                    modifier = Modifier.align(MiddleAbove(with(LocalDensity.current) { BOTTOM_ROWS.roundToPx() })),
                )
            }
            BottomGradientBar(
                state = state,
                playback = playback,
                actions = actions,
                menu = menu,
                callbacks = callbacks,
                onEpisodesFit = { episodesFit = it },
                modifier = Modifier.align(Alignment.BottomCenter),
            )
        }
    }
}

@Composable
private fun TopGradientBar(
    state: PlayerScreenState,
    menu: PlayerMenu,
    callbacks: ControlsCallbacks,
    episodesInMenu: Boolean,
    modifier: Modifier = Modifier,
) {
    Box(
        modifier
            .fillMaxWidth()
            .background(Brush.verticalGradient(listOf(Color.Black.copy(alpha = TOP_SCRIM), Color.Transparent)))
            .onSizeChanged { callbacks.onTopCover(it.height) },
    ) {
        Row(
            Modifier
                .fillMaxWidth()
                .clearOfSystemBars()
                .padding(horizontal = 8.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            BackButton(callbacks.onBack)
            Column(Modifier.weight(1f)) {
                Text(state.title, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                state.episode?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = Color.White.copy(alpha = 0.8f)) }
            }
            callbacks.party?.let { party ->
                PartyStatusPill(
                    party.bar,
                    onClick = {
                        callbacks.onInteract()
                        party.onClick()
                    },
                    unread = party.unread,
                )
            }
            menu.sleepRemainingMin?.let { mins ->
                SleepBadge(
                    minutes = mins,
                    onClick = {
                        callbacks.onInteract()
                        menu.onSleepTimer()
                    },
                )
            }
            menu.onPictureInPicture?.let { small ->
                IconButton(
                    onClick = {
                        callbacks.onInteract()
                        small()
                    },
                ) {
                    Icon(Icons.Rounded.PictureInPictureAlt, contentDescription = stringResource(R.string.player_picture_in_picture))
                }
            }
            MoreMenuButton(
                loading = state.loading,
                menu = menu,
                onEpisodes = menu.onEpisodes.takeIf { episodesInMenu && state.offersEpisodes },
                onMenuOpenChange = callbacks.onHoldOpenChange,
            )
        }
    }
}

@Composable
private fun MoreMenuButton(loading: Boolean, menu: PlayerMenu, onEpisodes: (() -> Unit)?, onMenuOpenChange: (Boolean) -> Unit) {
    var moreOpen by remember { mutableStateOf(false) }
    val setMore: (Boolean) -> Unit = { open ->
        moreOpen = open
        onMenuOpenChange(open)
    }
    Box {
        IconButton(onClick = { setMore(true) }) {
            Icon(Icons.Rounded.MoreHoriz, contentDescription = stringResource(R.string.player_more))
        }
        ReelCabinDropdownMenu(expanded = moreOpen, onDismissRequest = { setMore(false) }) {
            onEpisodes?.let { open ->
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.player_episodes)) },
                    leadingIcon = { Icon(Icons.AutoMirrored.Rounded.List, contentDescription = null) },
                    onClick = {
                        setMore(false)
                        open()
                    },
                )
            }
            DropdownMenuItem(
                text = { Text(stringResource(R.string.player_sleep_timer)) },
                leadingIcon = { Icon(Icons.Rounded.Bedtime, contentDescription = null) },
                onClick = {
                    setMore(false)
                    menu.onSleepTimer()
                },
            )
            menu.onOpenElsewhere?.let { open ->
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.external_open)) },
                    leadingIcon = { Icon(Icons.AutoMirrored.Rounded.OpenInNew, contentDescription = null) },
                    enabled = !loading,
                    onClick = {
                        setMore(false)
                        open()
                    },
                )
            }
        }
    }
}

@Composable
private fun SleepBadge(minutes: Int, onClick: () -> Unit) {
    val label = if (minutes > 0) {
        stringResource(R.string.player_sleep_remaining, minutes)
    } else {
        stringResource(R.string.player_sleep_end_of_episode)
    }
    val shape = RoundedCornerShape(8.dp)
    Row(
        Modifier
            .clip(shape)
            .background(Color.Black.copy(alpha = 0.55f))
            .border(1.dp, Color.White.copy(alpha = OVERLAY_BORDER_ALPHA), shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.spacedBy(4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(Icons.Rounded.Bedtime, contentDescription = null, modifier = Modifier.size(16.dp))
        Text(label, style = MaterialTheme.typography.labelSmall)
    }
}

/** The middle of the screen, or a little above it on a short one, where [bottomPx] of rows at the bottom reach that far. */
private class MiddleAbove(private val bottomPx: Int) : Alignment {
    override fun align(size: IntSize, space: IntSize, layoutDirection: LayoutDirection): IntOffset {
        val below = space.height - size.height
        return IntOffset((space.width - size.width) / 2, minOf(below / 2, below - bottomPx).coerceAtLeast(0))
    }
}

@Composable
private fun CenterTransport(
    playing: Boolean,
    enabled: Boolean,
    skipSeconds: Int,
    onSkipBack: () -> Unit,
    onPlayPause: () -> Unit,
    onSkipForward: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier,
        horizontalArrangement = Arrangement.spacedBy(MIDDLE_GAP),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        SkipButton(skipSeconds, forward = false, onClick = onSkipBack, enabled = enabled)
        IconButton(
            onClick = onPlayPause,
            enabled = enabled,
            modifier = Modifier
                .size(PLAY_BUTTON)
                .clip(CircleShape)
                .background(Color.Black.copy(alpha = PLAY_BACKDROP))
                .border(1.dp, Color.White.copy(alpha = PLAY_RING_ALPHA), CircleShape),
        ) {
            Icon(
                if (playing) Icons.Rounded.Pause else Icons.Rounded.PlayArrow,
                contentDescription = stringResource(if (playing) R.string.player_pause else R.string.player_play),
                modifier = Modifier.size(PLAY_ICON),
            )
        }
        SkipButton(skipSeconds, forward = true, onClick = onSkipForward, enabled = enabled)
    }
}

@Composable
private fun BottomGradientBar(
    state: PlayerScreenState,
    playback: PlayerState,
    actions: PlaybackActions,
    menu: PlayerMenu,
    callbacks: ControlsCallbacks,
    onEpisodesFit: (Boolean) -> Unit,
    modifier: Modifier = Modifier,
) {
    var showRemaining by rememberSaveable { mutableStateOf(false) }
    Box(
        modifier
            .fillMaxWidth()
            .background(Brush.verticalGradient(listOf(Color.Transparent, Color.Black.copy(alpha = BOTTOM_SCRIM))))
            .onGloballyPositioned { strip ->
                val bottom = strip.findRootCoordinates().size.height
                callbacks.onBottomCover((bottom - strip.positionInRoot().y).roundToInt().coerceAtLeast(0))
            },
    ) {
        Column(
            Modifier
                .fillMaxWidth()
                .clearOfSystemBars()
                .padding(horizontal = 12.dp, vertical = 6.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            AboveSeek(state, playback, actions, menu, callbacks)
            SeekRow(
                playback = playback,
                canSeek = state.canSteer,
                chaptersEnabled = menu.chaptersEnabled,
                showRemaining = showRemaining,
                onToggleRemaining = {
                    callbacks.onInteract()
                    showRemaining = !showRemaining
                },
                onSeek = { target ->
                    callbacks.onInteract()
                    actions.onSeek(target)
                },
                onScrubbingChange = callbacks.onHoldOpenChange,
            )
            BottomActionsRow(
                state = state,
                actions = actions,
                menu = menu,
                callbacks = callbacks,
                onEpisodesFit = onEpisodesFit,
            )
        }
    }
}

/** The chapter that plays, when the film ends and, near the end, the next episode. */
@Composable
private fun AboveSeek(
    state: PlayerScreenState,
    playback: PlayerState,
    actions: PlaybackActions,
    menu: PlayerMenu,
    callbacks: ControlsCallbacks,
) {
    val showChapters = menu.chaptersEnabled && playback.chapters.size > 1
    val showNext = shouldShowNextEpisode(state, playback)
    AboveSeekRow(
        chapters = {
            if (showChapters) {
                ChapterChip(
                    chapters = playback.chapters,
                    positionS = playback.positionS,
                    canSeek = state.canSteer,
                    onSeek = { target ->
                        callbacks.onInteract()
                        actions.onSeek(target)
                    },
                    onOpenList = {
                        callbacks.onInteract()
                        menu.onChapters()
                    },
                )
            }
        },
        end = {
            if (!state.loading && !state.ended) {
                EndsAt(
                    playback = playback,
                    speed = state.holdingSpeed ?: state.speed,
                    creditsStartS = state.creditsStartS,
                    skipCredits = menu.endSkipsCredits,
                    onSkipCreditsChange = { skip ->
                        callbacks.onInteract()
                        menu.onEndSkipsCreditsChange(skip)
                    },
                )
            }
        },
        next = {
            state.nextFileId?.takeIf { showNext }?.let { next ->
                ReelCabinButton(onClick = { callbacks.onPlayNext(next) }) { Text(stringResource(R.string.player_next)) }
            }
        },
    )
}

/**
 * [chapters] at the left, over the start of the seek bar, and [end] at the right, over the film's length. [next] stands
 * beside [end] where the chapters keep enough room for their names, and above it otherwise.
 */
@Composable
private fun AboveSeekRow(chapters: @Composable () -> Unit, end: @Composable () -> Unit, next: @Composable () -> Unit) {
    Layout(contents = listOf(chapters, end, next), modifier = Modifier.fillMaxWidth()) { (left, right, button), constraints ->
        val gap = ABOVE_SEEK_GAP.roundToPx()
        val loose = constraints.copy(minWidth = 0, minHeight = 0)
        val time = right.firstOrNull()?.measure(loose)
        val offer = button.firstOrNull()?.measure(loose)
        val timeWidth = time?.let { it.width + gap } ?: 0
        val offerWidth = offer?.let { it.width + gap } ?: 0
        val oneRow = offer == null || constraints.maxWidth - timeWidth - offerWidth >= CHAPTER_ROOM.roundToPx() || left.isEmpty()
        val room = constraints.maxWidth - timeWidth - if (oneRow) offerWidth else 0
        val chip = left.firstOrNull()?.measure(loose.copy(maxWidth = room.coerceAtLeast(0)))
        val above = if (offer == null || oneRow) 0 else offer.height + gap
        val row = maxOf(chip?.height ?: 0, time?.height ?: 0, if (oneRow) offer?.height ?: 0 else 0)
        layout(constraints.maxWidth, above + row) {
            chip?.placeRelative(0, above + (row - chip.height) / 2)
            time?.placeRelative(constraints.maxWidth - time.width, above + (row - time.height) / 2)
            if (oneRow) {
                offer?.placeRelative(constraints.maxWidth - timeWidth - offer.width, (row - offer.height) / 2)
            } else {
                offer.placeRelative(constraints.maxWidth - offer.width, 0)
            }
        }
    }
}

@Composable
private fun ChapterChip(
    chapters: List<Chapter>,
    positionS: Double,
    canSeek: Boolean,
    onSeek: (Double) -> Unit,
    onOpenList: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val index = chapterIndexAt(chapters, positionS)
    val label = chapters.getOrNull(index)?.title
        ?: stringResource(R.string.player_chapter_number, (index + 1).coerceAtLeast(1))
    val prev = previousChapterTimeS(chapters, positionS)
    val next = nextChapterTimeS(chapters, positionS)
    val chipShape = RoundedCornerShape(8.dp)
    Row(
        modifier
            .clip(chipShape)
            .background(Color.Black.copy(alpha = 0.55f))
            .border(1.dp, Color.White.copy(alpha = OVERLAY_BORDER_ALPHA), chipShape),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        IconButton(onClick = { prev?.let(onSeek) }, enabled = canSeek && prev != null, modifier = Modifier.size(40.dp)) {
            Icon(
                Icons.Rounded.SkipPrevious,
                contentDescription = stringResource(R.string.player_chapter_prev),
                modifier = Modifier.size(20.dp),
            )
        }
        Text(
            label,
            style = MaterialTheme.typography.labelMedium,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier
                .clickable(onClick = onOpenList)
                .padding(horizontal = 6.dp, vertical = 8.dp),
        )
        IconButton(onClick = { next?.let(onSeek) }, enabled = canSeek && next != null, modifier = Modifier.size(40.dp)) {
            Icon(Icons.Rounded.SkipNext, contentDescription = stringResource(R.string.player_chapter_next), modifier = Modifier.size(20.dp))
        }
    }
}

@Composable
private fun SeekRow(
    playback: PlayerState,
    canSeek: Boolean,
    chaptersEnabled: Boolean,
    showRemaining: Boolean,
    onToggleRemaining: () -> Unit,
    onSeek: (Double) -> Unit,
    onScrubbingChange: (Boolean) -> Unit,
) {
    val remainingS = (playback.durationS - playback.positionS).coerceAtLeast(0.0)
    val rightText = if (showRemaining && playback.durationS > 0.0) {
        stringResource(R.string.player_remaining_time, timeText(remainingS))
    } else {
        timeText(playback.durationS)
    }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        TimeLabel(timeText(playback.positionS))
        SeekBar(
            positionS = playback.positionS,
            durationS = playback.durationS,
            onSeek = onSeek,
            canSeek = canSeek,
            chapters = playback.chapters,
            chaptersEnabled = chaptersEnabled,
            onScrubbingChange = onScrubbingChange,
            modifier = Modifier.weight(1f),
        )
        Box(
            Modifier
                .heightIn(min = 48.dp)
                .clip(RoundedCornerShape(8.dp))
                .clickable(onClick = onToggleRemaining)
                .padding(horizontal = 4.dp),
            contentAlignment = Alignment.Center,
        ) {
            TimeLabel(rightText)
        }
    }
}

@Composable
private fun BottomActionsRow(
    state: PlayerScreenState,
    actions: PlaybackActions,
    menu: PlayerMenu,
    callbacks: ControlsCallbacks,
    onEpisodesFit: (Boolean) -> Unit,
) {
    val press: (() -> Unit) -> Unit = { action ->
        callbacks.onInteract()
        action()
    }
    RowWithSpare(
        onSpareFits = onEpisodesFit,
        start = {
            IconButton(onClick = menu.onLock) {
                Icon(Icons.Rounded.Lock, contentDescription = stringResource(R.string.player_lock))
            }
            IconButton(onClick = { press(menu.onTracks) }) {
                Icon(Icons.Rounded.Subtitles, contentDescription = stringResource(R.string.player_tracks))
            }
            if (!state.inRoom) {
                SpeedButton(
                    speed = state.speed,
                    onPick = { picked -> press { actions.onSpeedPicked(picked) } },
                    onMenuOpenChange = callbacks.onHoldOpenChange,
                )
            }
        },
        spare = {
            if (state.offersEpisodes) {
                IconButton(onClick = { press(menu.onEpisodes) }) {
                    Icon(Icons.AutoMirrored.Rounded.List, contentDescription = stringResource(R.string.player_episodes))
                }
            }
        },
        end = {
            state.quality?.let { quality -> QualityButton(quality.height, onClick = { press(menu.onQuality) }) }
            FitButton(
                fit = state.fit,
                onPick = { picked ->
                    press { actions.onFitPicked(picked) }
                    callbacks.onFitToast(fitLabelRes(picked))
                },
            )
            IconButton(onClick = { press(menu.onRotate) }) {
                Icon(Icons.Rounded.ScreenRotation, contentDescription = stringResource(R.string.player_rotate))
            }
        },
    )
}

/**
 * [start] and [end] at the two sides of a row, and [spare] after [start] where there is room for it too. [onSpareFits] hears
 * whether there is.
 */
@Composable
private fun RowWithSpare(
    onSpareFits: (Boolean) -> Unit,
    start: @Composable () -> Unit,
    spare: @Composable () -> Unit,
    end: @Composable () -> Unit,
) {
    val sides = listOf(start, spare, end).map { buttons ->
        @Composable {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(BUTTON_GAP)) { buttons() }
        }
    }
    Layout(contents = sides, modifier = Modifier.fillMaxWidth()) { (first, middle, last), constraints ->
        val gap = BUTTON_GAP.roundToPx()
        val right = last.single().measure(constraints.copy(minWidth = 0))
        val left = first.single().measure(constraints.copy(minWidth = 0, maxWidth = (constraints.maxWidth - right.width).coerceAtLeast(0)))
        val extra = middle.single().measure(constraints.copy(minWidth = 0))
        val fits = left.width + gap + extra.width + gap + right.width <= constraints.maxWidth
        onSpareFits(fits)
        val height = maxOf(left.height, extra.height, right.height)
        layout(constraints.maxWidth, height) {
            left.placeRelative(0, (height - left.height) / 2)
            if (fits) extra.placeRelative(left.width + gap, (height - extra.height) / 2)
            right.placeRelative(constraints.maxWidth - right.width, (height - right.height) / 2)
        }
    }
}

private val PlayerScreenState.offersEpisodes: Boolean get() = episodes.size > 1 && !inRoom

@Composable
private fun TimeLabel(text: String) {
    Text(text, style = MaterialTheme.typography.labelMedium.copy(fontFeatureSettings = "tnum"))
}

/**
 * Keeps the controls out from under the status bar, the navigation bar (buttons or gesture handle) and the camera
 * cutout. The bars show and hide with the controls, so the space is kept whether they are showing or not: the controls
 * stay put while the bars slide in and out.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Modifier.clearOfSystemBars(): Modifier =
    windowInsetsPadding(WindowInsets.systemBarsIgnoringVisibility.union(WindowInsets.displayCutout))

/** From where the closing credits start, or in the last [EARLY_NEXT_WINDOW_S] when that isn't known. */
internal fun shouldShowNextEpisode(state: PlayerScreenState, playback: PlayerState): Boolean {
    if (state.nextFileId == null || state.inRoom) return false
    if (state.ended) return true
    val dur = playback.durationS
    if (dur <= 0.0) return false
    return playback.positionS >= (state.creditsStartS?.takeIf { it < dur } ?: (dur - EARLY_NEXT_WINDOW_S))
}

private const val TOP_SCRIM = 0.65f
private const val BOTTOM_SCRIM = 0.78f
private const val PLAY_BACKDROP = 0.52f
private const val PLAY_RING_ALPHA = 0.22f
private const val OVERLAY_BORDER_ALPHA = 0.16f
private val PLAY_BUTTON = 64.dp
private val PLAY_ICON = 36.dp
private val MIDDLE_GAP = 20.dp

/** From the bottom of the screen to above the chapter and Next episode row, with large text. */
private val BOTTOM_ROWS = 161.dp
private val BUTTON_GAP = 4.dp
private val ABOVE_SEEK_GAP = 8.dp

// The two arrows of the chapter chip and a short name.
private val CHAPTER_ROOM = 180.dp
internal const val EARLY_NEXT_WINDOW_S = 90.0
