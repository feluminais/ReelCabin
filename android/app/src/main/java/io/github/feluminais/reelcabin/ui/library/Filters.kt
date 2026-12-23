package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.FilterOptions
import io.github.feluminais.reelcabin.library.RuntimeBand
import io.github.feluminais.reelcabin.library.Seen
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.library.folded
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinModeChip
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSwitch
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors

/** The number of filters that are on goes beside the icon, in the accent, so a shortened page explains itself. */
@Composable
internal fun FiltersButton(filter: TitleFilter, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val label = if (filter.count > 0) stringResource(R.string.filters_on, filter.count) else stringResource(R.string.filters)
    val tint = if (filter.count > 0) MaterialTheme.colorScheme.secondary else MaterialTheme.colorScheme.onSurfaceVariant
    Row(
        modifier
            .heightIn(min = 48.dp)
            .widthIn(min = 48.dp)
            .clip(MaterialTheme.shapes.small)
            .clickable(role = Role.Button, onClick = onClick)
            .semantics { contentDescription = label },
        horizontalArrangement = Arrangement.spacedBy(4.dp, Alignment.CenterHorizontally),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(ReelCabinIcons.Filter, contentDescription = null, tint = tint, modifier = Modifier.size(20.dp))
        if (filter.count > 0) {
            Text(
                filter.count.toString(),
                color = tint,
                style = MaterialTheme.typography.labelLarge,
                modifier = Modifier.clearAndSetSemantics {},
            )
        }
    }
}

/**
 * The filters of a page of posters. Each choice applies at once to the page behind the sheet. With [results] the page
 * lists movies and shows together, and titles that aren't on this phone.
 */
@OptIn(ExperimentalMaterial3Api::class) // ModalBottomSheet is still marked experimental in Material 3 1.4.
@Composable
internal fun FilterSheet(
    filter: TitleFilter,
    options: FilterOptions,
    onChange: (TitleFilter) -> Unit,
    onDismiss: () -> Unit,
    results: Boolean = false,
) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
    ) {
        FilterPanel(filter, options, onChange, results = results)
    }
}

@Composable
internal fun FilterPanel(
    filter: TitleFilter,
    options: FilterOptions,
    onChange: (TitleFilter) -> Unit,
    modifier: Modifier = Modifier,
    results: Boolean = false,
) {
    var picking by rememberSaveable { mutableStateOf<Int?>(null) }
    Column(
        modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .navigationBarsPadding()
            .padding(bottom = 16.dp),
    ) {
        Row(Modifier.padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.filters), style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
            ReelCabinTextLink(onClick = { onChange(filter.cleared()) }, enabled = filter.count > 0) {
                Text(stringResource(R.string.filters_clear))
            }
        }
        SeenChoice(filter.seen, onPick = { onChange(filter.copy(seen = it)) })
        if (results) DownloadedRow(filter.downloadedOnly, onChange = { onChange(filter.copy(downloadedOnly = it)) })
        ReelCabinRule(Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
        FILTER_LISTS.forEachIndexed { index, list ->
            if (results || !list.resultsOnly) ListRow(list, filter, onClick = { picking = index })
        }
    }
    picking?.let { ListPicker(FILTER_LISTS[it], filter, options, onChange, onDismiss = { picking = null }) }
}

@Composable
private fun SeenChoice(seen: Seen?, onPick: (Seen?) -> Unit, modifier: Modifier = Modifier) {
    FlowRow(
        modifier
            .padding(horizontal = 16.dp, vertical = 8.dp)
            .selectableGroup(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        (listOf(null) + Seen.entries).forEach { choice ->
            val label = when (choice) {
                null -> R.string.filter_any
                Seen.Unwatched -> R.string.filter_unwatched
                Seen.Started -> R.string.filter_started
                Seen.Watched -> R.string.filter_watched
            }
            ReelCabinModeChip(stringResource(label), selected = choice == seen, onClick = { onPick(choice) })
        }
    }
}

@Composable
private fun DownloadedRow(on: Boolean, onChange: (Boolean) -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .toggleable(on, role = Role.Switch, onValueChange = onChange)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(stringResource(R.string.downloads_done), style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f))
        ReelCabinSwitch(checked = on, onCheckedChange = null)
    }
}

/**
 * One list of the sheet: what a filter [picked] from it, how a pick goes [into] a filter, and what it offers. [find]
 * gives a list too long to scroll a search field.
 */
private class FilterList<T : Any>(
    val label: Int,
    val picked: (TitleFilter) -> T?,
    val into: TitleFilter.(T?) -> TitleFilter,
    val offered: (FilterOptions) -> List<T>,
    val resultsOnly: Boolean = false,
    val find: Boolean = false,
    val name: @Composable (T) -> String,
)

