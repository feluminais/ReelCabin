package io.github.feluminais.reelcabin.ui.party

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.party.PartyBar
import io.github.feluminais.reelcabin.party.PartyBarActions
import io.github.feluminais.reelcabin.party.PartyLine
import io.github.feluminais.reelcabin.party.PartyNotice
import io.github.feluminais.reelcabin.party.PartyPerson
import io.github.feluminais.reelcabin.ui.theme.ReelCabinButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/**
 * The watch-together bar across the top of the screen: the title, who is in the room and what each player is doing,
 * what everyone waits for, and the host's buttons. It keeps itself clear of the status bar.
 */
@Composable
public fun PartyBarView(bar: PartyBar, actions: PartyBarActions, modifier: Modifier = Modifier) {
    Surface(modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.surfaceContainerLow) {
        Column(Modifier.fillMaxWidth()) {
            Column(
                Modifier
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))
                    .padding(start = 16.dp, end = 8.dp, top = 4.dp, bottom = 8.dp),
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(bar.title, style = MaterialTheme.typography.titleSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            peopleText(bar.people),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = 2,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    ReelCabinTextLink(onClick = actions::onLeave, danger = true) { Text(stringResource(R.string.party_leave)) }
                }
                bar.line?.let { line ->
                    Text(
                        lineText(line),
                        style = MaterialTheme.typography.bodyMedium,
                        color = if (line == PartyLine.OutOfSync) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurface,
                    )
                }
                FlowRow(
                    Modifier.padding(top = 4.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    itemVerticalAlignment = Alignment.CenterVertically,
                ) {
                    if (bar.showStart) {
                        ReelCabinButton(onClick = actions::onStart, enabled = bar.inStep) { Text(stringResource(R.string.party_start)) }
                    }
                    if (bar.showContinue) {
                        ReelCabinButton(onClick = actions::onContinue, enabled = bar.inStep) {
                            Text(stringResource(R.string.party_continue))
                        }
                    }
                    if (bar.showNextEpisode) {
                        ReelCabinButton(onClick = actions::onNextEpisode, enabled = bar.inStep) {
                            Text(stringResource(R.string.player_next))
                        }
                    }
                    ControlView(bar, actions::onToggleControl)
                }
            }
            ReelCabinRule()
        }
    }
}

/** Who may play, pause and seek: a button that switches it for the host, a label for a guest. */
@Composable
private fun ControlView(bar: PartyBar, onToggle: () -> Unit) {
    val who = when (bar.control) {
        PartyControl.Anyone -> R.string.party_anyone
        PartyControl.HostOnly -> R.string.party_host_only
        PartyControl.Unknown -> return
    }
    val text = if (bar.playbackRestricted) {
        stringResource(R.string.party_playback_restricted)
    } else {
        stringResource(R.string.party_control, stringResource(who))
    }
    if (bar.canChangeControl) {
        ReelCabinSecondaryButton(onClick = onToggle, enabled = bar.inStep) { Text(text) }
    } else {
        Text(text, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

// "Sam (Playing), Anna (Ready)". A state this app has no word for leaves the name alone.
@Composable
private fun peopleText(people: List<PartyPerson>): String {
    val resources = LocalResources.current
    val states = MemberState.entries.associateWith { stateText(it) }
    return people.joinToString(", ") { person ->
        states[person.state]?.let { resources.getString(R.string.party_person, person.name, it) } ?: person.name
    }
}

@Composable
private fun stateText(state: MemberState): String? = when (state) {
    MemberState.Loading -> stringResource(R.string.party_loading)
    MemberState.Ready -> stringResource(R.string.party_ready)
    MemberState.Playing -> stringResource(R.string.party_playing)
    MemberState.Buffering -> stringResource(R.string.party_buffering)
    MemberState.Ended -> stringResource(R.string.party_finished)
    MemberState.Unknown -> null
}

@Composable
private fun lineText(line: PartyLine): String = when (line) {
    PartyLine.OutOfSync -> stringResource(R.string.party_out_of_sync)
    is PartyLine.WaitingFor -> stringResource(R.string.party_waiting_for, line.name)
    is PartyLine.Notice -> when (line.notice) {
        PartyNotice.HostOnly -> stringResource(R.string.party_host_only_notice)
        PartyNotice.PlaybackRestricted -> stringResource(R.string.party_playback_restricted)
    }
}
