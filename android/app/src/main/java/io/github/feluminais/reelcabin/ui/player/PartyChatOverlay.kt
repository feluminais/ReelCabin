package io.github.feluminais.reelcabin.ui.player

import androidx.annotation.StringRes
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.Send
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.runtime.toMutableStateList
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.party.PartyChatActions
import io.github.feluminais.reelcabin.party.PartyChatLine
import io.github.feluminais.reelcabin.party.PartyChatView
import io.github.feluminais.reelcabin.party.SayOutcome
import io.github.feluminais.reelcabin.ui.theme.reelCabinFieldColors

/** The room's chat for the player: its bubbles, and the view in the room's sheet. */
public class PartyChatOverlay(public val view: PartyChatView, public val actions: PartyChatActions)

/**
 * The newest [lines] over the video, each fading in and out. A tap opens the chat, unless [onClick] is null.
 *
 * @param maxLines how much of a long message is shown.
 */
@Composable
internal fun ChatBubbles(lines: List<PartyChatLine>, onClick: (() -> Unit)?, modifier: Modifier = Modifier, maxLines: Int = 2) {
    val bubbles = remember { lines.map { Bubble(it, visible = true) }.toMutableStateList() }
    LaunchedEffect(lines) {
        bubbles.removeAll { it.gone }
        // A line can come back, even while it fades: a low screen shows the newest alone while the controls are up.
        bubbles.forEach { bubble -> bubble.visible.targetState = lines.any { it.id == bubble.line.id } }
        bubbles += lines.filter { line -> bubbles.none { it.line.id == line.id } }.map { Bubble(it, visible = false) }
        bubbles.sortBy { it.line.id }
    }
    Column(modifier.widthIn(max = BUBBLE_WIDTH), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        bubbles.forEach { bubble ->
            key(bubble.line.id) {
                AnimatedVisibility(bubble.visible, enter = fadeIn(tween(BUBBLE_IN_MS)), exit = fadeOut(tween(BUBBLE_OUT_MS))) {
                    BubbleText(bubble.line, onClick, maxLines)
                }
            }
        }
    }
}

/** A line on its way in, shown, or on its way out. */
@Stable
private class Bubble(val line: PartyChatLine, visible: Boolean) {
    val visible: MutableTransitionState<Boolean> = MutableTransitionState(visible).apply { targetState = true }

    val gone: Boolean get() = this.visible.isIdle && !this.visible.currentState
}

@Composable
private fun BubbleText(line: PartyChatLine, onClick: (() -> Unit)?, maxLines: Int) {
    val shape = RoundedCornerShape(8.dp)
    val openChat = stringResource(R.string.party_chat)
    val nameColor = MaterialTheme.colorScheme.secondary
    Text(
        buildAnnotatedString {
            line.name?.let {
                withStyle(SpanStyle(color = nameColor, fontWeight = FontWeight.SemiBold)) { append(it) }
                append("  ")
            }
            append(line.text)
        },
        style = if (line.isEvent) MaterialTheme.typography.bodySmall else MaterialTheme.typography.bodyMedium,
        color = Color.White,
        maxLines = maxLines,
        overflow = TextOverflow.Ellipsis,
        modifier = Modifier
            .clip(shape)
            .background(Color.Black.copy(alpha = BUBBLE_SHADE))
            .border(1.dp, Color.White.copy(alpha = BUBBLE_BORDER), shape)
            .then(if (onClick == null) Modifier else Modifier.clickable(onClickLabel = openChat, onClick = onClick))
            // Read out as it arrives. An event says what is heard anyway.
            .semantics {
                contentDescription = line.spoken
                if (!line.isEvent) liveRegion = LiveRegionMode.Polite
            }
            .padding(horizontal = 10.dp, vertical = 6.dp),
    )
}

/** The lines, newest at the bottom, over the message box. */
@Composable
internal fun ColumnScope.ChatPane(chat: PartyChatOverlay) {
    val view = chat.view
    val actions = chat.actions
    DisposableEffect(actions) {
        actions.onChatShown(true)
        onDispose { actions.onChatShown(false) }
    }
    val list = rememberLazyListState()
    val newest = view.lines.lastOrNull()
    // The list keeps its place by the line at its end, which a new one would slide in under.
    LaunchedEffect(newest?.id) {
        if (newest?.mine == true || list.firstVisibleItemIndex <= FOLLOWS_WITHIN) list.scrollToItem(0)
    }
    LazyColumn(
        Modifier.weight(1f).fillMaxWidth(),
        state = list,
        reverseLayout = true,
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        items(view.lines.asReversed(), key = { it.id }) { line -> ChatLine(line, isNewest = line.id == newest?.id) }
    }
    OutlinedTextField(
        value = view.draft,
        onValueChange = actions::onDraftChange,
        placeholder = { Text(stringResource(R.string.party_message)) },
        trailingIcon = {
            IconButton(onClick = actions::onSend, enabled = view.draft.isNotBlank()) {
                Icon(Icons.AutoMirrored.Rounded.Send, contentDescription = stringResource(R.string.party_send))
            }
        },
        supportingText = view.problem?.let { problem -> { Text(stringResource(textOf(problem))) } },
        isError = view.problem != null,
        maxLines = BOX_LINES,
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Send),
        keyboardActions = KeyboardActions(onSend = { actions.onSend() }),
        colors = reelCabinFieldColors(),
        modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp),
    )
}

@Composable
private fun ChatLine(line: PartyChatLine, isNewest: Boolean) {
    Column(
        Modifier.fillMaxWidth().clearAndSetSemantics {
            contentDescription = line.spoken
            if (isNewest && !line.mine && !line.isEvent) liveRegion = LiveRegionMode.Polite
        },
    ) {
        if (line.showsName) {
            Text(
                line.name.orEmpty(),
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.secondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(top = 6.dp),
            )
        }
        Text(
            line.text,
            style = if (line.isEvent) MaterialTheme.typography.bodySmall else MaterialTheme.typography.bodyMedium,
            color = if (line.isEvent) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.onSurface,
            // Apart from the message above it, which isn't by whoever the event is about.
            modifier = if (line.isEvent) Modifier.padding(vertical = 3.dp) else Modifier,
        )
    }
}

@StringRes
private fun textOf(problem: SayOutcome): Int = when (problem) {
    SayOutcome.TooFast -> R.string.party_chat_too_fast
    SayOutcome.BadText -> R.string.party_chat_bad_text
    else -> R.string.party_chat_not_sent
}

private val BUBBLE_WIDTH = 280.dp
private const val BUBBLE_SHADE = 0.72f
private const val BUBBLE_BORDER = 0.16f
private const val BUBBLE_IN_MS = 150
private const val BUBBLE_OUT_MS = 300
private const val FOLLOWS_WITHIN = 3
private const val BOX_LINES = 3
