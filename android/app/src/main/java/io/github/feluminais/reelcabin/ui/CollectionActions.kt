package io.github.feluminais.reelcabin.ui

import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil3.ImageLoader
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.CollectionEvent
import io.github.feluminais.reelcabin.library.CollectionsViewModel
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.ui.library.AddToCollectionDialog
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.CollectionNameDialog
import io.github.feluminais.reelcabin.ui.library.ConfirmDialog
import io.github.feluminais.reelcabin.ui.library.FolderColorDialog
import kotlinx.coroutines.flow.SharedFlow

/** What the collections ask in a dialog before they change. Each keeps what the viewer saw, whose revision the edit names. */
private sealed interface Asking {
    data class New(val title: CardTitle?) : Asking

    data class Add(val title: CardTitle) : Asking

    data class Rename(val collection: CollectionView) : Asking

    data class Delete(val collection: CollectionView) : Asking

    data class FolderColor(val collection: CollectionView) : Asking
}

/** How the pages change collections. [onAdd] is null when the server has none to change. */
internal class CollectionActions(val edits: CollectionEdits, val onAdd: ((CardTitle) -> Unit)?)

/**
 * The collections' dialogs, which any page can open, and the messages after an edit. [onDelete] runs once a
 * collection deleted on this phone is gone.
 */
@Composable
internal fun rememberCollectionActions(
    collections: CollectionsViewModel,
    images: ImageLoader,
    snackbars: SnackbarHostState,
    connected: Boolean,
    onDelete: (collectionId: Int) -> Unit,
): CollectionActions {
    val state by collections.state.collectAsStateWithLifecycle()
    val list = state.list.orEmpty()
    var asking by remember { mutableStateOf<Asking?>(null) }
    CollectionMessages(collections.events, snackbars, onDelete)
    EditDialogs(
        asking,
        list,
        onCreate = collections::onCreate,
        onRename = collections::onRename,
        onDelete = collections::onDelete,
        onAsk = { asking = it },
    )
    (asking as? Asking.Add)?.let { (title) ->
        AddToCollectionDialog(
            title.id,
            list,
            connected,
            onToggle = { collection, holds ->
                asking = null
                if (holds) collections.onRemove(collection, title.id) else collections.onAdd(collection, title.id)
            },
            onNew = { asking = Asking.New(title) },
            onDismiss = { asking = null },
        )
    }
    (asking as? Asking.FolderColor)?.let { (collection) ->
        FolderColorDialog(
            collection,
            images,
            onSave = { color ->
                asking = null
                collections.onColor(collection.id, color)
            },
            onDismiss = { asking = null },
        )
    }
    return CollectionActions(
        CollectionEdits(
            connected,
            onNew = { asking = Asking.New(null) },
            onRename = { asking = Asking.Rename(it) },
            onDelete = { asking = Asking.Delete(it) },
            onRemove = collections::onRemove,
            onFolderColor = { asking = Asking.FolderColor(it) },
            order = CollectionOrder(collections::onSort, collections::onReorder, collections::onReorderTitles),
        ),
        onAdd = if (state.list == null) null else ({ asking = Asking.Add(it) }),
    )
}

@Composable
private fun EditDialogs(
    asking: Asking?,
    list: List<CollectionView>,
    onCreate: (name: String, titleId: Int?) -> Unit,
    onRename: (CollectionView, name: String) -> Unit,
    onDelete: (CollectionView) -> Unit,
    onAsk: (Asking?) -> Unit,
) {
    val dismiss = { onAsk(null) }
    when (asking) {
        null, is Asking.Add, is Asking.FolderColor -> Unit
        is Asking.New -> CollectionNameDialog(
            title = stringResource(R.string.collection_new),
            name = "",
            confirm = stringResource(R.string.collection_create),
            onConfirm = { name ->
                dismiss()
                onCreate(name, asking.title?.id)
            },
            onDismiss = dismiss,
            taken = list.map { it.name },
        )
        is Asking.Rename -> CollectionNameDialog(
            title = stringResource(R.string.collection_rename),
            name = asking.collection.name,
            confirm = stringResource(R.string.settings_rename_save),
            onConfirm = { name ->
                dismiss()
                onRename(asking.collection, name)
            },
            onDismiss = dismiss,
            taken = list.filter { it.id != asking.collection.id }.map { it.name },
        )
        is Asking.Delete -> ConfirmDialog(
            question = stringResource(R.string.collection_delete_question, asking.collection.name),
            detail = stringResource(R.string.collection_delete_detail),
            confirm = stringResource(R.string.collection_delete_confirm),
            onConfirm = {
                dismiss()
                onDelete(asking.collection)
            },
            onDismiss = dismiss,
        )
    }
}

@Composable
private fun CollectionMessages(
    events: SharedFlow<CollectionEvent>,
    snackbars: SnackbarHostState,
    onDelete: (collectionId: Int) -> Unit,
) {
    val resources = LocalResources.current
    val deleted by rememberUpdatedState(onDelete)
    LaunchedEffect(events, resources) {
        events.collect { event ->
            when (event) {
                is CollectionEvent.Added -> snackbars.showSnackbar(resources.getString(R.string.collection_added, event.collection))
                is CollectionEvent.Removed -> snackbars.showSnackbar(resources.getString(R.string.collection_removed, event.collection))
                is CollectionEvent.Deleted -> deleted(event.id)
                CollectionEvent.ChangedElsewhere -> snackbars.showSnackbar(resources.getString(R.string.collection_changed_elsewhere))
                CollectionEvent.DeletedElsewhere -> snackbars.showSnackbar(resources.getString(R.string.collection_deleted_elsewhere))
                CollectionEvent.ServerBehind -> snackbars.showSnackbar(resources.getString(R.string.connection_server_behind))
                CollectionEvent.NotSaved -> snackbars.showSnackbar(resources.getString(R.string.title_mark_not_saved))
            }
        }
    }
}
