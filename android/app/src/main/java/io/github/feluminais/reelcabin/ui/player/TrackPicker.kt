package io.github.feluminais.reelcabin.ui.player

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectable
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Remove
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.player.DEFAULT_SUBTITLE_POS
import io.github.feluminais.reelcabin.player.MAX_VOLUME
import io.github.feluminais.reelcabin.player.NORMAL_VOLUME
import io.github.feluminais.reelcabin.player.PlaybackTuningActions
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.Track
import io.github.feluminais.reelcabin.player.TrackKind
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSlider
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * Bottom sheet for audio & subtitle tracks, sync delay steppers, subtitle size/position, and volume boost.
 */
@Composable
internal fun TrackPicker(
    tracks: List<Track>,
    screen: PlayerScreenState,
    onAudioPick: (Int) -> Unit,
    onSubtitlePick: (Int?) -> Unit,
    tuning: PlaybackTuningActions,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    PlayerBottomSheet(onDismissRequest = onDismiss, modifier = modifier) {
        TrackPickerContent(tracks, screen, onAudioPick, onSubtitlePick, tuning)
    }
}

@Composable
internal fun TrackPickerContent(
    tracks: List<Track>,
    screen: PlayerScreenState,
    onAudioPick: (Int) -> Unit,
    onSubtitlePick: (Int?) -> Unit,
    tuning: PlaybackTuningActions,
) {
    val audio = tracks.filter { it.kind == TrackKind.Audio }
    val subtitles = tracks.filter { it.kind == TrackKind.Subtitle }
    LazyColumn(
        Modifier
            .fillMaxWidth()
            .navigationBarsPadding()
            .padding(horizontal = 20.dp),
    ) {
        item(key = KEY_TITLE) {
            Text(
                stringResource(R.string.player_tracks),
                style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.padding(bottom = 8.dp),
            )
        }
        if (audio.isNotEmpty()) {
            heading(R.string.player_audio, KEY_AUDIO)
            items(audio, key = { "audio-${it.id}" }) { TrackRow(labelOf(it), it.selected, onPick = { onAudioPick(it.id) }) }
        }
        item(key = KEY_AUDIO_TUNING) {
            AudioTuningSection(screen, tuning)
        }
        item(key = KEY_DIVIDER) {
            ReelCabinRule(Modifier.padding(vertical = 8.dp))
        }
        heading(R.string.player_subtitles, KEY_SUBTITLES)
        item(key = KEY_OFF) {
            TrackRow(
                stringResource(R.string.player_subtitles_off),
                subtitles.none(Track::selected),
                onPick = { onSubtitlePick(null) },
            )
        }
        items(subtitles, key = { "subtitle-${it.id}" }) { TrackRow(labelOf(it), it.selected, onPick = { onSubtitlePick(it.id) }) }
        item(key = KEY_SUB_TUNING) {
            SubtitleTuningSection(screen, tuning)
            Spacer(Modifier.height(16.dp))
        }
    }
}

@Composable
private fun AudioTuningSection(screen: PlayerScreenState, tuning: PlaybackTuningActions) {
    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        DelayStepperRow(
            label = stringResource(R.string.player_audio_delay),
            seconds = screen.audioDelayS,
            onChange = tuning::onAudioDelayChange,
        )
        PercentRow(
            label = stringResource(R.string.player_volume_boost),
            percent = screen.volumeBoost,
            usual = NORMAL_VOLUME,
            range = NORMAL_VOLUME..MAX_VOLUME,
            onChange = tuning::onVolumeBoostChange,
        )
    }
}

@Composable
private fun SubtitleTuningSection(screen: PlayerScreenState, tuning: PlaybackTuningActions) {
    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        DelayStepperRow(
            label = stringResource(R.string.player_subtitle_delay),
            seconds = screen.subtitleDelayS,
            onChange = tuning::onSubtitleDelayChange,
        )
        PercentRow(
            label = stringResource(R.string.player_subtitle_size),
            percent = (screen.subtitleScale * PERCENT).roundToInt(),
            usual = PERCENT,
            range = MIN_SUB_SIZE..MAX_SUB_SIZE,
            onChange = { tuning.onSubtitleScaleChange(it / PERCENT.toDouble()) },
        )
        PercentRow(
            label = stringResource(R.string.player_subtitle_position),
            percent = screen.subtitlePos,
            usual = DEFAULT_SUBTITLE_POS,
            range = 0..DEFAULT_SUBTITLE_POS,
            onChange = tuning::onSubtitlePosChange,
        )
    }
}

