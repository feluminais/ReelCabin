package io.github.feluminais.reelcabin.ui

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.TitleTracksState
import io.github.feluminais.reelcabin.library.TrackChoice
import io.github.feluminais.reelcabin.library.TrackChoices
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.title.Waiting

/** The audio and subtitles the built-in player starts [title] with. Each choice is kept at once. */
@OptIn(ExperimentalMaterial3Api::class) // ModalBottomSheet is still marked experimental in Material 3 1.4.
@Composable
internal fun TitleTracksSheet(title: String, state: TitleTracksState, actions: TitleTrackActions, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
    ) {
        TitleTracksPanel(title, state, actions)
    }
}

/** What picking a title's audio and subtitles does. Null follows Settings. */
internal class TitleTrackActions(
    val onAudio: (String?) -> Unit,
    val onSubtitles: (String?) -> Unit,
    val onReset: () -> Unit,
)

@Composable
internal fun TitleTracksPanel(title: String, state: TitleTracksState, actions: TitleTrackActions, modifier: Modifier = Modifier) {
    Column(
        modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .navigationBarsPadding()
            .padding(bottom = 16.dp),
    ) {
        Row(Modifier.padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(stringResource(R.string.tracks_title), style = MaterialTheme.typography.titleMedium)
                Note(title)
            }
            if (state.picked != PlaybackTracks()) {
                ReelCabinTextLink(onClick = actions.onReset) { Text(stringResource(R.string.tracks_reset)) }
            }
        }
        val choices = state.choices
        if (choices == null) Waiting() else TrackFields(state, choices, actions)
    }
}

@Composable
private fun TrackFields(state: TitleTracksState, choices: TrackChoices, actions: TitleTrackActions) {
    var picking by rememberSaveable { mutableStateOf<TrackField?>(null) }
    val audio = choices.audio ?: everyLanguage(subtitles = false).over(state.defaults.audioLanguage)
    val subtitles = choices.subtitles ?: everyLanguage(subtitles = true).over(state.defaults.subtitles)
    val playsAudio = audio.playing(state.picked.audioLanguage)
    val playsSubtitles = subtitles.playing(state.picked.subtitles)
    Column {
        ActionRow(stringResource(R.string.player_audio), trackLabel(playsAudio), { picking = TrackField.Audio })
        ActionRow(stringResource(R.string.player_subtitles), trackLabel(playsSubtitles), { picking = TrackField.Subtitles })
        if (choices.audio == null && choices.subtitles == null) {
            Note(stringResource(R.string.tracks_unread), Modifier.padding(horizontal = 16.dp))
        }
        if (state.notSaved) Note(stringResource(R.string.title_mark_not_saved), Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
    }

    when (picking) {
        TrackField.Audio -> TrackOptions(R.string.player_audio, audio, playsAudio, dismiss = { picking = null }) {
            actions.onAudio(it.toKeep())
        }
        TrackField.Subtitles -> TrackOptions(R.string.player_subtitles, subtitles, playsSubtitles, dismiss = { picking = null }) {
            actions.onSubtitles(it.toKeep())
        }
        null -> Unit
    }
}

@Composable
private fun Note(text: String, modifier: Modifier = Modifier) {
    Text(text, modifier, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

// Every language, with the one Settings has as the default. Leaving it to the player is one to pick only when Settings does.
private fun List<TrackChoice>.over(default: String?) =
    filter { it.code != null || default == null }.map { it.copy(isDefault = it.code == default) }

// What plays: the pick when it is offered, else the default.
private fun List<TrackChoice>.playing(picked: String?): String? =
    (firstOrNull { picked != null && it.code == picked } ?: firstOrNull { it.isDefault })?.code

// The default isn't kept, so it follows Settings when they change.
private fun TrackChoice.toKeep() = if (isDefault) null else code
