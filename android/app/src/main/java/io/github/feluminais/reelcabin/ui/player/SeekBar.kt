package io.github.feluminais.reelcabin.ui.player

import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.layout
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.library.timeText
import io.github.feluminais.reelcabin.player.Chapter
import kotlin.math.roundToInt

/**
 * Where the film is, and where a finger takes it: a thin line at rest, lit in the accent up to the knob. While a finger
 * is on it the line thickens, the knob grows and the time (and chapter, when enabled) shows above the knob. The seek
 * goes when the finger lifts. A tap seeks to where it lands. Without [canSeek] it only shows the place, with no knob.
 */
@Composable
internal fun SeekBar(
    positionS: Double,
    durationS: Double,
    onSeek: (Double) -> Unit,
    modifier: Modifier = Modifier,
    canSeek: Boolean = true,
    chapters: List<Chapter> = emptyList(),
    chaptersEnabled: Boolean = false,
    onScrubbingChange: (Boolean) -> Unit = {},
) {
    var dragS by remember { mutableStateOf<Double?>(null) }
    val seek by rememberUpdatedState(onSeek)
    val onScrub by rememberUpdatedState(onScrubbingChange)
    val enabled = canSeek && durationS > 0
    val shownS = dragS ?: positionS.coerceIn(0.0, durationS.coerceAtLeast(0.0))
    val fraction = if (durationS > 0) (shownS / durationS).toFloat().coerceIn(0f, 1f) else 0f
    val active = dragS != null
    val thickness by animateDpAsState(if (active) TRACK_ACTIVE else TRACK_REST, label = "seek track")
    val knob by animateDpAsState(if (active) KNOB_ACTIVE else KNOB_REST, label = "seek knob")
    val accent = MaterialTheme.colorScheme.primary
    val time = timeText(shownS)
    val activeChapter = if (chaptersEnabled && chapters.size > 1) chapterAt(chapters, shownS)?.title else null

    Box(
        modifier
            .fillMaxWidth()
            .height(TOUCH_HEIGHT)
            .semantics {
                progressBarRangeInfo = ProgressBarRangeInfo(shownS.toFloat(), 0f..durationS.toFloat().coerceAtLeast(1f))
                stateDescription = time
                if (enabled) {
                    setProgress { seconds ->
                        seek(seconds.toDouble())
                        true
                    }
                }
            }
            .seekGestures(enabled, durationS, onDragStart = {
                onScrub(true)
                dragS = it
            }, onDrag = { dragS = it }, onDragEnd = {
                dragS?.let(seek)
                dragS = null
                onScrub(false)
            }, onDragCancel = {
                dragS = null
                onScrub(false)
            }, onTap = seek),
    ) {
        SeekCanvas(
            fraction = fraction,
            enabled = enabled,
            durationS = durationS,
            chapters = if (chaptersEnabled) chapters else emptyList(),
            thickness = thickness,
            knob = knob,
            accent = accent,
        )
        if (active) TimeBubble(time, activeChapter, fraction)
    }
}

private fun Modifier.seekGestures(
    enabled: Boolean,
    durationS: Double,
    onDragStart: (Double) -> Unit,
    onDrag: (Double) -> Unit,
    onDragEnd: () -> Unit,
    onDragCancel: () -> Unit,
    onTap: (Double) -> Unit,
): Modifier = this
    .pointerInput(enabled, durationS) {
        if (!enabled) return@pointerInput
        fun at(x: Float): Double = alongTrack(x, size.width, KNOB_ACTIVE.toPx() / 2) * durationS
        detectHorizontalDragGestures(
            onDragStart = { onDragStart(at(it.x)) },
            onDragEnd = onDragEnd,
            onDragCancel = onDragCancel,
            onHorizontalDrag = { change, _ ->
                change.consume()
                onDrag(at(change.position.x))
            },
        )
    }
    .pointerInput(enabled, durationS) {
        if (!enabled) return@pointerInput
        detectTapGestures { onTap(alongTrack(it.x, size.width, KNOB_ACTIVE.toPx() / 2) * durationS) }
    }

