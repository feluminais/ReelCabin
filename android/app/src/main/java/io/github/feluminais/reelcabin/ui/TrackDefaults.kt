package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalLocale
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.PlaybackSettingsActions
import io.github.feluminais.reelcabin.library.TrackChoice
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import java.text.Collator
import java.util.Locale

@Composable
internal fun TrackDefaults(tracks: PlaybackTracks, actions: PlaybackSettingsActions) {
    var picking by rememberSaveable { mutableStateOf<TrackField?>(null) }
    ActionRow(stringResource(R.string.settings_audio_language), trackLabel(tracks.audioLanguage), { picking = TrackField.Audio })
    ActionRow(stringResource(R.string.player_subtitles), trackLabel(tracks.subtitles), { picking = TrackField.Subtitles })

    when (picking) {
        TrackField.Audio -> TrackOptions(
            R.string.settings_audio_language,
            everyLanguage(subtitles = false),
            tracks.audioLanguage,
            dismiss = { picking = null },
            choose = { actions.onAudioLanguageChange(it.code) },
        )
        TrackField.Subtitles -> TrackOptions(
            R.string.player_subtitles,
            everyLanguage(subtitles = true),
            tracks.subtitles,
            dismiss = { picking = null },
            choose = { actions.onSubtitlesChange(it.code) },
        )
        null -> Unit
    }
}

internal enum class TrackField { Audio, Subtitles }

@Composable
internal fun trackLabel(code: String?): String = when (code) {
    null -> stringResource(R.string.settings_track_default)
    PlaybackTracks.OFF -> stringResource(R.string.player_subtitles_off)
    PlaybackTracks.ON -> stringResource(R.string.settings_subtitles_on)
    else -> Locale.forLanguageTag(code).getDisplayLanguage(LocalLocale.current.platformLocale)
}

private val TopLanguageCodes = listOf("en", "uk", "es", "fr", "de", "ja", "ko", "zh", "it", "pt", "pl")

/** Every language to pick, after leaving it to the player and, for [subtitles], Off and On. The most likely come first. */
@Composable
internal fun everyLanguage(subtitles: Boolean): List<TrackChoice> {
    val locale = LocalLocale.current.platformLocale
    return remember(locale, subtitles) {
        val collator = Collator.getInstance(locale)
        val available = Locale.getISOLanguages().distinct()
            .filterNot { it.equals("ru", ignoreCase = true) }
            .toMutableSet()
        val top = TopLanguageCodes.filter { available.remove(it) }
        val rest = available.sortedWith(compareBy(collator) { Locale.forLanguageTag(it).getDisplayLanguage(locale) })
        buildList {
            add(null)
            if (subtitles) addAll(listOf(PlaybackTracks.OFF, PlaybackTracks.ON))
            addAll(top)
            addAll(rest)
        }.map { TrackChoice(it) }
    }
}

/** One of [options], picked in a dialog. The one that plays when nothing is picked is tagged. */
@Composable
internal fun TrackOptions(title: Int, options: List<TrackChoice>, selected: String?, dismiss: () -> Unit, choose: (TrackChoice) -> Unit) {
    AlertDialog(
        onDismissRequest = dismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(stringResource(title), style = MaterialTheme.typography.titleMedium) },
        text = {
            LazyColumn(
                Modifier.heightIn(max = 360.dp).selectableGroup(),
                state = rememberLazyListState(options.indexOfFirst { it.code == selected }.coerceAtLeast(0)),
            ) {
                items(options) { option ->
                    TrackOption(option, option.code == selected) {
                        choose(option)
                        dismiss()
                    }
                }
            }
        },
        confirmButton = { ReelCabinTextLink(onClick = dismiss) { Text(stringResource(R.string.settings_cancel)) } },
    )
}

@Composable
private fun TrackOption(option: TrackChoice, selected: Boolean, onPick: () -> Unit) {
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    Row(
        Modifier.fillMaxWidth().selectable(selected, role = Role.RadioButton, onClick = onPick).padding(vertical = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(selected = selected, onClick = null)
        Column(Modifier.weight(1f)) {
            Text(trackLabel(option.code))
            option.detail?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = muted) }
        }
        if (option.isDefault) Text(stringResource(R.string.media_default), style = MaterialTheme.typography.bodySmall, color = muted)
    }
}
