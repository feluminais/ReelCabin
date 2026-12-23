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
import androidx.compose.ui.graphics.vector.addPathNodes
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

/**
 * Stroke icons on a 20x20 grid (1.5 stroke, round caps and joins), kept in step with the Icon resources in App.axaml:
 * one meaning, one picture on both apps.
 */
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

    val ChevronRight: ImageVector by lazy { strokeIcon("ChevronRight", "M8 4.5 L13.5 10 L8 15.5") }

    /** Back: the chevron the desktop's Back links draw (IconChevronLeft). */
    val Back: ImageVector by lazy { strokeIcon("Back", "M12 4.5 L6.5 10 L12 15.5") }

    val Filter: ImageVector by lazy { strokeIcon("Filter", "M3.5 5.75 H16.5 M6 9.75 H14 M8.5 13.75 H11.5") }

    val Close: ImageVector by lazy { strokeIcon("Close", "M5.5 5.5 L14.5 14.5 M14.5 5.5 L5.5 14.5") }

    val Sort: ImageVector by lazy {
        strokeIcon("Sort", "M6.5 15.5 V4.5 M3.5 7.5 L6.5 4.5 L9.5 7.5 M13.5 4.5 V15.5 M10.5 12.5 L13.5 15.5 L16.5 12.5")
    }

    val WatchTogether: ImageVector by lazy {
        strokeIcon(
            "WatchTogether",
            "M4.2 2.5 H15.8 Q17 2.5 17 3.7 V7.3 Q17 8.5 15.8 8.5 H4.2 Q3 8.5 3 7.3 V3.7 Q3 2.5 4.2 2.5 Z " +
                "M6.8 10.2 A1.8 1.8 0 1 0 6.8 13.8 A1.8 1.8 0 1 0 6.8 10.2 Z " +
                "M3.4 17.8 C3.4 15.4 4.9 14.6 6.8 14.6 C8.3 14.6 9.4 15.1 10 16.2 " +
                "M13.2 10.2 A1.8 1.8 0 1 0 13.2 13.8 A1.8 1.8 0 1 0 13.2 10.2 Z " +
                "M10 16.2 C10.6 15.1 11.7 14.6 13.2 14.6 C15.1 14.6 16.6 15.4 16.6 17.8",
        )
    }

    val AddToCollection: ImageVector by lazy {
        strokeIcon("AddToCollection", "$COLLECTIONS M10 9.5 V13.5 M8 11.5 H12")
    }

    /** A file on the phone: the Downloads tray with a tick in place of the arrow. */
    val Downloaded: ImageVector by lazy {
        strokeIcon(
            "Downloaded",
            "M6.6 7.6 L9 10 L13.6 5.2 M3.5 11.5 V15 Q3.5 16.5 5 16.5 H15 Q16.5 16.5 16.5 15 V11.5",
        )
    }

    /** Resume: an open ring around a small play mark (IconResumeArc and IconResumePlay). */
    val Resume: ImageVector by lazy {
        ImageVector.Builder(
            name = "Resume",
            defaultWidth = 20.dp,
            defaultHeight = 20.dp,
            viewportWidth = 20f,
            viewportHeight = 20f,
        ).apply {
            addPath(
                addPathNodes("M10 16 A6 6 0 1 1 15.6 7.9"),
                fill = null,
                stroke = SolidColor(Color.Black),
                strokeLineWidth = 1.6f,
                strokeLineCap = StrokeCap.Round,
                strokeLineJoin = StrokeJoin.Round,
            )
            addPath(
                addPathNodes("M8.9 7.8 Q8.5 7.5 8.5 8 V12 Q8.5 12.5 8.9 12.2 L12.5 10.2 Q12.9 10 12.5 9.8 Z"),
                fill = SolidColor(Color.Black),
            )
        }.build()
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

private fun strokeIcon(name: String, pathData: String): ImageVector =
    ImageVector.Builder(
        name = name,
        defaultWidth = 20.dp,
        defaultHeight = 20.dp,
        viewportWidth = 20f,
        viewportHeight = 20f,
    ).apply {
        addPath(
            addPathNodes(pathData),
            fill = null,
            stroke = SolidColor(Color.Black),
            strokeLineWidth = 1.5f,
            strokeLineCap = StrokeCap.Round,
            strokeLineJoin = StrokeJoin.Round,
        )
    }.build()

// IconCollections in App.axaml: a frame with two shorter lines stacked above it.
private const val COLLECTIONS =
    "M4 7 H16 Q16.5 7 16.5 7.5 V15.5 Q16.5 16 16 16 H4 Q3.5 16 3.5 15.5 V7.5 Q3.5 7 4 7 Z M5.5 4.8 H14.5 M7 2.8 H13"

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
