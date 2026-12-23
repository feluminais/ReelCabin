package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.TitleKey
import io.github.feluminais.reelcabin.library.key
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.ui.SavedTitles
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/** What is known of a title the library doesn't have. There is nothing to play, so it opens as a sheet over the page. */
@OptIn(ExperimentalMaterial3Api::class) // ModalBottomSheet is still marked experimental in Material 3 1.4.
@Composable
internal fun OnlineTitleSheet(title: SearchCandidate, images: ImageLoader, onDismiss: () -> Unit, saved: SavedTitles? = null) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
    ) {
        OnlineTitleDetails(title, images, saved = saved)
    }
}

@Composable
internal fun OnlineTitleDetails(title: SearchCandidate, images: ImageLoader, modifier: Modifier = Modifier, saved: SavedTitles? = null) {
    Column(
        modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .navigationBarsPadding()
            .padding(start = 16.dp, end = 16.dp, bottom = 24.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp), verticalAlignment = Alignment.CenterVertically) {
            PosterImage(title.posterPath, images, Modifier.width(SHEET_POSTER))
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(title.name, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
                val kind = stringResource(if (title.kind == TitleKind.Show) R.string.online_show else R.string.online_movie)
                Text(
                    listOfNotNull(title.year?.toString(), kind).joinToString(" · "),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                RatingsRow(title.imdbRating, title.tmdbRating)
                Text(
                    stringResource(R.string.online_not_in_library),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        if (saved != null) SaveButton(title.key, saved)
        title.overview?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.bodyMedium) }
    }
}

/** Saves the title or takes it off Saved, with why it can't or didn't beside it. */
@Composable
private fun SaveButton(title: TitleKey, saved: SavedTitles, modifier: Modifier = Modifier) {
    val state = saved.state
    val holds = state.holds(title)
    val busy = title in state.busy
    FlowRow(modifier, Arrangement.spacedBy(12.dp), itemVerticalAlignment = Alignment.CenterVertically) {
        ReelCabinSecondaryButton(onClick = { saved.onToggle(title) }, enabled = saved.connected && !busy) {
            Text(stringResource(if (holds) R.string.saved_remove else if (busy) R.string.saved_saving else R.string.saved_save))
        }
        val note = when {
            !saved.connected -> R.string.card_not_connected
            state.notSaved == title -> R.string.title_mark_not_saved
            else -> null
        }
        note?.let {
            Text(stringResource(it), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

/** Where the online titles go: that the server is [looking], or that it couldn't, with Retry where asking again helps. */
@Composable
internal fun OnlineNote(looking: Boolean, modifier: Modifier = Modifier, onRetry: (() -> Unit)? = null) {
    Row(
        modifier.heightIn(min = 48.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (looking) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
        Text(
            stringResource(if (looking) R.string.search_looking_online else R.string.search_online_failed),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        if (!looking && onRetry != null) ReelCabinTextLink(onClick = onRetry) { Text(stringResource(R.string.library_retry)) }
    }
}

private val SHEET_POSTER = 96.dp