// The entries and their order are those of FilterBar.axaml and FilterBarViewModel.cs.
private val FILTER_LISTS: List<FilterList<*>> = listOf(
    FilterList(R.string.filter_type, { it.kind }, { copy(kind = it) }, { TitleKind.entries.toList() }, resultsOnly = true) {
        stringResource(if (it == TitleKind.Movie) R.string.tab_movies else R.string.tab_shows)
    },
    FilterList(R.string.filter_genre, { it.genre }, { copy(genre = it) }, { it.genres }) { it },
    FilterList(R.string.filter_actor, { it.actor }, { copy(actor = it) }, { it.actors }, find = true) { it },
    FilterList(R.string.search_director, { it.director }, { copy(director = it) }, { it.directors }, find = true) { it },
    FilterList(R.string.filter_decade, { it.decade }, { copy(decade = it) }, { it.decades }) {
        stringResource(R.string.filter_decade_value, it)
    },
    FilterList(R.string.filter_rating, { it.minRating }, { copy(minRating = it) }, { RATINGS }) {
        stringResource(R.string.filter_rating_value, it.toInt())
    },
    FilterList(R.string.filter_length, { it.runtime }, { copy(runtime = it) }, { RuntimeBand.entries.toList() }) { band ->
        band.minutes?.let { stringResource(R.string.filter_length_up_to, it) } ?: stringResource(R.string.filter_length_over)
    },
    FilterList(R.string.filter_language, { it.language }, { copy(language = it) }, { it.languages }) { TitleFilter.languageName(it) },
)

@Composable
private fun <T : Any> ListRow(list: FilterList<T>, filter: TitleFilter, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val picked = list.picked(filter)
    Row(
        modifier
            .fillMaxWidth()
            .heightIn(min = 48.dp)
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(stringResource(list.label), style = MaterialTheme.typography.bodyLarge)
        Text(
            picked?.let { list.name(it) } ?: stringResource(R.string.filter_any),
            style = MaterialTheme.typography.bodyLarge,
            color = if (picked == null) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.secondary,
            textAlign = TextAlign.End,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f),
        )
    }
}

@Composable
private fun <T : Any> ListPicker(
    list: FilterList<T>,
    filter: TitleFilter,
    options: FilterOptions,
    onChange: (TitleFilter) -> Unit,
    onDismiss: () -> Unit,
) {
    val picked = list.picked(filter)
    // A pick stays in its list when no title has it any more.
    val offered = remember(list, options, picked) { list.offered(options).let { if (picked == null || picked in it) it else it + picked } }
    PickDialog(stringResource(list.label), offered, picked, list.name, list.find, onPick = { onChange(list.into(filter, it)) }, onDismiss)
}

@Composable
private fun <T : Any> PickDialog(
    title: String,
    offered: List<T>,
    picked: T?,
    name: @Composable (T) -> String,
    find: Boolean,
    onPick: (T?) -> Unit,
    onDismiss: () -> Unit,
) {
    var text by rememberSaveable { mutableStateOf("") }
    // Only names are searched, and a name is its own label.
    val shown = remember(offered, text) { offered.filter { text.isBlank() || it.toString().folded().contains(text.folded()) } }
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(title, style = MaterialTheme.typography.titleMedium) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (find) {
                    OutlinedTextField(
                        value = text,
                        onValueChange = { text = it },
                        placeholder = { Text(stringResource(R.string.filter_find)) },
                        singleLine = true,
                        colors = reelCabinFieldColors(),
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
                LazyColumn(
                    Modifier
                        .heightIn(max = 360.dp)
                        .selectableGroup(),
                    state = rememberLazyListState(if (picked == null) 0 else offered.indexOf(picked).coerceAtLeast(0)),
                ) {
                    val choose = { choice: T? ->
                        onPick(choice)
                        onDismiss()
                    }
                    if (text.isBlank()) item { PickRow(stringResource(R.string.filter_any), picked == null, onClick = { choose(null) }) }
                    items(shown) { PickRow(name(it), it == picked, onClick = { choose(it) }) }
                    if (shown.isEmpty()) {
                        item { Text(stringResource(R.string.library_no_matches), color = MaterialTheme.colorScheme.onSurfaceVariant) }
                    }
                }
            }
        },
        confirmButton = { ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) } },
    )
}

@Composable
private fun PickRow(label: String, picked: Boolean, onClick: () -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .selectable(picked, role = Role.RadioButton, onClick = onClick)
            .padding(vertical = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(selected = picked, onClick = null)
        Text(label)
    }
}

private val RATINGS = listOf(5.0, 6.0, 7.0, 8.0, 9.0)
