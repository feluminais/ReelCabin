package io.github.feluminais.reelcabin.ui.title

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.MediaFacts
import io.github.feluminais.reelcabin.library.MediaInfoState
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.library.TrackChoices
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.MediaVideoTrack
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/** What is in a file, as the sharing PC reads it. */
@OptIn(ExperimentalMaterial3Api::class) // ModalBottomSheet is still marked experimental in Material 3 1.4.
@Composable
internal fun MediaInfoSheet(state: MediaInfoState, onRetry: () -> Unit, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
    ) {
        MediaInfoPanel(state, onRetry)
    }
}

@Composable
internal fun MediaInfoPanel(state: MediaInfoState, onRetry: () -> Unit, modifier: Modifier = Modifier) {
    Column(
        modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .navigationBarsPadding()
            .padding(start = 16.dp, end = 16.dp, bottom = 24.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text(stringResource(R.string.media_info), style = MaterialTheme.typography.titleMedium)
        when (state) {
            MediaInfoState.Loading -> Waiting()
            MediaInfoState.ServerBehind -> Muted(stringResource(R.string.connection_server_behind))
            MediaInfoState.Failed -> Row(verticalAlignment = Alignment.CenterVertically) {
                Muted(stringResource(R.string.media_info_failed))
                ReelCabinTextLink(onClick = onRetry) { Text(stringResource(R.string.library_retry)) }
            }
            is MediaInfoState.Ready -> MediaDetails(state.info)
        }
    }
}

/** A sheet's place while the file is read. */
@Composable
internal fun Waiting(modifier: Modifier = Modifier) {
    Box(modifier.fillMaxWidth().heightIn(min = 120.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
}

@Composable
private fun MediaDetails(info: MediaInfoReply) {
    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Text(info.fileName, style = MaterialTheme.typography.bodyMedium)
        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Fact(R.string.media_size, MediaFacts.size(info.sizeBytes))
            info.containerFormat?.takeIf { it.isNotEmpty() }?.let { Fact(R.string.media_format, it) }
            info.durationSeconds?.takeIf { it > 0 }?.let { Fact(R.string.media_duration, MediaFacts.duration(it)) }
            info.bitRate?.takeIf { it > 0 }?.let { Fact(R.string.media_bitrate, MediaFacts.bitRate(it)) }
            info.videoTracks.map(::videoLine).filter { it.isNotEmpty() }.forEach { Fact(R.string.media_video, it) }
        }
        if (!info.probedWithFfprobe) Muted(stringResource(R.string.media_no_ffprobe))
        if (info.audioTracks.isNotEmpty()) {
            TrackLines(R.string.player_audio) {
                info.audioTracks.forEach { track ->
                    val details = listOfNotNull(
                        track.title,
                        track.codec,
                        MediaFacts.channels(track.channels, track.channelLayout),
                        track.bitRate?.takeIf { it > 0 }?.let(MediaFacts::bitRate),
                    )
                    TrackLine(nameOf(track.language, track.index), details, badge(track.isExternal, track.isDefault))
                }
            }
        }
        if (info.subtitleTracks.isNotEmpty()) {
            TrackLines(R.string.player_subtitles) {
                info.subtitleTracks.forEach { track ->
                    val details = listOfNotNull(track.title, track.codec, TrackChoices.FORCED.takeIf { track.isForced })
                    TrackLine(nameOf(track.language, track.index), details, badge(track.isExternal, track.isDefault))
                }
            }
        }
    }
}

private fun videoLine(video: MediaVideoTrack): String = listOfNotNull(
    video.width?.let { width -> video.height?.let { height -> "$width × $height" } },
    video.codec,
    video.frameRate?.takeIf { it > 0 }?.let(MediaFacts::frameRate),
    video.bitRate?.takeIf { it > 0 }?.let(MediaFacts::bitRate),
).filter { it.isNotEmpty() }.joinToString(" · ")

@Composable
private fun Fact(label: Int, value: String) {
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Text(
            stringResource(label),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.width(LABEL),
        )
        Text(value, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
    }
}

@Composable
private fun TrackLines(heading: Int, tracks: @Composable () -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(stringResource(heading), style = MaterialTheme.typography.titleSmall)
        tracks()
    }
}

@Composable
private fun TrackLine(name: String, details: List<String>, badge: String?) {
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Column(Modifier.weight(1f)) {
            Text(name, style = MaterialTheme.typography.bodyMedium)
            val line = details.filter { it.isNotBlank() }.joinToString(" · ")
            if (line.isNotEmpty()) Muted(line)
        }
        if (badge != null) Muted(badge)
    }
}

@Composable
private fun Muted(text: String) {
    Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

@Composable
private fun nameOf(language: String?, index: Int): String =
    if (language.isNullOrEmpty()) stringResource(R.string.media_track, index + 1) else TitleFilter.languageName(language)

@Composable
private fun badge(external: Boolean, default: Boolean): String? = when {
    external -> TrackChoices.EXTERNAL
    default -> stringResource(R.string.media_default)
    else -> null
}

private val LABEL = 84.dp
