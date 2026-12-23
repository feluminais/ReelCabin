package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Check
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import io.github.feluminais.reelcabin.ui.theme.folder
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors

/** A collection as a folder the size of a poster card: its photo, else up to four of its titles' posters. */
@Composable
internal fun CollectionTile(
    collection: CollectionView,
    images: ImageLoader,
    onClick: (() -> Unit)?,
    modifier: Modifier = Modifier,
    actions: List<CardAction> = emptyList(),
) {
    val count = collection.titles.size + collection.saved.size
    PictureCard(
        name = collection.name,
        detail = pluralStringResource(R.plurals.collection_titles, count, count),
        onClick = onClick,
        modifier = modifier,
        actions = actions,
    ) {
        CollectionFolder(collection, images, collection.look.color, Modifier.fillMaxWidth())
    }
}

/** The folder itself, in [color] as a [CollectionLook] has it. */
@Composable
internal fun CollectionFolder(collection: CollectionView, images: ImageLoader, color: String?, modifier: Modifier = Modifier) {
    Box(
        modifier
            .aspectRatio(POSTER_RATIO)
            .folder(folderColor(color) ?: MaterialTheme.colorScheme.folder, TAB_WIDTH, TAB_HEIGHT, FOLDER_CORNER)
            .padding(start = FOLDER_EDGE, top = TAB_HEIGHT + FOLDER_EDGE, end = FOLDER_EDGE, bottom = FOLDER_EDGE),
    ) {
        if (collection.posterPath != null) {
            Picture(collection.posterPath, images, Modifier.fillMaxSize())
        } else {
            Posters(collection.titles.take(POSTERS).map { it.posterPath }, images)
        }
    }
}

@Composable
private fun Posters(paths: List<String?>, images: ImageLoader) {
    Column(verticalArrangement = Arrangement.spacedBy(POSTER_GAP)) {
        repeat(POSTERS / 2) { row ->
            Row(Modifier.weight(1f), horizontalArrangement = Arrangement.spacedBy(POSTER_GAP)) {
                repeat(2) { column ->
                    val at = row * 2 + column
                    Box(Modifier.weight(1f).fillMaxHeight()) {
                        if (at < paths.size) Picture(paths[at], images, Modifier.fillMaxSize())
                    }
                }
            }
        }
    }
}

@Composable
private fun Picture(path: String?, images: ImageLoader, modifier: Modifier = Modifier) {
    PosterFill(path, images, modifier.clip(MaterialTheme.shapes.extraSmall))
}

/** Asks for a collection's name: [name] to start with, and [confirm] on the button that takes it. A name in [taken] isn't. */
@Composable
internal fun CollectionNameDialog(
    title: String,
    name: String,
    confirm: String,
    onConfirm: (String) -> Unit,
    onDismiss: () -> Unit,
    taken: List<String> = emptyList(),
) {
    var text by rememberSaveable { mutableStateOf(name) }
    val focus = remember { FocusRequester() }
    val used = taken.any { it.equals(text.trim(), ignoreCase = true) }
    val good = text.isNotBlank() && !used
    val take = { if (good) onConfirm(text.trim()) }
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(title, style = MaterialTheme.typography.titleMedium) },
        text = {
            // In here, where the field is: the dialog's window is drawn after what is around it.
            LaunchedEffect(focus) { focus.requestFocus() }
            OutlinedTextField(
                value = text,
                onValueChange = { text = it.take(MAX_NAME_LENGTH) },
                label = { Text(stringResource(R.string.settings_rename_label)) },
                singleLine = true,
                isError = used,
                supportingText = if (used) ({ Text(stringResource(R.string.collection_name_used)) }) else null,
                keyboardOptions = KeyboardOptions(KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { take() }),
                colors = reelCabinFieldColors(),
                modifier = Modifier
                    .fillMaxWidth()
                    .focusRequester(focus),
            )
        },
        confirmButton = {
            ReelCabinTextLink(onClick = take, enabled = good) { Text(confirm) }
        },
        dismissButton = { ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) } },
    )
}

/**
 * The collections, with a check on each that holds the title [titleId]. One without it takes the title and one with it
 * lets it go. Without a connection the list is there to read, and says why it can't change.
 */
@Composable
internal fun AddToCollectionDialog(
    titleId: Int,
    collections: List<CollectionView>,
    connected: Boolean,
    onToggle: (collection: CollectionView, holds: Boolean) -> Unit,
    onNew: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(stringResource(R.string.collection_add), style = MaterialTheme.typography.titleMedium)
                if (!connected) {
                    Text(
                        stringResource(R.string.card_not_connected),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        },
        text = {
            LazyColumn(Modifier.alpha(if (connected) 1f else OFF_ALPHA)) {
                item(key = NEW) {
                    PickRow(stringResource(R.string.collection_new), connected, onNew) { Icon(Icons.Filled.Add, contentDescription = null) }
                }
                items(collections, key = { it.id }) { collection ->
                    val holds = collection.titles.any { it.titleId == titleId }
                    ReelCabinRule()
                    PickRow(collection.name, connected, { onToggle(collection, holds) }, Modifier.semantics { selected = holds }) {
                        if (holds) Icon(Icons.Filled.Check, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
                    }
                }
            }
        },
        confirmButton = { ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) } },
    )
}

@Composable
private fun PickRow(
    text: String,
    enabled: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    mark: @Composable () -> Unit,
) {
    Row(
        modifier
            .fillMaxWidth()
            .clickable(enabled = enabled, role = Role.Button, onClick = onClick)
            .heightIn(min = 48.dp)
            .padding(vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(24.dp), contentAlignment = Alignment.Center) { mark() }
        Text(
            text,
            style = MaterialTheme.typography.bodyLarge,
            color = MaterialTheme.colorScheme.onSurface,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

// Keep in step with MaxNameLength in CollectionStore.cs.
private const val MAX_NAME_LENGTH = 100
private const val POSTERS = 4

// Keep in step with CollectionFolder.axaml. The tab is a little narrower there than on a tile this small.
private val TAB_WIDTH = 48.dp
private val TAB_HEIGHT = 12.dp
private val FOLDER_CORNER = 8.dp
private val FOLDER_EDGE = 6.dp
private val POSTER_GAP = 3.dp
private const val OFF_ALPHA = 0.5f
private const val NEW = "new"
