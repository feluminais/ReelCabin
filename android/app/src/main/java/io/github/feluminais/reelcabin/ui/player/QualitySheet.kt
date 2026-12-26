package io.github.feluminais.reelcabin.ui.player

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.player.ConnectionReader
import io.github.feluminais.reelcabin.player.QualityActions
import io.github.feluminais.reelcabin.player.QualityMenu
import io.github.feluminais.reelcabin.player.QualityPick
import io.github.feluminais.reelcabin.player.QualityProblem
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import java.text.DecimalFormat
import kotlin.math.roundToInt

/** The qualities of the film, and how it is arriving. Closing it ends a speed test. */
@Composable
internal fun QualitySheet(
    menu: QualityMenu,
    connection: ConnectionReader,
    actions: QualityActions,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    DisposableEffect(actions) {
        actions.onQualityShown(true)
        onDispose { actions.onQualityShown(false) }
    }
    PlayerBottomSheet(onDismissRequest = onDismiss, modifier = modifier, opensWhole = true) {
        QualitySheetContent(menu, connection, actions)
    }
}

@Composable
internal fun QualitySheetContent(
    menu: QualityMenu,
    connection: ConnectionReader,
    actions: QualityActions,
    modifier: Modifier = Modifier,
) {
    Column(modifier.fillMaxWidth().navigationBarsPadding().padding(horizontal = 20.dp).verticalScroll(rememberScrollState())) {
        Text(stringResource(R.string.player_quality), style = MaterialTheme.typography.titleMedium)
        ConnectionRow(menu, connection, actions)
        menu.problem?.let { problem ->
            Text(
                stringResource(problemLabel(problem)),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.error,
                modifier = Modifier.padding(bottom = 8.dp).semantics { liveRegion = LiveRegionMode.Polite },
            )
        }
        Column(Modifier.selectableGroup()) {
            // What Auto stands for is known once it is what plays.
            val auto = if (menu.picked == QualityPick.AUTO && !menu.changing) {
                stringResource(R.string.player_quality_auto_height, menu.height)
            } else {
                stringResource(R.string.player_quality_auto)
            }
            QualityRow(auto, QualityPick.AUTO, bitsPerSecond = null, menu, actions)
            QualityRow(
                stringResource(R.string.player_quality_original),
                QualityPick.ORIGINAL,
                menu.offer.sourceBitsPerSecond,
                menu,
                actions,
            )
            menu.offer.choices.forEach { choice ->
                QualityRow(stringResource(R.string.player_quality_height, choice.height), choice.id, choice.bitsPerSecond, menu, actions)
            }
        }
        Spacer(Modifier.height(16.dp))
    }
}

/** How the film arrives now, or how fast it could: the last test made while this shows. */
@Composable
private fun ConnectionRow(menu: QualityMenu, connection: ConnectionReader, actions: QualityActions) {
    var tested by remember { mutableStateOf(false) }
    LaunchedEffect(menu.testing) { if (menu.testing) tested = true }
    val stats = rememberConnectionStats(connection)
    val speed = menu.speed
    val text = when {
        menu.testing -> stringResource(R.string.player_quality_testing)
        tested && speed != null -> stringResource(R.string.player_quality_tested, mbps(speed.bitsPerSecond), speed.delayMs)
        stats != null -> stringResource(R.string.player_quality_arriving, mbps(stats.bytesPerS * BITS), stats.bufferedS.roundToInt())
        else -> ""
    }
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
        Text(
            text,
            style = MaterialTheme.typography.bodyMedium.copy(fontFeatureSettings = "tnum"),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.weight(1f),
        )
        // Its text ends where the bitrates below do.
        val atTheEdge = Modifier.offset(x = 12.dp)
        when {
            menu.testing -> ReelCabinTextLink(actions::onSpeedTestCancelled, atTheEdge) {
                Text(stringResource(R.string.player_quality_cancel))
            }
            menu.canTest -> ReelCabinTextLink(actions::onSpeedTest, atTheEdge) { Text(stringResource(R.string.player_quality_test)) }
        }
    }
}

@Composable
private fun QualityRow(label: String, pick: String, bitsPerSecond: Long?, menu: QualityMenu, actions: QualityActions) {
    val selected = menu.picked == pick
    Row(
        Modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp)
            .selectable(selected = selected, role = Role.RadioButton, onClick = { actions.onQualityPicked(pick) }),
        Arrangement.spacedBy(12.dp),
        Alignment.CenterVertically,
    ) {
        RadioButton(selected = selected, onClick = null)
        FlowRow(Modifier.weight(1f), Arrangement.spacedBy(8.dp), itemVerticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            if (menu.recommended == pick) {
                Text(
                    stringResource(R.string.player_quality_recommended),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.secondary,
                )
            }
        }
        if (selected && menu.changing) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
        if (bitsPerSecond != null) {
            Text(
                stringResource(R.string.player_quality_mbps, mbps(bitsPerSecond)),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

private fun problemLabel(problem: QualityProblem): Int = when (problem) {
    QualityProblem.Busy -> R.string.player_quality_busy
    QualityProblem.TestedTooOften -> R.string.player_quality_tested_often
    QualityProblem.Unreachable -> R.string.player_unreachable
    QualityProblem.Failed -> R.string.player_quality_failed
}

private fun mbps(bitsPerSecond: Long): String = DecimalFormat("0.#").format(bitsPerSecond / BITS_PER_MB)

private const val BITS = 8
private const val BITS_PER_MB = 1_000_000.0
