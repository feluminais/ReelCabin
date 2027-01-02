package io.github.feluminais.reelcabin.ui.theme

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TextFieldColors
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.geometry.center
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.library.AppTheme
import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * Clears text-field focus when the viewer taps bare space or hides the soft keyboard.
 * Requires adjustResize or edge-to-edge IME insets so the keyboard inset reflects visibility.
 */
@Composable
internal fun FocusClearContainer(modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    val focusManager = LocalFocusManager.current
    val imeVisible = WindowInsets.ime.getBottom(LocalDensity.current) > 0
    var wasImeVisible by remember { mutableStateOf(false) }
    LaunchedEffect(imeVisible) {
        if (wasImeVisible && !imeVisible) focusManager.clearFocus(force = true)
        wasImeVisible = imeVisible
    }
    Box(
        modifier
            .fillMaxSize()
            .pointerInput(Unit) {
                detectTapGestures(onTap = { focusManager.clearFocus(force = true) })
            },
    ) {
        content()
    }
}

/** Primary accent button with 6 dp corners. */
@Composable
internal fun ReelCabinButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    contentPadding: PaddingValues = PaddingValues(horizontal = 18.dp, vertical = 10.dp),
    content: @Composable RowScope.() -> Unit,
) {
    Button(
        onClick = onClick,
        enabled = enabled,
        shape = MaterialTheme.shapes.small,
        contentPadding = contentPadding,
        colors = ButtonDefaults.buttonColors(
            containerColor = MaterialTheme.colorScheme.primary,
            contentColor = MaterialTheme.colorScheme.onPrimary,
            disabledContainerColor = MaterialTheme.colorScheme.primary.copy(alpha = DISABLED_BG_ALPHA),
            disabledContentColor = MaterialTheme.colorScheme.onPrimary.copy(alpha = DISABLED_FG_ALPHA),
        ),
        modifier = modifier.heightIn(min = 42.dp),
        content = content,
    )
}

/** Secondary bordered button with 6 dp corners. */
@Composable
internal fun ReelCabinSecondaryButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    danger: Boolean = false,
    contentPadding: PaddingValues = PaddingValues(horizontal = 16.dp, vertical = 10.dp),
    content: @Composable RowScope.() -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val fg = if (danger) colors.error else colors.onSurface
    OutlinedButton(
        onClick = onClick,
        enabled = enabled,
        shape = MaterialTheme.shapes.small,
        border = BorderStroke(1.dp, if (enabled) colors.outline else colors.outlineVariant),
        contentPadding = contentPadding,
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = colors.surfaceContainerHigh,
            contentColor = fg,
            disabledContainerColor = colors.surfaceContainerHigh.copy(alpha = DISABLED_BG_ALPHA),
            disabledContentColor = fg.copy(alpha = DISABLED_FG_ALPHA),
        ),
        modifier = modifier.heightIn(min = 42.dp),
        content = content,
    )
}

/** Plain action button tinted with the theme's link color (no border or box at rest). */
@Composable
internal fun ReelCabinTextLink(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    danger: Boolean = false,
    contentPadding: PaddingValues = PaddingValues(horizontal = 12.dp, vertical = 8.dp),
    content: @Composable RowScope.() -> Unit,
) {
    val fg = if (danger) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.secondary
    TextButton(
        onClick = onClick,
        enabled = enabled,
        shape = MaterialTheme.shapes.small,
        contentPadding = contentPadding,
        colors = ButtonDefaults.textButtonColors(
            contentColor = fg,
            disabledContentColor = fg.copy(alpha = DISABLED_FG_ALPHA),
        ),
        modifier = modifier,
        content = content,
    )
}