@Composable
private fun SeekCanvas(
    fraction: Float,
    enabled: Boolean,
    durationS: Double,
    chapters: List<Chapter>,
    thickness: androidx.compose.ui.unit.Dp,
    knob: androidx.compose.ui.unit.Dp,
    accent: Color,
) {
    Canvas(Modifier.fillMaxSize()) {
        val inset = KNOB_ACTIVE.toPx() / 2
        val span = (size.width - 2 * inset).coerceAtLeast(0f)
        val y = size.height / 2
        val start = Offset(inset, y)
        val head = Offset(inset + span * fraction, y)
        val stroke = thickness.toPx()
        drawLine(Color.White.copy(alpha = TRACK_ALPHA), start, Offset(size.width - inset, y), stroke, StrokeCap.Round)
        if (head.x > start.x) {
            drawLine(accent.copy(alpha = GLOW_ALPHA), start, head, stroke * GLOW_WIDTH, StrokeCap.Round)
            val fill = Brush.horizontalGradient(listOf(accent.copy(alpha = FILL_START_ALPHA), accent), start.x, head.x)
            drawLine(fill, start, head, stroke, StrokeCap.Round)
        }
        if (durationS > 0 && chapters.size > 1) {
            val tickHalf = stroke * 0.85f
            chapters.drop(1).forEach { chapter ->
                val pos = (chapter.timeS / durationS).toFloat().coerceIn(0f, 1f)
                val x = inset + span * pos
                drawLine(Color.Black.copy(alpha = TICK_ALPHA), Offset(x, y - tickHalf), Offset(x, y + tickHalf), TICK_WIDTH.toPx())
            }
        }
        if (enabled) {
            drawCircle(accent.copy(alpha = HALO_ALPHA), radius = knob.toPx(), center = head)
            drawCircle(Color.White, radius = knob.toPx() / 2, center = head)
        }
    }
}

private fun alongTrack(x: Float, width: Int, inset: Float): Double = ((x - inset) / (width - 2 * inset)).coerceIn(0f, 1f).toDouble()

@Composable
private fun TimeBubble(time: String, chapterTitle: String?, fraction: Float) {
    Column(
        horizontalAlignment = Alignment.CenterHorizontally,
        modifier = Modifier
            .layout { measurable, constraints ->
                val bubble = measurable.measure(constraints.copy(minWidth = 0, minHeight = 0))
                val inset = KNOB_ACTIVE.toPx() / 2
                val knobX = inset + (constraints.maxWidth - 2 * inset) * fraction
                val x = (knobX - bubble.width / 2f).roundToInt()
                    .coerceIn(0, (constraints.maxWidth - bubble.width).coerceAtLeast(0))
                layout(constraints.maxWidth, constraints.maxHeight) {
                    bubble.place(x, -bubble.height - BUBBLE_GAP.roundToPx())
                }
            }
            .clip(RoundedCornerShape(BUBBLE_CORNER))
            .background(Color.Black.copy(alpha = BUBBLE_SHADE))
            .border(1.dp, Color.White.copy(alpha = BUBBLE_BORDER_ALPHA), RoundedCornerShape(BUBBLE_CORNER))
            .padding(horizontal = 10.dp, vertical = 4.dp),
    ) {
        if (chapterTitle != null) {
            Text(
                chapterTitle,
                style = MaterialTheme.typography.labelSmall,
                color = Color.White.copy(alpha = 0.85f),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Text(time, style = MaterialTheme.typography.labelLarge, color = Color.White)
    }
}

private val TOUCH_HEIGHT = 48.dp
private val TRACK_REST = 4.dp
private val TRACK_ACTIVE = 8.dp
private val KNOB_REST = 12.dp
private val KNOB_ACTIVE = 18.dp
private val TICK_WIDTH = 2.dp
private val BUBBLE_GAP = 6.dp
private val BUBBLE_CORNER = 6.dp
private const val BUBBLE_BORDER_ALPHA = 0.16f
private const val TRACK_ALPHA = 0.25f
private const val GLOW_ALPHA = 0.25f
private const val GLOW_WIDTH = 3f
private const val FILL_START_ALPHA = 0.55f
private const val HALO_ALPHA = 0.3f
private const val TICK_ALPHA = 0.75f
private const val BUBBLE_SHADE = 0.75f
