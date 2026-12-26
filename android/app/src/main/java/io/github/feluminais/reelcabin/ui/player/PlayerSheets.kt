package io.github.feluminais.reelcabin.ui.player

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.ChatBubble
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.timeText
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.party.PartyBar
import io.github.feluminais.reelcabin.party.PartyBarActions
import io.github.feluminais.reelcabin.party.PartyLine
import io.github.feluminais.reelcabin.party.PartyNotice
import io.github.feluminais.reelcabin.party.PartyPerson
import io.github.feluminais.reelcabin.player.Chapter
import io.github.feluminais.reelcabin.player.ConnectionReader
import io.github.feluminais.reelcabin.player.ConnectionStats
import io.github.feluminais.reelcabin.player.EpisodeChoice
import io.github.feluminais.reelcabin.ui.theme.ReelCabinButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinModeChip
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.theme.ReelCabinSecondaryButton
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTextLink
import kotlinx.coroutines.delay
import java.util.Locale
import kotlin.math.ceil
import kotlin.math.roundToInt
import kotlin.time.Duration.Companion.seconds

/**
 * Active watch-together room data and actions for the in-player status pill and details sheet. [chat] is null on a
 * server without one.
 */
public class PartyOverlay(public val bar: PartyBar, public val actions: PartyBarActions, public val chat: PartyChatOverlay? = null)

/** Sleep timer choice: off, fixed countdown in minutes, or pause at the end of the episode. */
internal sealed interface SleepMode {
    data object Off : SleepMode
    data class Minutes(val minutes: Int) : SleepMode
    data object EndOfEpisode : SleepMode
}

@Stable
internal class SleepTimerState {
    var mode: SleepMode by mutableStateOf(SleepMode.Off)
        private set

    var remainingSeconds: Long by mutableLongStateOf(0L)
        private set

    val remainingMinutes: Int?
        get() = when (mode) {
            SleepMode.Off -> null
            SleepMode.EndOfEpisode -> 0
            is SleepMode.Minutes -> ceil(remainingSeconds / SECONDS_PER_MIN.toDouble()).toInt().coerceAtLeast(1)
        }

    fun select(next: SleepMode) {
        mode = next
        remainingSeconds = when (next) {
            is SleepMode.Minutes -> next.minutes * SECONDS_PER_MIN
            SleepMode.Off, SleepMode.EndOfEpisode -> 0L
        }
    }

    fun tick(): Boolean {
        if (mode !is SleepMode.Minutes || remainingSeconds <= 0L) return false
        remainingSeconds -= 1L
        if (remainingSeconds <= 0L) {
            mode = SleepMode.Off
            return true
        }
        return false
    }

    fun clear() {
        mode = SleepMode.Off
        remainingSeconds = 0L
    }
}

@Composable
internal fun rememberSleepTimer(playing: Boolean, ended: Boolean, onExpire: () -> Unit): SleepTimerState {
    val timer = remember { SleepTimerState() }
    val expire by rememberUpdatedState(onExpire)
    LaunchedEffect(timer.mode, playing) {
        if (timer.mode is SleepMode.Minutes && playing) {
            while (timer.mode is SleepMode.Minutes) {
                delay(1.seconds)
                if (timer.tick()) expire()
            }
        }
    }
    LaunchedEffect(ended, timer.mode) {
        if (ended && timer.mode == SleepMode.EndOfEpisode) {
            timer.clear()
            expire()
        }
    }
    return timer
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun PlayerBottomSheet(
    onDismissRequest: () -> Unit,
    modifier: Modifier = Modifier,
    opensWhole: Boolean = false,
    content: @Composable ColumnScope.() -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    ModalBottomSheet(
        onDismissRequest = onDismissRequest,
        modifier = modifier,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = opensWhole),
        shape = RoundedCornerShape(topStart = 12.dp, topEnd = 12.dp),
        containerColor = colors.surfaceContainer,
        contentColor = colors.onSurface,
        dragHandle = {
            Box(
                Modifier
                    .padding(vertical = 12.dp)
                    .width(36.dp)
                    .height(4.dp)
                    .clip(RoundedCornerShape(2.dp))
                    .background(colors.outlineVariant),
            )
        },
        content = content,
    )
}

