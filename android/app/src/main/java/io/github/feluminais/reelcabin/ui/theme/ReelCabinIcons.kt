package io.github.feluminais.reelcabin.ui.theme

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathBuilder
import androidx.compose.ui.graphics.vector.path
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlin.math.cos
import kotlin.math.sin

/**
 * The ReelCabin mark on its 160x136 canvas: a film reel in [reelColor] under a peaked roof in [roofColor].
 * Kept in step with AppMarkReel and AppMarkRoof in src/ReelCabin.Desktop/App.axaml.
 */
@Composable
internal fun ReelCabinMark(
    modifier: Modifier = Modifier,
    size: Dp = 28.dp,
    reelColor: Color = MaterialTheme.colorScheme.primary,
    roofColor: Color = MaterialTheme.colorScheme.onSurfaceVariant,
) {
    Canvas(modifier.size(width = size, height = size * MARK_ASPECT)) {
        val sx = this.size.width / MARK_WIDTH
        val sy = this.size.height / MARK_HEIGHT
        withTransform({ scale(sx, sy, Offset.Zero) }) {
            val reel = Path().apply {
                fillType = PathFillType.EvenOdd
                addOval(Rect(40f, 46f, 120f, 126f))
                // Five sprocket holes around the reel center (80, 86) at radius 22.
                for (i in 0 until HOLE_COUNT) {
                    val angle = Math.toRadians(-90.0 + i * HOLE_STEP_DEG)
                    val cx = 80f + (HOLE_RING_R * cos(angle)).toFloat()
                    val cy = 86f + (HOLE_RING_R * sin(angle)).toFloat()
                    addOval(Rect(cx - HOLE_R, cy - HOLE_R, cx + HOLE_R, cy + HOLE_R))
                }
                addOval(Rect(76f, 82f, 84f, 90f))
            }
            drawPath(reel, color = reelColor)
            val roof = Path().apply {
                moveTo(26f, 54f)
                lineTo(80f, 12f)
                lineTo(134f, 54f)
            }
            drawPath(
                roof,
                color = roofColor,
                style = Stroke(width = 12f, cap = StrokeCap.Round, join = StrokeJoin.Round),
            )
        }
    }
}

/** Stroke icons on a 20x20 grid (1.5 stroke, round caps and joins), kept in step with MainWindow.axaml and App.axaml. */
internal object ReelCabinIcons {
    val Home: ImageVector by lazy {
        strokeIcon("Home") {
            moveTo(3.5f, 9.2f)
            lineTo(10f, 3.8f)
            lineTo(16.5f, 9.2f)
            moveTo(5.2f, 8f)
            verticalLineTo(15.8f)
            quadTo(5.2f, 16.2f, 5.6f, 16.2f)
            horizontalLineTo(8.6f)
            verticalLineTo(11.8f)
            horizontalLineTo(11.4f)
            verticalLineTo(16.2f)
            horizontalLineTo(14.4f)
            quadTo(14.8f, 16.2f, 14.8f, 15.8f)
            verticalLineTo(8f)
        }
    }

    val Movies: ImageVector by lazy {
        strokeIcon("Movies") {
            moveTo(3.5f, 8f)
            horizontalLineTo(16.5f)
            verticalLineTo(14.8f)
            quadTo(16.5f, 16f, 15.3f, 16f)
            horizontalLineTo(4.7f)
            quadTo(3.5f, 16f, 3.5f, 14.8f)
            close()

            moveTo(3.5f, 8f)
            lineTo(2.8f, 5f)
            lineTo(15.5f, 2.3f)
            lineTo(16.2f, 5.3f)
            close()
            moveTo(6.8f, 4.15f)
            lineTo(9f, 6.83f)
            moveTo(11f, 3.26f)
            lineTo(13.2f, 5.94f)
            moveTo(7f, 12f)
            horizontalLineTo(13f)
        }
    }

    val Shows: ImageVector by lazy {
        strokeIcon("Shows") {
            roundedRect(3.5f, 7.3f, 14.5f, 16.5f, 1f)
            moveTo(7.2f, 9.7f)
            lineTo(11f, 11.9f)
            lineTo(7.2f, 14.1f)
            close()

            moveTo(6.7f, 3.8f)
            horizontalLineTo(16.8f)
            quadTo(17.8f, 3.8f, 17.8f, 4.8f)
            verticalLineTo(13.5f)
        }
    }

