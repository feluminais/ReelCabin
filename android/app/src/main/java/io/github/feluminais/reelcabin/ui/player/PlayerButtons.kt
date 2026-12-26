package io.github.feluminais.reelcabin.ui.player

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Crop
import androidx.compose.material.icons.rounded.FitScreen
import androidx.compose.material.icons.rounded.Forward10
import androidx.compose.material.icons.rounded.Forward30
import androidx.compose.material.icons.rounded.Forward5
import androidx.compose.material.icons.rounded.Replay
import androidx.compose.material.icons.rounded.Replay10
import androidx.compose.material.icons.rounded.Replay30
import androidx.compose.material.icons.rounded.Replay5
import androidx.compose.material.icons.rounded.SettingsOverscan
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.player.VideoFit
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import java.text.DecimalFormat

/** Back or forward [seconds], in a subtle circular container for clear hitbox legibility. */
@Composable
internal fun SkipButton(
    seconds: Int,
    forward: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    val description = pluralStringResource(
        if (forward) R.plurals.player_forward_seconds else R.plurals.player_back_seconds,
        seconds,
        seconds,
    )
    IconButton(
        onClick = onClick,
        enabled = enabled,
        modifier = modifier
            .size(SKIP_BUTTON)
            .clip(CircleShape)
            .background(Color.Black.copy(alpha = SKIP_BACKDROP))
            .border(1.dp, Color.White.copy(alpha = SKIP_RING_ALPHA), CircleShape),
    ) {
        val drawn = drawnIcon(seconds, forward)
        if (drawn != null) {
            Icon(drawn, contentDescription = description, modifier = Modifier.size(SKIP_ICON))
        } else {
            Box(Modifier.semantics { contentDescription = description }, contentAlignment = Alignment.Center) {
                Icon(
                    Icons.Rounded.Replay,
                    contentDescription = null,
                    modifier = Modifier
                        .size(SKIP_ICON)
                        .graphicsLayer { scaleX = if (forward) -1f else 1f },
                )
                Text(
                    seconds.toString(),
                    style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.Bold),
                    modifier = Modifier.padding(top = NUMBER_DROP),
                )
            }
        }
    }
}

private fun drawnIcon(seconds: Int, forward: Boolean): ImageVector? = when (seconds) {
    FIVE -> if (forward) Icons.Rounded.Forward5 else Icons.Rounded.Replay5
    TEN -> if (forward) Icons.Rounded.Forward10 else Icons.Rounded.Replay10
    THIRTY -> if (forward) Icons.Rounded.Forward30 else Icons.Rounded.Replay30
    else -> null
}

/** Fixed-width speed button ("1×", "1.5×"). Tapping lists the speeds without shifting neighbors. */
@Composable
internal fun SpeedButton(
    speed: Double,
    onPick: (Double) -> Unit,
    modifier: Modifier = Modifier,
    onMenuOpenChange: (Boolean) -> Unit = {},
) {
    var open by remember { mutableStateOf(false) }
    val label = stringResource(R.string.player_speed)
    val setOpen: (Boolean) -> Unit = { next ->
        open = next
        onMenuOpenChange(next)
    }
    Box(modifier) {
        TextButton(
            onClick = { setOpen(true) },
            contentPadding = PaddingValues(horizontal = 8.dp),
            colors = ButtonDefaults.textButtonColors(contentColor = LocalContentColor.current),
            modifier = Modifier
                .widthIn(min = 52.dp)
                .semantics { contentDescription = label },
        ) {
            Text(speedText(speed), style = MaterialTheme.typography.labelLarge)
        }
        ReelCabinDropdownMenu(expanded = open, onDismissRequest = { setOpen(false) }) {
            SPEEDS.forEach { choice ->
                DropdownMenuItem(
                    text = { Text(speedText(choice)) },
                    onClick = {
                        setOpen(false)
                        onPick(choice)
                    },
                    trailingIcon = if (choice == speed) {
                        { Icon(Icons.Rounded.Check, contentDescription = null, tint = MaterialTheme.colorScheme.primary) }
                    } else {
                        null
                    },
                )
            }
        }
    }
}

/** The height of the picture that arrives now ("1080p"). Tapping opens the film's qualities. */
@Composable
internal fun QualityButton(height: Int, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val label = stringResource(R.string.player_quality)
    TextButton(
        onClick = onClick,
        contentPadding = PaddingValues(horizontal = 8.dp),
        colors = ButtonDefaults.textButtonColors(contentColor = LocalContentColor.current),
        modifier = modifier.semantics { contentDescription = label },
    ) {
        Text(stringResource(R.string.player_quality_height, height), style = MaterialTheme.typography.labelLarge)
    }
}

/** "1×", "1.25×". */
@Composable
internal fun speedText(speed: Double): String = stringResource(R.string.player_speed_value, DecimalFormat("0.##").format(speed))

/** Fixed-width icon button cycling Fit, Crop, Stretch without shifting neighboring controls. */
@Composable
internal fun FitButton(fit: VideoFit, onPick: (VideoFit) -> Unit, modifier: Modifier = Modifier) {
    val (icon, label) = when (fit) {
        VideoFit.Fit -> Icons.Rounded.FitScreen to R.string.player_fit
        VideoFit.Crop -> Icons.Rounded.Crop to R.string.player_crop
        VideoFit.Stretch -> Icons.Rounded.SettingsOverscan to R.string.player_stretch
    }
    IconButton(
        onClick = { onPick(VideoFit.entries[(fit.ordinal + 1) % VideoFit.entries.size]) },
        modifier = modifier,
    ) {
        Icon(icon, contentDescription = stringResource(label))
    }
}

internal fun fitLabelRes(fit: VideoFit): Int = when (fit) {
    VideoFit.Fit -> R.string.player_fit
    VideoFit.Crop -> R.string.player_crop
    VideoFit.Stretch -> R.string.player_stretch
}

internal val SPEEDS = listOf(0.5, 0.75, 1.0, 1.25, 1.5, 2.0)
private val SKIP_BUTTON = 52.dp
private val SKIP_ICON = 28.dp
private val NUMBER_DROP = 2.dp
private const val SKIP_BACKDROP = 0.42f
private const val SKIP_RING_ALPHA = 0.16f
private const val FIVE = 5
private const val TEN = 10
private const val THIRTY = 30
