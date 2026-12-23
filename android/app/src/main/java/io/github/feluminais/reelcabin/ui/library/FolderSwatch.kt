package io.github.feluminais.reelcabin.ui.library

import androidx.annotation.StringRes
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.unit.Dp
import io.github.feluminais.reelcabin.R
import java.util.Locale

/** A color offered for a folder. [code] is how a [CollectionLook] stores it. */
internal class FolderSwatch(@param:StringRes val name: Int, val code: String)

/** The [CollectionLook.color] that follows the theme. */
internal const val THEME_COLOR = "theme"

// Keep in step with FolderColors.cs: mid-tones that stand out from the page of every theme.
internal val FOLDER_SWATCHES: List<FolderSwatch> = listOf(
    FolderSwatch(R.string.folder_theme, THEME_COLOR),
    FolderSwatch(R.string.folder_red, "#C9483F"),
    FolderSwatch(R.string.folder_orange, "#C4611C"),
    FolderSwatch(R.string.folder_amber, "#A67C14"),
    FolderSwatch(R.string.folder_green, "#3F8F50"),
    FolderSwatch(R.string.folder_teal, "#1F8A8C"),
    FolderSwatch(R.string.folder_blue, "#2F7CCB"),
    FolderSwatch(R.string.folder_indigo, "#6571D8"),
    FolderSwatch(R.string.folder_purple, "#9A5CD2"),
    FolderSwatch(R.string.folder_pink, "#C94F8D"),
    FolderSwatch(R.string.folder_slate, "#6C7B91"),
)

/** The color "#RRGGBB" names, with or without the #. Null for anything else, the theme's color included. */
internal fun folderColor(code: String?): Color? {
    val digits = code?.trim()?.removePrefix("#")?.takeIf { it.length == HEX_DIGITS } ?: return null
    return digits.toIntOrNull(radix = 16)?.let { Color(OPAQUE or it) }
}

internal fun folderCode(color: Color): String = String.format(Locale.ROOT, "#%06X", color.toArgb() and RGB)

/** Draws a folder behind the content: a tab at the top left over a rounded body. */
internal fun Modifier.folder(color: Color, tabWidth: Dp, tabHeight: Dp, corner: Dp): Modifier = drawWithCache {
    val shape = folderPath(size, Size(tabWidth.toPx(), tabHeight.toPx()), corner.toPx())
    onDrawBehind { drawPath(shape, color) }
}

/** As [folder], filled with [brush]. */
internal fun Modifier.folder(brush: Brush, tabWidth: Dp, tabHeight: Dp, corner: Dp): Modifier = drawWithCache {
    val shape = folderPath(size, Size(tabWidth.toPx(), tabHeight.toPx()), corner.toPx())
    onDrawBehind { drawPath(shape, brush) }
}

private fun folderPath(size: Size, tab: Size, corner: Float): Path = Path().apply {
    val round = CornerRadius(corner)
    // The tab reaches under the body's edge, so no seam shows between the two.
    addRoundRect(RoundRect(Rect(0f, 0f, tab.width, tab.height + corner), topLeft = round, topRight = round))
    addRoundRect(
        RoundRect(Rect(0f, tab.height, size.width, size.height), topRight = round, bottomRight = round, bottomLeft = round),
    )
}

private const val HEX_DIGITS = 6
private const val OPAQUE = 0xFF shl 24
private const val RGB = 0xFFFFFF