    val Downloads: ImageVector by lazy {
        strokeIcon("Downloads") {
            moveTo(10f, 3.5f)
            verticalLineTo(12.5f)
            moveTo(6.5f, 9f)
            lineTo(10f, 12.5f)
            lineTo(13.5f, 9f)
            moveTo(3.5f, 11.5f)
            verticalLineTo(15f)
            quadTo(3.5f, 16.5f, 5f, 16.5f)
            horizontalLineTo(15f)
            quadTo(16.5f, 16.5f, 16.5f, 15f)
            verticalLineTo(11.5f)
        }
    }

    val Settings: ImageVector by lazy {
        strokeIcon("Settings") {
            moveTo(3.5f, 6.5f)
            horizontalLineTo(16.5f)
            moveTo(3.5f, 13.5f)
            horizontalLineTo(16.5f)
            moveTo(7f, 4.5f)
            verticalLineTo(8.5f)
            moveTo(13f, 11.5f)
            verticalLineTo(15.5f)
        }
    }

    val Search: ImageVector by lazy {
        strokeIcon("Search") {
            circle(9f, 9f, 5.2f)
            moveTo(12.9f, 12.9f)
            lineTo(16.3f, 16.3f)
        }
    }

    val Show: ImageVector by lazy {
        strokeIcon("Show") {
            moveTo(2.5f, 10f)
            quadTo(10f, 2.5f, 17.5f, 10f)
            quadTo(10f, 17.5f, 2.5f, 10f)
            close()
            circle(10f, 10f, 2.25f)
        }
    }

    val Hide: ImageVector by lazy {
        strokeIcon("Hide") {
            moveTo(2.5f, 10f)
            quadTo(10f, 2.5f, 17.5f, 10f)
            quadTo(10f, 17.5f, 2.5f, 10f)
            close()
            circle(10f, 10f, 2.25f)
            moveTo(4f, 4f)
            lineTo(16f, 16f)
        }
    }

    val ChevronRight: ImageVector by lazy {
        strokeIcon("ChevronRight") {
            moveTo(7.5f, 5f)
            lineTo(12.5f, 10f)
            lineTo(7.5f, 15f)
        }
    }

    val CheckCircle: ImageVector by lazy {
        strokeIcon("CheckCircle") {
            circle(10f, 10f, 6.5f)
            moveTo(7f, 10.2f)
            lineTo(9f, 12.2f)
            lineTo(13f, 8f)
        }
    }
}

private fun strokeIcon(name: String, draw: PathBuilder.() -> Unit): ImageVector =
    ImageVector.Builder(
        name = name,
        defaultWidth = 20.dp,
        defaultHeight = 20.dp,
        viewportWidth = 20f,
        viewportHeight = 20f,
    ).apply {
        path(
            fill = null,
            stroke = SolidColor(Color.Black),
            strokeLineWidth = 1.5f,
            strokeLineCap = StrokeCap.Round,
            strokeLineJoin = StrokeJoin.Round,
            pathBuilder = draw,
        )
    }.build()

private fun PathBuilder.roundedRect(left: Float, top: Float, right: Float, bottom: Float, radius: Float) {
    moveTo(left + radius, top)
    horizontalLineTo(right - radius)
    quadTo(right, top, right, top + radius)
    verticalLineTo(bottom - radius)
    quadTo(right, bottom, right - radius, bottom)
    horizontalLineTo(left + radius)
    quadTo(left, bottom, left, bottom - radius)
    verticalLineTo(top + radius)
    quadTo(left, top, left + radius, top)
    close()
}

private fun PathBuilder.circle(cx: Float, cy: Float, r: Float) {
    moveTo(cx, cy - r)
    arcTo(r, r, 0f, isMoreThanHalf = true, isPositiveArc = false, cx, cy + r)
    arcTo(r, r, 0f, isMoreThanHalf = true, isPositiveArc = false, cx, cy - r)
    close()
}

private const val MARK_WIDTH = 160f
private const val MARK_HEIGHT = 136f
private const val MARK_ASPECT = MARK_HEIGHT / MARK_WIDTH
private const val HOLE_COUNT = 5
private const val HOLE_STEP_DEG = 72.0
private const val HOLE_RING_R = 22f
private const val HOLE_R = 8f
