package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.drag
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.theme.folder
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors
import android.graphics.Color as AndroidColor

/**
 * Asks for the color of a collection's folder, over the folder as it will look. [onSave] gets it as a [CollectionLook]
 * has it, null for the app's own.
 */
@Composable
internal fun FolderColorDialog(collection: CollectionView, images: ImageLoader, onSave: (color: String?) -> Unit, onDismiss: () -> Unit) {
    var color by rememberSaveable { mutableStateOf(collection.look.color) }
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(collection.name, style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis) },
        text = {
            FolderColorPicker(collection, images, color, onPick = { color = it }, Modifier.verticalScroll(rememberScrollState()))
        },
        confirmButton = { ReelCabinTextLink(onClick = { onSave(color) }) { Text(stringResource(R.string.settings_rename_save)) } },
        dismissButton = { ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) } },
    )
}

/** The folder in [color], the swatches, the fields for a color of one's own, and the way back to the default. */
@Composable
internal fun FolderColorPicker(
    collection: CollectionView,
    images: ImageLoader,
    color: String?,
    onPick: (color: String?) -> Unit,
    modifier: Modifier = Modifier,
) {
    var custom by rememberSaveable { mutableStateOf(color != null && FOLDER_SWATCHES.none { it.code == color }) }
    Column(modifier, verticalArrangement = Arrangement.spacedBy(12.dp)) {
        CollectionFolder(collection, images, color, Modifier.width(PREVIEW_WIDTH))
        Text(stringResource(R.string.folder_color), style = MaterialTheme.typography.titleSmall)
        Swatches(
            color,
            custom,
            onPick = {
                custom = false
                onPick(it)
            },
            onCustom = { custom = true },
        )
        if (custom) CustomColor(folderColor(color) ?: MaterialTheme.colorScheme.folder, onPick)
        ReelCabinTextLink(
            onClick = {
                custom = false
                onPick(null)
            },
            enabled = color != null,
            contentPadding = PaddingValues(vertical = 8.dp),
        ) { Text(stringResource(R.string.folder_default)) }
    }
}

@Composable
private fun Swatches(color: String?, custom: Boolean, onPick: (String) -> Unit, onCustom: () -> Unit, modifier: Modifier = Modifier) {
    val chosen = color ?: THEME_COLOR
    val theme = MaterialTheme.colorScheme.folder
    FlowRow(modifier.selectableGroup()) {
        FOLDER_SWATCHES.forEach { swatch ->
            Swatch(stringResource(swatch.name), !custom && swatch.code == chosen, onClick = { onPick(swatch.code) }) {
                swatchFolder(SolidColor(folderColor(swatch.code) ?: theme))
            }
        }
        val own = folderColor(color).takeIf { custom }
        Swatch(stringResource(R.string.folder_custom), custom, onCustom) {
            swatchFolder(own?.let { SolidColor(it) } ?: Brush.horizontalGradient(HUES))
        }
    }
}

private fun Modifier.swatchFolder(brush: Brush): Modifier = folder(brush, tabWidth = 13.dp, tabHeight = 4.dp, corner = 3.dp)

@Composable
private fun Swatch(name: String, chosen: Boolean, onClick: () -> Unit, modifier: Modifier = Modifier, picture: Modifier.() -> Modifier) {
    val shape = MaterialTheme.shapes.small
    Box(
        modifier
            .size(48.dp)
            .clip(shape)
            .selectable(chosen, role = Role.RadioButton, onClick = onClick)
            .semantics { contentDescription = name }
            .then(if (chosen) Modifier.padding(2.dp).border(2.dp, MaterialTheme.colorScheme.primary, shape) else Modifier),
        contentAlignment = Alignment.Center,
    ) {
        Spacer(Modifier.size(width = 30.dp, height = 24.dp).picture())
    }
}

/** Any color: a field of how strong and how light it is, a strip of hues, and its code. Starts from [shown]. */
@Composable
private fun CustomColor(shown: Color, onPick: (String) -> Unit, modifier: Modifier = Modifier) {
    val start = remember { shown.parts() }
    var hue by rememberSaveable { mutableFloatStateOf(start[0]) }
    var strength by rememberSaveable { mutableFloatStateOf(start[1]) }
    var light by rememberSaveable { mutableFloatStateOf(start[2]) }
    var code by rememberSaveable { mutableStateOf(folderCode(shown)) }
    val take = {
        code = folderCode(Color.hsv(hue, strength, light))
        onPick(code)
    }
    Column(modifier, verticalArrangement = Arrangement.spacedBy(12.dp)) {
        val shape = MaterialTheme.shapes.small
        Spacer(
            Modifier
                .fillMaxWidth()
                .height(140.dp)
                .clip(shape)
                .tracks { at ->
                    strength = at.x
                    light = 1f - at.y
                    take()
                }
                .drawBehind {
                    drawRect(Brush.horizontalGradient(listOf(Color.White, Color.hsv(hue, 1f, 1f))))
                    drawRect(Brush.verticalGradient(listOf(Color.Transparent, Color.Black)))
                    drawMark(Offset(strength * size.width, (1f - light) * size.height))
                },
        )
        Spacer(
            Modifier
                .fillMaxWidth()
                .height(32.dp)
                .clip(shape)
                .tracks { at ->
                    hue = at.x * FULL_HUE
                    take()
                }
                .drawBehind {
                    drawRect(Brush.horizontalGradient(HUES))
                    drawMark(Offset(hue / FULL_HUE * size.width, size.height / 2))
                },
        )
        OutlinedTextField(
            value = code,
            onValueChange = { typed ->
                code = typed.take(MAX_CODE_LENGTH)
                folderColor(code)?.let { color ->
                    val parts = color.parts()
                    hue = parts[0]
                    strength = parts[1]
                    light = parts[2]
                    onPick(folderCode(color))
                }
            },
            label = { Text(stringResource(R.string.folder_code)) },
            singleLine = true,
            isError = folderColor(code) == null,
            keyboardOptions = KeyboardOptions(KeyboardCapitalization.Characters, autoCorrectEnabled = false, imeAction = ImeAction.Done),
            colors = reelCabinFieldColors(),
            modifier = Modifier.fillMaxWidth(),
        )
    }
}

/** Gives where a finger is, from 0 to 1 each way, from the moment it is down until it is lifted. */
private fun Modifier.tracks(onMove: (Offset) -> Unit): Modifier = pointerInput(Unit) {
    fun part(at: Offset) = Offset((at.x / size.width).coerceIn(0f, 1f), (at.y / size.height).coerceIn(0f, 1f))
    awaitEachGesture {
        val down = awaitFirstDown()
        down.consume()
        onMove(part(down.position))
        drag(down.id) { change ->
            change.consume()
            onMove(part(change.position))
        }
    }
}

private fun DrawScope.drawMark(at: Offset) {
    val radius = 9.dp.toPx()
    val center = Offset(at.x.coerceIn(radius, size.width - radius), at.y.coerceIn(radius, size.height - radius))
    drawCircle(Color.Black, radius, center, style = Stroke(4.dp.toPx()))
    drawCircle(Color.White, radius, center, style = Stroke(2.dp.toPx()))
}

/** Hue from 0 to 360, then saturation and brightness from 0 to 1. */
private fun Color.parts(): FloatArray = FloatArray(3).also { AndroidColor.colorToHSV(toArgb(), it) }

private const val FULL_HUE = 360f
private val HUES = List(7) { Color.hsv(it * 60f, 1f, 1f) }
private val PREVIEW_WIDTH = 108.dp
private const val MAX_CODE_LENGTH = 7
