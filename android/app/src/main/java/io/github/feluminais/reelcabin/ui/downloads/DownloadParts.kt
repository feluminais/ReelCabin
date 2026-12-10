package io.github.feluminais.reelcabin.ui.downloads

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Download
import androidx.compose.material.icons.filled.DownloadDone
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.downloads.DownloadProblem
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons

/** Where a file's download stands, in a few words. */
@Composable
internal fun downloadText(download: Download): String = when (download.state) {
    DownloadState.Queued -> stringResource(R.string.downloads_queued)
    DownloadState.Running -> stringResource(R.string.downloads_running, percentOf(download))
    DownloadState.Paused -> stringResource(R.string.downloads_paused)
    DownloadState.Done -> stringResource(R.string.downloads_done)
    DownloadState.Failed -> problemText(download.reason ?: DownloadProblem.Failed)
    DownloadState.Locked -> stringResource(R.string.downloads_locked)
}

/** Why a download was refused or stopped. */
@Composable
internal fun problemText(problem: DownloadProblem): String = stringResource(
    when (problem) {
        DownloadProblem.DownloadsOff -> R.string.downloads_off
        DownloadProblem.NoSpace -> R.string.downloads_no_space
        DownloadProblem.NotShared -> R.string.player_not_shared
        DownloadProblem.Missing -> R.string.player_gone
        DownloadProblem.Unreachable -> R.string.player_unreachable
        DownloadProblem.Storage -> R.string.downloads_storage
        DownloadProblem.Failed -> R.string.downloads_failed
        DownloadProblem.ServerBehind -> R.string.connection_server_behind
        DownloadProblem.Stopped -> R.string.downloads_stopped
    },
)

/**
 * Corner badge on a poster card: one download icon styled differently for full vs partial downloads.
 *
 * - [DownloadBadge.Full] (whole movie or whole show): solid dark backdrop, full accent ring, full-opacity icon.
 * - [DownloadBadge.Partial] (part of a show): lighter translucent backdrop, half-ring arc, lower-opacity icon.
 */
@Composable
internal fun DownloadBadgeTag(badge: DownloadBadge, modifier: Modifier = Modifier) {
    if (badge == DownloadBadge.None) return
    val full = badge == DownloadBadge.Full
    val accent = MaterialTheme.colorScheme.primary
    val description = stringResource(if (full) R.string.downloads_done else R.string.downloads_partial)
    val scrim = Color.Black.copy(alpha = if (full) BADGE_FULL_SCRIM else BADGE_PARTIAL_SCRIM)
    val iconTint = if (full) accent else Color.White.copy(alpha = BADGE_PARTIAL_ICON_ALPHA)
    Box(
        modifier
            .size(BADGE_SIZE)
            .clip(CircleShape)
            .background(scrim)
            .semantics { contentDescription = description },
        contentAlignment = Alignment.Center,
    ) {
        Canvas(Modifier.matchParentSize()) {
            val strokePx = BADGE_RING_WIDTH.toPx()
            val inset = strokePx / 2f
            val arcSize = Size(size.width - strokePx, size.height - strokePx)
            if (full) {
                drawArc(
                    color = accent,
                    startAngle = 0f,
                    sweepAngle = FULL_CIRCLE_DEG,
                    useCenter = false,
                    topLeft = Offset(inset, inset),
                    size = arcSize,
                    style = Stroke(width = strokePx, cap = StrokeCap.Round),
                )
            } else {
                drawArc(
                    color = Color.White.copy(alpha = BADGE_PARTIAL_TRACK_ALPHA),
                    startAngle = 0f,
                    sweepAngle = FULL_CIRCLE_DEG,
                    useCenter = false,
                    topLeft = Offset(inset, inset),
                    size = arcSize,
                    style = Stroke(width = strokePx),
                )
                drawArc(
                    color = accent.copy(alpha = BADGE_PARTIAL_ARC_ALPHA),
                    startAngle = PARTIAL_START_DEG,
                    sweepAngle = PARTIAL_SWEEP_DEG,
                    useCenter = false,
                    topLeft = Offset(inset, inset),
                    size = arcSize,
                    style = Stroke(width = strokePx, cap = StrokeCap.Round),
                )
            }
        }
        Icon(
            imageVector = ReelCabinIcons.Downloads,
            contentDescription = null,
            tint = iconTint,
            modifier = Modifier.size(BADGE_ICON_SIZE),
        )
    }
}