@Composable
private fun DelayStepperRow(label: String, seconds: Double, onChange: (Double) -> Unit) {
    val formatted = formatDelay(seconds)
    Row(
        Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(label, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
        if (abs(seconds) >= DELAY_EPSILON) {
            ReelCabinTextLink(onClick = { onChange(0.0) }) { Text(stringResource(R.string.player_reset)) }
        }
        IconButton(onClick = { onChange(seconds - DELAY_STEP_S) }) {
            Icon(Icons.Rounded.Remove, contentDescription = null)
        }
        Text(
            stringResource(R.string.player_delay_seconds, formatted),
            style = MaterialTheme.typography.labelLarge,
        )
        IconButton(onClick = { onChange(seconds + DELAY_STEP_S) }) {
            Icon(Icons.Rounded.Add, contentDescription = null)
        }
    }
}

/** A percentage on a row of marks, with a way back to [usual]. */
@Composable
private fun PercentRow(label: String, percent: Int, usual: Int, range: IntRange, onChange: (Int) -> Unit) {
    val shown = stringResource(R.string.player_boost_percent, percent)
    Column(Modifier.fillMaxWidth()) {
        // As tall as Reset, which would otherwise push the slider down from under the finger when it appears.
        Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
            if (percent != usual) {
                ReelCabinTextLink(onClick = { onChange(usual) }) { Text(stringResource(R.string.player_reset)) }
            }
            Text(shown, style = MaterialTheme.typography.labelLarge)
        }
        ReelCabinSlider(
            value = percent,
            onValueChange = onChange,
            range = range,
            step = PERCENT_STEP,
            usual = usual,
            modifier = Modifier.semantics {
                contentDescription = label
                // Without it a screen reader says the nearest mark, as "135.0".
                stateDescription = shown
            },
        )
    }
}

private fun formatDelay(seconds: Double): String {
    val clean = if (abs(seconds) < DELAY_EPSILON) 0.0 else seconds
    val sign = if (clean > 0.0) "+" else ""
    return "$sign${String.format(Locale.ROOT, "%.1f", clean)}"
}

private fun LazyListScope.heading(text: Int, key: String) {
    item(key = key) {
        Text(
            stringResource(text),
            style = MaterialTheme.typography.titleSmall,
            color = MaterialTheme.colorScheme.secondary,
            modifier = Modifier.padding(top = 12.dp, bottom = 4.dp),
        )
    }
}

@Composable
private fun TrackRow(label: String, selected: Boolean, onPick: () -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp)
            .selectable(selected = selected, role = Role.RadioButton, onClick = onPick),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(selected = selected, onClick = null)
        Text(label, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.padding(start = 12.dp))
    }
}

/** The track's own title and its language, as the file names them, or its number when it names neither. */
@Composable
private fun labelOf(track: Track): String =
    listOfNotNull(track.title, track.language?.uppercase(Locale.ROOT)).joinToString(" · ").ifEmpty {
        stringResource(R.string.player_track, track.id)
    }

private const val KEY_TITLE = "title"
private const val KEY_AUDIO = "audio"
private const val KEY_AUDIO_TUNING = "audio-tuning"
private const val KEY_DIVIDER = "divider"
private const val KEY_SUBTITLES = "subtitles"
private const val KEY_OFF = "off"
private const val KEY_SUB_TUNING = "sub-tuning"
private const val DELAY_STEP_S = 0.1
private const val DELAY_EPSILON = 0.01
private const val MIN_SUB_SIZE = 50
private const val MAX_SUB_SIZE = 200
private const val PERCENT = 100
private const val PERCENT_STEP = 5
