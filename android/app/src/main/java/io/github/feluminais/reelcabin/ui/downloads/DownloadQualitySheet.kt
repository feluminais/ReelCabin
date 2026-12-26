package io.github.feluminais.reelcabin.ui.downloads

import android.text.format.Formatter
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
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
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.downloads.DownloadChoice

/** Asks which quality to download. A tap on one starts it, and closing the sheet downloads nothing. */
@OptIn(ExperimentalMaterial3Api::class) // ModalBottomSheet is still marked experimental in Material 3 1.4.
@Composable
internal fun DownloadQualitySheet(choices: List<DownloadChoice>, onPick: (DownloadChoice) -> Unit, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
    ) {
        DownloadQualityPanel(choices, onPick)
    }
}

@Composable
internal fun DownloadQualityPanel(choices: List<DownloadChoice>, onPick: (DownloadChoice) -> Unit, modifier: Modifier = Modifier) {
    Column(
        modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .navigationBarsPadding()
            .padding(bottom = 16.dp),
    ) {
        Text(
            stringResource(R.string.downloads_quality),
            style = MaterialTheme.typography.titleMedium,
            modifier = Modifier.padding(start = 16.dp, end = 16.dp, bottom = 8.dp),
        )
        choices.forEach { choice -> ChoiceRow(choice, onPick) }
    }
}

@Composable
private fun ChoiceRow(choice: DownloadChoice, onPick: (DownloadChoice) -> Unit) {
    val height = choice.height
    val size = Formatter.formatShortFileSize(LocalContext.current, choice.sizeBytes)
    Row(
        Modifier
            .fillMaxWidth()
            .clickable(role = Role.Button) { onPick(choice) }
            .heightIn(min = 48.dp)
            .padding(horizontal = 16.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            height?.let { stringResource(R.string.player_quality_height, it) } ?: stringResource(R.string.player_quality_original),
            style = MaterialTheme.typography.bodyLarge,
            modifier = Modifier.weight(1f),
        )
        Text(
            if (height == null) size else stringResource(R.string.downloads_about_size, size),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}