/** Text field colors matching FieldBrush background, ButtonBorderBrush at rest, and accent border when focused. */
@Composable
internal fun reelCabinFieldColors(): TextFieldColors {
    val colors = MaterialTheme.colorScheme
    return OutlinedTextFieldDefaults.colors(
        focusedContainerColor = colors.surfaceContainerLowest,
        unfocusedContainerColor = colors.surfaceContainerLowest,
        disabledContainerColor = colors.surfaceContainerLowest.copy(alpha = DISABLED_FG_ALPHA),
        focusedBorderColor = colors.primary,
        unfocusedBorderColor = colors.outline,
        disabledBorderColor = colors.outlineVariant,
        focusedLabelColor = colors.secondary,
        unfocusedLabelColor = colors.onSurfaceVariant,
        focusedTextColor = colors.onSurface,
        unfocusedTextColor = colors.onSurface,
        cursorColor = colors.primary,
        focusedTrailingIconColor = colors.secondary,
        unfocusedTrailingIconColor = colors.onSurfaceVariant,
    )
}

/** A 1 dp section hairline in DividerBrush. */
@Composable
internal fun ReelCabinRule(modifier: Modifier = Modifier) {
    HorizontalDivider(modifier = modifier, thickness = 1.dp, color = MaterialTheme.colorScheme.outlineVariant)
}

/** Switch styled with the theme's accent track and OnAccent thumb so light accents stay readable. */
@Composable
internal fun ReelCabinSwitch(
    checked: Boolean,
    onCheckedChange: ((Boolean) -> Unit)?,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    val colors = MaterialTheme.colorScheme
    Switch(
        checked = checked,
        onCheckedChange = onCheckedChange,
        enabled = enabled,
        modifier = modifier,
        colors = SwitchDefaults.colors(
            checkedThumbColor = colors.onPrimary,
            checkedTrackColor = colors.primary,
            checkedBorderColor = colors.primary,
            uncheckedThumbColor = colors.onSurfaceVariant,
            uncheckedTrackColor = colors.surfaceContainerLowest,
            uncheckedBorderColor = colors.outline,
        ),
    )
}

/**
 * A mark for each [step] of [range], with the one it is on longer and lit, and the one for [usual] a little brighter.
 * A value between two steps lights the nearest mark. Kept in step with SliderMarks.cs.
 */
@OptIn(ExperimentalMaterial3Api::class) // Slider's thumb and track are still marked experimental in Material 3 1.4.
@Composable
internal fun ReelCabinSlider(
    value: Int,
    onValueChange: (Int) -> Unit,
    range: IntRange,
    step: Int,
    usual: Int,
    modifier: Modifier = Modifier,
) {
    val steps = (range.last - range.first) / step
    Slider(
        value = value.toFloat(),
        onValueChange = {
            val picked = it.roundToInt()
            if (picked != value) onValueChange(picked)
        },
        valueRange = range.first.toFloat()..range.last.toFloat(),
        steps = steps - 1,
        modifier = modifier,
        thumb = { Spacer(Modifier.size(CURRENT_MARK, MARK_HEIGHTS.first())) },
        track = {
            SliderMarks(
                steps = steps,
                current = ((value - range.first) / step.toFloat()).roundToInt(),
                usual = (usual - range.first) / step,
            )
        },
    )
}

@Composable
private fun SliderMarks(steps: Int, current: Int, usual: Int) {
    val colors = MaterialTheme.colorScheme
    Canvas(Modifier.fillMaxWidth().height(MARK_HEIGHTS.first())) {
        for (mark in 0..steps) {
            val color = when (mark) {
                current -> colors.secondary
                usual -> colors.onSurfaceVariant
                else -> colors.outline
            }
            val width = if (mark == current) CURRENT_MARK else PLAIN_MARK
            val height = MARK_HEIGHTS[abs(mark - current).coerceAtMost(MARK_HEIGHTS.lastIndex)]
            val size = Size(width.toPx(), height.toPx())
            val middle = Offset(this.size.width * mark / steps, center.y)
            drawRoundRect(color, middle - size.center, size, CornerRadius(1.dp.toPx()))
        }
    }
}

