package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.library.MediaInfoState
import io.github.feluminais.reelcabin.library.TitleTracksState
import io.github.feluminais.reelcabin.library.TrackChoices
import io.github.feluminais.reelcabin.net.MediaAudioTrack
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.MediaSubtitleTrack
import io.github.feluminais.reelcabin.net.MediaVideoTrack
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import io.github.feluminais.reelcabin.ui.title.MediaInfoPanel

// The sheets of a file: Media info, and a title's audio and subtitles. Previews double as the screenshot tests' cases.

internal val previewMediaInfo = MediaInfoReply(
    fileName = "The Wire S01E02 The Detail 1080p BluRay x265.mkv",
    sizeBytes = 3_435_973_836,
    containerFormat = "Matroska (MKV)",
    durationSeconds = 3_480.0,
    bitRate = 7_900_000,
    videoTracks = listOf(MediaVideoTrack("HEVC", 1920, 1080, 23.976, 6_800_000, "yuv420p10le")),
    audioTracks = listOf(
        MediaAudioTrack(0, "en", "Surround", "DTS", 6, bitRate = 1_509_000, isDefault = true, isExternal = false),
        MediaAudioTrack(1, "uk", null, "AC3", 2, bitRate = 192_000, isDefault = false, isExternal = false),
        MediaAudioTrack(2, null, "Commentary with the writers and the director", "AAC", 2, isDefault = false, isExternal = true),
    ),
    subtitleTracks = listOf(
        MediaSubtitleTrack(0, "en", null, "SRT", isDefault = false, isForced = true, isExternal = false),
        MediaSubtitleTrack(1, "uk", null, "SRT", isDefault = false, isForced = false, isExternal = true),
    ),
    probedWithFfprobe = true,
)

@Composable
private fun MediaInfoSample(state: MediaInfoState) {
    ReelCabinTheme { Surface(color = MaterialTheme.colorScheme.surfaceContainer) { MediaInfoPanel(state, onRetry = {}) } }
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun MediaInfoPreview() {
    MediaInfoSample(MediaInfoState.Ready(previewMediaInfo))
}

@Preview(showBackground = true, widthDp = 360, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun MediaInfoLargeTextPreview() {
    MediaInfoSample(MediaInfoState.Ready(previewMediaInfo))
}

/** The sharing PC has no ffprobe. */
@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun MediaInfoUnprobedPreview() {
    val known = previewMediaInfo.copy(
        durationSeconds = null,
        bitRate = null,
        videoTracks = emptyList(),
        audioTracks = emptyList(),
        subtitleTracks = emptyList(),
        probedWithFfprobe = false,
    )
    MediaInfoSample(MediaInfoState.Ready(known))
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun MediaInfoFailedPreview() {
    MediaInfoSample(MediaInfoState.Failed)
}

@Composable
private fun TracksSample(state: TitleTracksState) {
    ReelCabinTheme {
        Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
            TitleTracksPanel("The Wire", state, TitleTrackActions(onAudio = {}, onSubtitles = {}, onReset = {}))
        }
    }
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun TitleTracksPreview() {
    TracksSample(
        TitleTracksState(picked = PlaybackTracks(subtitles = "uk"), choices = TrackChoices.of(previewMediaInfo, PlaybackTracks())),
    )
}

@Preview(showBackground = true, widthDp = 360, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun TitleTracksUnreadPreview() {
    TracksSample(TitleTracksState(choices = TrackChoices(null, null), notSaved = true))
}