@Composable
internal fun ChaptersSheet(
    chapters: List<Chapter>,
    positionS: Double,
    onPick: (Double) -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
    canSeek: Boolean = true,
) {
    val activeIndex = chapterIndexAt(chapters, positionS)
    val colors = MaterialTheme.colorScheme
    PlayerBottomSheet(onDismissRequest = onDismiss, modifier = modifier) {
        LazyColumn(Modifier.fillMaxWidth().navigationBarsPadding().padding(horizontal = 16.dp)) {
            item(key = "header") {
                Text(
                    stringResource(R.string.player_chapters),
                    style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.padding(horizontal = 4.dp, vertical = 8.dp),
                )
            }
            itemsIndexed(chapters, key = { idx, c -> "$idx-${c.timeS}" }) { index, chapter ->
                val selected = index == activeIndex
                val title = chapter.title ?: stringResource(R.string.player_chapter_number, index + 1)
                Row(
                    Modifier
                        .fillMaxWidth()
                        .heightIn(min = 48.dp)
                        .clip(MaterialTheme.shapes.small)
                        .background(if (selected) colors.surfaceContainerHighest else Color.Transparent)
                        .clickable(enabled = canSeek) {
                            onPick(chapter.timeS)
                            onDismiss()
                        }
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Text(
                        timeText(chapter.timeS),
                        style = MaterialTheme.typography.labelMedium,
                        color = if (selected) colors.tertiary else colors.onSurfaceVariant,
                    )
                    Text(
                        title,
                        style = MaterialTheme.typography.bodyLarge,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                        color = if (selected) colors.onSurface else colors.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                }
            }
            item(key = "footer") { Spacer(Modifier.height(16.dp)) }
        }
    }
}

@Composable
internal fun EpisodesSheet(
    episodes: List<EpisodeChoice>,
    currentFileId: Int,
    onPick: (Int) -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = MaterialTheme.colorScheme
    PlayerBottomSheet(onDismissRequest = onDismiss, modifier = modifier) {
        LazyColumn(Modifier.fillMaxWidth().navigationBarsPadding().padding(horizontal = 16.dp)) {
            item(key = "header") {
                Text(
                    stringResource(R.string.player_episodes),
                    style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.padding(horizontal = 4.dp, vertical = 8.dp),
                )
            }
            itemsIndexed(episodes, key = { _, ep -> ep.fileId }) { _, episode ->
                val current = episode.fileId == currentFileId
                Row(
                    Modifier
                        .fillMaxWidth()
                        .heightIn(min = 48.dp)
                        .clip(MaterialTheme.shapes.small)
                        .background(if (current) colors.surfaceContainerHighest else Color.Transparent)
                        .clickable(enabled = !current) {
                            onPick(episode.fileId)
                            onDismiss()
                        }
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Text(
                        episode.label,
                        style = MaterialTheme.typography.labelLarge,
                        color = if (current) colors.tertiary else colors.onSurfaceVariant,
                    )
                    Text(
                        episode.name,
                        style = MaterialTheme.typography.bodyLarge,
                        fontWeight = if (current) FontWeight.SemiBold else FontWeight.Normal,
                        color = colors.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                    if (episode.watched) {
                        Icon(
                            Icons.Rounded.Check,
                            contentDescription = null,
                            tint = colors.onSurfaceVariant,
                            modifier = Modifier.size(18.dp),
                        )
                    }
                }
            }
            item(key = "footer") { Spacer(Modifier.height(16.dp)) }
        }
    }
}

@Composable
internal fun SleepTimerSheet(
    current: SleepMode,
    onPick: (SleepMode) -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val choices = listOf(
        SleepMode.Off to stringResource(R.string.player_sleep_off),
        SleepMode.Minutes(15) to stringResource(R.string.player_sleep_minutes, 15),
        SleepMode.Minutes(30) to stringResource(R.string.player_sleep_minutes, 30),
        SleepMode.Minutes(45) to stringResource(R.string.player_sleep_minutes, 45),
        SleepMode.Minutes(60) to stringResource(R.string.player_sleep_minutes, 60),
        SleepMode.EndOfEpisode to stringResource(R.string.player_sleep_end_of_episode),
    )
    PlayerBottomSheet(onDismissRequest = onDismiss, modifier = modifier) {
        Column(Modifier.fillMaxWidth().navigationBarsPadding().padding(horizontal = 20.dp)) {
            Text(
                stringResource(R.string.player_sleep_timer),
                style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.padding(bottom = 8.dp),
            )
            choices.forEach { (mode, label) ->
                Row(
                    Modifier
                        .fillMaxWidth()
                        .heightIn(min = 48.dp)
                        .clip(MaterialTheme.shapes.small)
                        .clickable {
                            onPick(mode)
                            onDismiss()
                        },
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    RadioButton(selected = current == mode, onClick = null)
                    Text(label, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.padding(start = 12.dp))
                }
            }
            Spacer(Modifier.height(16.dp))
        }
    }
}

/**
 * Compact tappable watch-together status chip: group icon, member count, current status/last action, and how many messages
 * are [unread].
 */
@Composable
internal fun PartyStatusPill(bar: PartyBar, onClick: () -> Unit, modifier: Modifier = Modifier, unread: Int = 0) {
    val summary = partyShortStatus(bar)
    val description = if (unread > 0) {
        pluralStringResource(R.plurals.player_party_details_unread, unread, unread)
    } else {
        stringResource(R.string.player_party_details)
    }
    val bgColor = if (bar.line == PartyLine.OutOfSync) {
        MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.9f)
    } else {
        Color.Black.copy(alpha = PILL_SHADE)
    }
    val fgColor = if (bar.line == PartyLine.OutOfSync) MaterialTheme.colorScheme.onErrorContainer else Color.White
    val shape = RoundedCornerShape(8.dp)
    Row(
        modifier
            .heightIn(min = 36.dp)
            .clip(shape)
            .background(bgColor)
            .border(1.dp, Color.White.copy(alpha = 0.16f), shape)
            .clickable(onClick = onClick)
            .semantics { contentDescription = description }
            .padding(horizontal = 12.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(ReelCabinIcons.WatchTogether, contentDescription = null, tint = fgColor, modifier = Modifier.size(18.dp))
        Text(bar.people.size.toString(), style = MaterialTheme.typography.labelLarge, color = fgColor)
        if (summary != null) {
            Text(
                "· $summary",
                style = MaterialTheme.typography.labelMedium,
                color = fgColor.copy(alpha = 0.9f),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f, fill = false),
            )
        }
        if (unread > 0) {
            val accent = if (bar.line == PartyLine.OutOfSync) fgColor else MaterialTheme.colorScheme.secondary
            Icon(Icons.Rounded.ChatBubble, contentDescription = null, tint = accent, modifier = Modifier.size(14.dp))
            Text(unread.toString(), style = MaterialTheme.typography.labelLarge, color = accent)
        }
    }
}

/** The room's sheet: its people, and its chat on a server that has one. */
@Composable
internal fun PartyDetailsSheet(
    party: PartyOverlay,
    connection: ConnectionReader,
    chatShown: Boolean,
    onChatShownChange: (Boolean) -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    PlayerBottomSheet(onDismissRequest = onDismiss, modifier = modifier, opensWhole = party.chat != null) {
        PartySheetContent(party, connection, chatShown, onChatShownChange, onDismiss)
    }
}

/** What is in the sheet. With a chat, both of its views are as tall, so switching between them moves nothing. */
@Composable
internal fun PartySheetContent(
    party: PartyOverlay,
    connection: ConnectionReader,
    chatShown: Boolean,
    onChatShownChange: (Boolean) -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val chat = party.chat
    BoxWithConstraints(modifier.navigationBarsPadding()) {
        // The keyboard over a phone on its side leaves room for the box and a line or two.
        val tight = maxHeight < TIGHT_SHEET
        Column(
            Modifier
                .fillMaxWidth()
                .then(if (chat == null) Modifier else Modifier.heightIn(max = CHAT_SHEET).fillMaxHeight())
                .padding(horizontal = 20.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            if (chat == null || !chatShown || !tight) {
                PartySheetHeader(party, chatShown, onChatShownChange, onDismiss)
                party.bar.line?.let { PartySheetLine(it) }
            }
            if (chat != null && chatShown) ChatPane(chat) else PartyPeople(party, connection, onDismiss)
        }
    }
}

@Composable
private fun PartySheetHeader(
    party: PartyOverlay,
    chatShown: Boolean,
    onChatShownChange: (Boolean) -> Unit,
    onDismiss: () -> Unit,
) {
    Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
        val people = party.bar.people.size
        val chat = party.chat
        if (chat == null) {
            Text(
                "${stringResource(R.string.party_watch_together)} ($people)",
                style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.weight(1f),
            )
        } else {
            ReelCabinModeChip(stringResource(R.string.party_people, people), !chatShown, onClick = { onChatShownChange(false) })
            val unread = chat.view.unread
            val label = if (unread > 0) stringResource(R.string.party_chat_unread, unread) else stringResource(R.string.party_chat)
            ReelCabinModeChip(label, chatShown, onClick = { onChatShownChange(true) })
            Spacer(Modifier.weight(1f))
        }
        ReelCabinTextLink(
            onClick = {
                party.actions.onLeave()
                onDismiss()
            },
            danger = true,
        ) {
            Text(stringResource(R.string.party_leave))
        }
    }
}

@Composable
private fun PartySheetLine(line: PartyLine) {
    Text(
        partyLineLabel(line),
        style = MaterialTheme.typography.bodyMedium,
        color = if (line == PartyLine.OutOfSync) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.secondary,
    )
}

@Composable
private fun PartyPeople(party: PartyOverlay, connection: ConnectionReader, onDismiss: () -> Unit) {
    val bar = party.bar
    val lastAction = partyLastActionText(bar)
    val stats = rememberConnectionStats(connection) ?: ConnectionStats()
    val networkStats = partyNetworkStatsText(bar.pingMs, stats.bytesPerS, stats.bufferedS)
    Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (lastAction != null) {
            Text(lastAction, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (networkStats != null) {
            Text(networkStats, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        ReelCabinRule()
        bar.people.forEach { person -> PartyMemberRow(person) }
        PartySheetButtons(bar, party.actions, onDismiss)
        Spacer(Modifier.height(16.dp))
    }
}

@Composable
private fun partyNetworkStatsText(pingMs: Long?, speedBytesPerS: Long, bufferedS: Double): String? {
    val parts = buildList {
        if (pingMs != null) add(stringResource(R.string.player_party_ping, pingMs))
        if (speedBytesPerS > 0L) {
            if (speedBytesPerS >= BYTES_PER_MB) {
                val mb = String.format(Locale.ROOT, "%.1f", speedBytesPerS / BYTES_PER_MB.toDouble())
                add(stringResource(R.string.player_party_speed_mb, mb))
            } else {
                add(stringResource(R.string.player_party_speed_kb, (speedBytesPerS / BYTES_PER_KB).coerceAtLeast(1L)))
            }
        }
        if (bufferedS >= 1.0) add(stringResource(R.string.player_party_buffer, bufferedS.roundToInt()))
    }
    return parts.takeIf { it.isNotEmpty() }?.joinToString(" · ")
}

@Composable
private fun PartyMemberRow(person: PartyPerson) {
    val stateLabel = memberStateLabel(person.state)
    Row(
        Modifier.fillMaxWidth().heightIn(min = 40.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(person.name, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f))
        if (person.isHost) {
            Text(
                stringResource(R.string.player_party_host),
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.secondary,
            )
        }
        if (stateLabel != null) {
            Text(stateLabel, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
private fun PartySheetButtons(bar: PartyBar, actions: PartyBarActions, onDismiss: () -> Unit) {
    FlowRow(
        Modifier.padding(top = 4.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        if (bar.showStart) {
            ReelCabinButton(
                onClick = {
                    actions.onStart()
                    onDismiss()
                },
                enabled = bar.inStep,
            ) { Text(stringResource(R.string.party_start)) }
        }
        if (bar.showContinue) {
            ReelCabinButton(
                onClick = {
                    actions.onContinue()
                    onDismiss()
                },
                enabled = bar.inStep,
            ) { Text(stringResource(R.string.party_continue)) }
        }
        if (bar.showNextEpisode) {
            ReelCabinButton(
                onClick = {
                    actions.onNextEpisode()
                    onDismiss()
                },
                enabled = bar.inStep,
            ) { Text(stringResource(R.string.player_next)) }
        }
        val who = when (bar.control) {
            PartyControl.Anyone -> R.string.party_anyone
            PartyControl.HostOnly -> R.string.party_host_only
            PartyControl.Unknown -> null
        }
        if (who != null) {
            val text = if (bar.playbackRestricted) {
                stringResource(R.string.party_playback_restricted)
            } else {
                stringResource(R.string.party_control, stringResource(who))
            }
            if (bar.canChangeControl) {
                ReelCabinSecondaryButton(onClick = actions::onToggleControl, enabled = bar.inStep) { Text(text) }
            } else {
                Text(text, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

@Composable
private fun partyShortStatus(bar: PartyBar): String? = when {
    bar.line != null -> partyLineLabel(bar.line)
    bar.showStart -> stringResource(R.string.player_party_not_started)
    !bar.playing && bar.lastAction == PartyCommandKind.Pause && bar.lastActionBy != null ->
        stringResource(R.string.player_party_paused_by, bar.lastActionBy)
    !bar.playing -> stringResource(R.string.player_party_paused)
    else -> null
}

@Composable
private fun partyLastActionText(bar: PartyBar): String? {
    val actor = bar.lastActionBy ?: return null
    val res = when (bar.lastAction) {
        PartyCommandKind.Pause -> R.string.player_party_paused_by
        PartyCommandKind.Play -> R.string.player_party_resumed_by
        PartyCommandKind.Start -> R.string.player_party_started_by
        PartyCommandKind.Seek -> R.string.player_party_sought_by
        PartyCommandKind.Continue -> R.string.player_party_continued_by
        PartyCommandKind.Next -> R.string.player_party_next_by
        PartyCommandKind.Unknown, null -> return null
    }
    return stringResource(res, actor)
}

@Composable
private fun partyLineLabel(line: PartyLine): String = when (line) {
    PartyLine.OutOfSync -> stringResource(R.string.party_out_of_sync)
    is PartyLine.WaitingFor -> stringResource(R.string.party_waiting_for, line.name)
    is PartyLine.Notice -> when (line.notice) {
        PartyNotice.HostOnly -> stringResource(R.string.party_host_only_notice)
        PartyNotice.PlaybackRestricted -> stringResource(R.string.party_playback_restricted)
    }
}

@Composable
private fun memberStateLabel(state: MemberState): String? = when (state) {
    MemberState.Loading -> stringResource(R.string.party_loading)
    MemberState.Ready -> stringResource(R.string.party_ready)
    MemberState.Playing -> stringResource(R.string.party_playing)
    MemberState.Buffering -> stringResource(R.string.party_buffering)
    MemberState.Ended -> stringResource(R.string.party_finished)
    MemberState.Unknown -> null
}

private val CHAT_SHEET = 440.dp
private val TIGHT_SHEET = 240.dp
private const val SECONDS_PER_MIN = 60L
private const val PILL_SHADE = 0.65f
private const val BYTES_PER_KB = 1024L
private const val BYTES_PER_MB = 1024L * 1024L
