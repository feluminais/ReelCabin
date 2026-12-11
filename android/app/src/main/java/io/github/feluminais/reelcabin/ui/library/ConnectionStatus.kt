package io.github.feluminais.reelcabin.ui.library

import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.CloudDone
import androidx.compose.material.icons.filled.CloudOff
import androidx.compose.material.icons.filled.CloudSync
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.Link
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton

/**
 * The link to the server as the pages show it: [link] for the icon's colour, the server's [serverName] and [address],
 * [onRetry] for a link that is down, and [onOpenDownloads], which plays with no connection.
 */
public class ConnectionStatus(
    public val link: Link,
    public val serverName: String,
    public val address: String?,
    public val onRetry: () -> Unit,
    public val onOpenDownloads: () -> Unit,
)

/**
 * A cloud in the top bar, green while connected, amber and pulsing while connecting, red while the server can't be
 * reached. A tap opens what it means, with Retry and Downloads while the server is out of reach.
 */
@Composable
internal fun ConnectionButton(status: ConnectionStatus, modifier: Modifier = Modifier) {
    var open by remember { mutableStateOf(false) }
    val (icon, tint) = when (status.link) {
        Link.Connected -> Icons.Filled.CloudDone to CONNECTED
        Link.Connecting -> Icons.Filled.CloudSync to CONNECTING
        Link.Unreachable -> Icons.Filled.CloudOff to UNREACHABLE
    }
    val title = titleOf(status)
    val pulse = rememberInfiniteTransition(label = "connecting")
    val alpha by pulse.animateFloat(
        initialValue = 1f,
        targetValue = if (status.link == Link.Connecting) PULSE_LOW else 1f,
        animationSpec = infiniteRepeatable(tween(PULSE_MS), RepeatMode.Reverse),
        label = "connecting alpha",
    )
    IconButton(onClick = { open = true }, modifier = modifier) {
        Icon(icon, contentDescription = title, tint = tint, modifier = Modifier.graphicsLayer { this.alpha = alpha })
        ReelCabinDropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            Details(
                status,
                title,
                onRetry = {
                    open = false
                    status.onRetry()
                },
                onOpenDownloads = {
                    open = false
                    status.onOpenDownloads()
                },
            )
        }
    }
}

@Composable
private fun Details(status: ConnectionStatus, title: String, onRetry: () -> Unit, onOpenDownloads: () -> Unit) {
    Column(
        Modifier
            .widthIn(max = DETAILS_WIDTH)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Text(title, style = MaterialTheme.typography.titleSmall)
        status.address?.let {
            Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (status.link == Link.Unreachable) {
            Text(stringResource(R.string.connect_unreachable_step), style = MaterialTheme.typography.bodyMedium)
            Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ReelCabinSecondaryButton(onClick = onRetry) { Text(stringResource(R.string.library_retry)) }
                ReelCabinSecondaryButton(onClick = onOpenDownloads) { Text(stringResource(R.string.tab_downloads)) }
            }
        }
    }
}

@Composable
private fun titleOf(status: ConnectionStatus): String = when (status.link) {
    Link.Connected -> stringResource(R.string.connection_connected, status.serverName)
    Link.Connecting -> stringResource(R.string.connection_connecting, status.serverName)
    Link.Unreachable -> stringResource(R.string.connect_unreachable, status.serverName)
}

private val CONNECTED = Color(0xFF43A047)
private val CONNECTING = Color(0xFFF9A825)
private val UNREACHABLE = Color(0xFFE53935)
private val DETAILS_WIDTH = 280.dp
private const val PULSE_LOW = 0.35f
private const val PULSE_MS = 700