/** Boxed choice tab: PanelBrush with 1 dp border at rest, AccentBrush filled when selected. */
@Composable
internal fun ReelCabinModeChip(
    label: String,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = MaterialTheme.colorScheme
    val shape = MaterialTheme.shapes.small
    val bg = if (selected) colors.primary else colors.surfaceContainer
    val fg = if (selected) colors.onPrimary else colors.onSurface
    val border = if (selected) colors.primary else colors.outlineVariant
    Box(
        modifier
            .heightIn(min = 38.dp)
            .clip(shape)
            .background(bg)
            .border(1.dp, border, shape)
            .clickable(role = Role.RadioButton, onClick = onClick)
            .semantics { this.selected = selected }
            .padding(horizontal = 14.dp, vertical = 8.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, style = MaterialTheme.typography.labelLarge, color = fg)
    }
}

/** Floating bordered menu surface matching PanelBrush + DividerBrush with 10 dp corners. */
@Composable
internal fun ReelCabinDropdownMenu(
    expanded: Boolean,
    onDismissRequest: () -> Unit,
    modifier: Modifier = Modifier,
    content: @Composable ColumnScope.() -> Unit,
) {
    DropdownMenu(
        expanded = expanded,
        onDismissRequest = onDismissRequest,
        modifier = modifier,
        shape = MaterialTheme.shapes.medium,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
        content = content,
    )
}

/**
 * Four-band color swatch for [theme] (page 34%, panel 22%, accent 24%, highlight 20%) inside a 1 dp frame.
 * [AppTheme.Default] splits Light on the top half and Dark on the bottom half.
 * Kept in step with ThemeTile.cs.
 */
@Composable
internal fun ThemeTile(theme: AppTheme, modifier: Modifier = Modifier, size: Dp = 24.dp) {
    val edge = MaterialTheme.colorScheme.outline
    Canvas(modifier.size(size)) {
        val strokePx = 1.dp.toPx()
        val left = strokePx
        val top = strokePx
        val innerW = (this.size.width - strokePx * 2).coerceAtLeast(0f)
        val innerH = (this.size.height - strokePx * 2).coerceAtLeast(0f)
        if (theme == AppTheme.Default) {
            val mid = (top + innerH / 2f).roundToInt().toFloat()
            drawBands(themeSwatchOf(LightColors), left, top, innerW, mid - top)
            drawBands(themeSwatchOf(DarkColors), left, mid, innerW, (top + innerH) - mid)
        } else {
            drawBands(themeSwatchOf(colorSchemeFor(theme, systemDark = true)), left, top, innerW, innerH)
        }
        drawRect(
            color = edge,
            topLeft = Offset(strokePx / 2f, strokePx / 2f),
            size = Size(this.size.width - strokePx, this.size.height - strokePx),
            style = Stroke(width = strokePx),
        )
    }
}

private fun DrawScope.drawBands(swatch: ThemeSwatch, left: Float, top: Float, width: Float, height: Float) {
    val colors = listOf(swatch.page, swatch.panel, swatch.accent, swatch.highlight)
    var x = left
    var covered = 0f
    colors.forEachIndexed { index, color ->
        covered += BAND_WEIGHTS[index]
        val right = (left + width * covered).roundToInt().toFloat()
        if (right > x) {
            drawRect(color = color, topLeft = Offset(x, top), size = Size(right - x, height))
        }
        x = right
    }
}

internal val WellShape: RoundedCornerShape = RoundedCornerShape(10.dp)
private val BAND_WEIGHTS = floatArrayOf(0.34f, 0.22f, 0.24f, 0.20f)
private val CURRENT_MARK = 3.dp
private val PLAIN_MARK = 2.dp

// The lit mark, the ones beside it, the next ones, and the rest.
private val MARK_HEIGHTS = listOf(20.dp, 14.dp, 10.dp, 8.dp)
private const val DISABLED_BG_ALPHA = 0.45f
private const val DISABLED_FG_ALPHA = 0.6f