/** Compact pill tag shown on downloaded episodes, movie files, title headers and search hits. */
@Composable
internal fun DownloadedTag(modifier: Modifier = Modifier, partial: Boolean = false) {
    val colors = MaterialTheme.colorScheme
    val shape = RoundedCornerShape(TAG_RADIUS)
    val fill = if (partial) {
        colors.surfaceContainerHigh.copy(alpha = TAG_PARTIAL_FILL_ALPHA)
    } else {
        colors.primary.copy(alpha = TAG_FULL_FILL_ALPHA)
    }
    val border = if (partial) colors.outlineVariant else colors.primary.copy(alpha = TAG_FULL_BORDER_ALPHA)
    val tint = if (partial) colors.onSurfaceVariant else colors.primary
    Row(
        modifier
            .clip(shape)
            .background(fill)
            .border(1.dp, border, shape)
            .padding(horizontal = 6.dp, vertical = 2.dp),
        horizontalArrangement = Arrangement.spacedBy(4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(
            imageVector = ReelCabinIcons.Downloads,
            contentDescription = null,
            tint = tint.copy(alpha = if (partial) TAG_PARTIAL_ICON_ALPHA else 1f),
            modifier = Modifier.size(TAG_ICON_SIZE),
        )
        Text(
            text = stringResource(if (partial) R.string.downloads_partial else R.string.downloads_done),
            style = MaterialTheme.typography.labelSmall,
            fontWeight = FontWeight.Medium,
            color = tint,
            maxLines = 1,
        )
    }
}

/**
 * A file's download button: Download while there is none, or to try again one that stopped. Its progress while it is
 * queued or on its way, which [onStop] stops when given. A mark once it is on the phone.
 */
@Composable
internal fun DownloadButton(download: Download?, onDownload: () -> Unit, modifier: Modifier = Modifier, onStop: (() -> Unit)? = null) {
    val label = download?.let { downloadText(it) } ?: stringResource(R.string.downloads_download)
    when (download?.state) {
        null, DownloadState.Paused, DownloadState.Failed -> IconButton(onClick = onDownload, modifier) {
            Icon(Icons.Filled.Download, contentDescription = label)
        }
        DownloadState.Queued, DownloadState.Running -> {
            val progress: @Composable () -> Unit = {
                if (download.state == DownloadState.Running) {
                    CircularProgressIndicator(progress = { percentOf(download) / PERCENT }, Modifier.size(24.dp))
                } else {
                    CircularProgressIndicator(Modifier.size(24.dp))
                }
            }
            if (onStop == null) {
                Box(modifier.size(48.dp).semantics { contentDescription = label }, contentAlignment = Alignment.Center) { progress() }
            } else {
                val stop = stringResource(R.string.downloads_stop)
                IconButton(onClick = onStop, modifier.semantics { contentDescription = "$label. $stop" }) {
                    Box(contentAlignment = Alignment.Center) {
                        progress()
                        Icon(Icons.Filled.Stop, contentDescription = null, Modifier.size(14.dp))
                    }
                }
            }
        }
        DownloadState.Done -> IconButton(onClick = {}, modifier, enabled = false) {
            Icon(Icons.Filled.DownloadDone, contentDescription = label)
        }
        DownloadState.Locked -> IconButton(onClick = {}, modifier, enabled = false) {
            Icon(Icons.Filled.Lock, contentDescription = label)
        }
    }
}

private fun percentOf(download: Download): Int =
    if (download.sizeBytes > 0) (download.doneBytes * PERCENT / download.sizeBytes).toInt().coerceIn(0, PERCENT.toInt()) else 0

private const val PERCENT = 100f
private val BADGE_SIZE = 26.dp
private val BADGE_ICON_SIZE = 14.dp
private val BADGE_RING_WIDTH = 1.5.dp
private const val BADGE_FULL_SCRIM = 0.80f
private const val BADGE_PARTIAL_SCRIM = 0.45f
private const val BADGE_PARTIAL_ICON_ALPHA = 0.65f
private const val BADGE_PARTIAL_TRACK_ALPHA = 0.22f
private const val BADGE_PARTIAL_ARC_ALPHA = 0.70f
private const val FULL_CIRCLE_DEG = 360f
private const val PARTIAL_START_DEG = -90f
private const val PARTIAL_SWEEP_DEG = 180f
private val TAG_RADIUS = 5.dp
private val TAG_ICON_SIZE = 12.dp
private const val TAG_FULL_FILL_ALPHA = 0.14f
private const val TAG_FULL_BORDER_ALPHA = 0.35f
private const val TAG_PARTIAL_FILL_ALPHA = 0.75f
private const val TAG_PARTIAL_ICON_ALPHA = 0.65f
