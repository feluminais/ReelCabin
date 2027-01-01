package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreHoriz
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.net.CardState
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/** An entry of the menu a long press on a card opens. Off, it says [note], why, under its label. */
public class CardAction(
    public val label: String,
    public val enabled: Boolean = true,
    public val note: String? = null,
    public val onClick: () -> Unit,
)

/** The title a card stands for, as its menu's entries name it. */
public class CardTitle(public val id: Int, public val name: String, public val state: CardState?)

/**
 * What the cards' menus do. [connected]: the server is there to take a change. Without it every entry is off.
 * [onAddToCollection] is null when the server has no collections to add to.
 */
public class CardMenu(
    public val connected: Boolean,
    public val onResetProgress: (CardTitle) -> Unit,
    public val onRemoveFromContinue: (CardTitle) -> Unit,
    public val onRemoveFromRecent: (CardTitle) -> Unit,
    public val onAddToCollection: ((CardTitle) -> Unit)? = null,
)

/** A row of Home a title can be taken off. */
internal enum class HomeRow { CONTINUE, RECENT }

/** The entries for [title]'s card. [row]: the Home row it is on. Empty leaves the card without a menu. */
@Composable
internal fun CardMenu.actionsFor(title: CardTitle, row: HomeRow? = null): List<CardAction> {
    val note = if (connected) null else stringResource(R.string.card_not_connected)
    val reset = stringResource(R.string.card_reset_progress)
    val removeFromContinue = stringResource(R.string.card_remove_continue)
    val removeFromRecent = stringResource(R.string.card_remove_recent)
    val collect = stringResource(R.string.collection_add)
    return buildList {
        onAddToCollection?.let { add(CardAction(collect, connected, note) { it(title) }) }
        // Keep in step with HasProgress in CardMenu.cs.
        if (title.state?.run { anyWatched || resumes || showMarkedWatched } == true) {
            add(CardAction(reset, connected, note) { onResetProgress(title) })
        }
        when (row) {
            HomeRow.CONTINUE -> add(CardAction(removeFromContinue, connected, note) { onRemoveFromContinue(title) })
            HomeRow.RECENT -> add(CardAction(removeFromRecent, connected, note) { onRemoveFromRecent(title) })
            null -> Unit
        }
    }
}

/** A page's own menu, behind three dots. */
@Composable
internal fun MoreButton(actions: List<CardAction>, modifier: Modifier = Modifier) {
    var open by remember { mutableStateOf(false) }
    Box(modifier) {
        IconButton(onClick = { open = true }) {
            Icon(Icons.Filled.MoreHoriz, contentDescription = stringResource(R.string.title_more))
        }
        CardMenuPopup(actions, open, onDismiss = { open = false })
    }
}

@Composable
internal fun CardMenuPopup(actions: List<CardAction>, open: Boolean, onDismiss: () -> Unit) {
    ReelCabinDropdownMenu(expanded = open, onDismissRequest = onDismiss) {
        actions.forEach { action ->
            DropdownMenuItem(
                enabled = action.enabled,
                text = {
                    Column {
                        Text(action.label)
                        if (action.note != null) Text(action.note, style = MaterialTheme.typography.bodySmall)
                    }
                },
                onClick = {
                    onDismiss()
                    action.onClick()
                },
            )
        }
    }
}

/** Asks before something is lost: [question], at most one sentence on what goes, and [confirm] to do it. */
@Composable
internal fun ConfirmDialog(question: String, detail: String?, confirm: String, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = MaterialTheme.shapes.large,
        containerColor = MaterialTheme.colorScheme.surfaceContainer,
        title = { Text(question, style = MaterialTheme.typography.titleMedium) },
        text = detail?.let { { Text(it, Modifier.padding(top = 4.dp)) } },
        confirmButton = { ReelCabinTextLink(onClick = onConfirm, danger = true) { Text(confirm) } },
        dismissButton = { ReelCabinTextLink(onClick = onDismiss) { Text(stringResource(R.string.settings_cancel)) } },
    )
}
