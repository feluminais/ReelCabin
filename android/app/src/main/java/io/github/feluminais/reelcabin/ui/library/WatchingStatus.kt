package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.party.PartyRoomRow
import io.github.feluminais.reelcabin.ui.theme.ReelCabinDropdownMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink

/**
 * Active watch-together rooms this phone can join, shown as a tag in the top bar.
 */
public class WatchingStatus(
    public val rooms: List<PartyRoomRow>,
    public val onJoin: (id: String) -> Unit,
)

/**
 * A compact tag in the top bar while someone is watching together. A tap opens the active rooms with Join.
 */
@Composable
internal fun WatchingButton(watching: WatchingStatus, modifier: Modifier = Modifier) {
    if (watching.rooms.isEmpty()) return
    var open by remember { mutableStateOf(false) }
    LaunchedEffect(watching.rooms.isEmpty()) {
        if (watching.rooms.isEmpty()) open = false
    }
    val count = watching.rooms.sumOf { it.people.coerceAtLeast(1) }
    val label = pluralStringResource(R.plurals.party_watching_tag, count, count)
    val description = pluralStringResource(R.plurals.party_watching_tag_desc, count, count)
    val colors = MaterialTheme.colorScheme
    val shape = RoundedCornerShape(TAG_RADIUS)

    Box(modifier.padding(end = 2.dp)) {
        Row(
            Modifier
                .clip(shape)
                .background(colors.primary.copy(alpha = TAG_FILL_ALPHA))
                .border(1.dp, colors.primary.copy(alpha = TAG_BORDER_ALPHA), shape)
                .clickable(role = Role.Button, onClick = { open = true })
                .semantics { contentDescription = description }
                .padding(horizontal = 8.dp, vertical = 5.dp),
            horizontalArrangement = Arrangement.spacedBy(5.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                Modifier
                    .size(DOT_SIZE)
                    .clip(CircleShape)
                    .background(colors.primary),
            )
            Text(
                text = label,
                style = MaterialTheme.typography.labelMedium,
                fontWeight = FontWeight.SemiBold,
                color = colors.primary,
                maxLines = 1,
                softWrap = false,
            )
        }
        ReelCabinDropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            Column(
                Modifier
                    .widthIn(min = MENU_MIN_WIDTH, max = MENU_MAX_WIDTH)
                    .heightIn(max = MENU_MAX_HEIGHT)
                    .verticalScroll(rememberScrollState()),
            ) {
                watching.rooms.forEachIndexed { index, room ->
                    if (index > 0) ReelCabinRule(Modifier.padding(horizontal = 16.dp))
                    WatchingRoomRow(
                        room = room,
                        onJoin = {
                            open = false
                            watching.onJoin(room.id)
                        },
                    )
                }
            }
        }
    }
}

@Composable
private fun WatchingRoomRow(room: PartyRoomRow, onJoin: () -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier
            .fillMaxWidth()
            .padding(start = 16.dp, end = 8.dp, top = 6.dp, bottom = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                stringResource(R.string.party_watching, room.hostName, room.title),
                style = MaterialTheme.typography.bodyMedium,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            if (room.people > 1) {
                Text(
                    pluralStringResource(R.plurals.party_in_room, room.people, room.people),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                )
            }
        }
        ReelCabinTextLink(onClick = onJoin) { Text(stringResource(R.string.party_join)) }
    }
}

private val TAG_RADIUS = 6.dp
private val DOT_SIZE = 6.dp
private const val TAG_FILL_ALPHA = 0.14f
private const val TAG_BORDER_ALPHA = 0.35f
private val MENU_MIN_WIDTH = 240.dp
private val MENU_MAX_WIDTH = 320.dp
private val MENU_MAX_HEIGHT = 320.dp
