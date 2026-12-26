package io.github.feluminais.reelcabin.party

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.net.PartyMessage
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds

/**
 * A line of the chat: what [name] wrote, or an event such as "Anna paused", which has none. [mine]: this phone wrote it,
 * or did what it says. [showsName]: the line before it isn't by the same writer.
 */
public data class PartyChatLine(
    val id: Long,
    val name: String?,
    val text: String,
    val mine: Boolean = false,
    val showsName: Boolean = name != null,
) {
    val isEvent: Boolean get() = name == null

    /** The line in one piece, for a screen reader. */
    val spoken: String get() = if (name == null) text else "$name: $text"
}

/**
 * The chat as the player shows it. [unread]: what others wrote since the chat was last in view. What was there on
 * joining, and events, don't count. [bubbles]: the newest lines of others, over the video for a few seconds each.
 * [problem]: why the last message wasn't sent, until the [draft] changes.
 */
public data class PartyChatView(
    val lines: List<PartyChatLine>,
    val unread: Int = 0,
    val bubbles: List<PartyChatLine> = emptyList(),
    val draft: String = "",
    val problem: SayOutcome? = null,
)

public interface PartyChatActions {
    /** The chat came into view, so what arrives is read, or left it. */
    public fun onChatShown(shown: Boolean)

    public fun onDraftChange(text: String)

    /** Sends the draft and empties the box. A message that isn't sent comes back, before what was typed since. */
    public fun onSend()
}

/**
 * The chat of the room this phone is in. It lasts from one episode to the next, as the room does. Keep the counting and
 * the bubbles in step with PartyChatViewModel.cs.
 */
public class PartyChatViewModel(private val session: PartySession) : ViewModel(), PartyChatActions {
    private val _view = MutableStateFlow<PartyChatView?>(null)

    /** Null outside a room, and in one on a server from before the chat. */
    public val view: StateFlow<PartyChatView?> = _view.asStateFlow()

    // Main thread only.
    private var roomId: String? = null
    private var readId = 0L
    private var seenId = 0L
    private var shown = false

    init {
        viewModelScope.launch { session.chat.state.collect(::take) }
    }

    override fun onChatShown(shown: Boolean) {
        this.shown = shown
        if (shown) _view.update { now -> now?.copy(bubbles = emptyList(), unread = unreadIn(now.lines)) }
    }

    override fun onDraftChange(text: String) {
        _view.update { it?.copy(draft = text.take(LONGEST_MESSAGE), problem = null) }
    }

    override fun onSend() {
        val text = _view.value?.draft.orEmpty()
        if (text.isBlank()) return

        val room = roomId
        _view.update { it?.copy(draft = "", problem = null) }
        viewModelScope.launch {
            val outcome = session.say(text)
            // With the room gone there is nowhere to send it again.
            if (outcome == SayOutcome.Said || outcome == SayOutcome.NotSeated || room != roomId) return@launch
            _view.update { it?.copy(draft = if (it.draft.isEmpty()) text else "$text ${it.draft}", problem = outcome) }
        }
    }

    private fun take(chat: PartyChatState?) {
        if (chat?.roomId != roomId) {
            roomId = chat?.roomId
            readId = 0
            seenId = 0
            _view.value = null
        }
        if (chat == null) return

        val lines = linesOf(chat.lines, session.state.value?.room?.you)
        readId = maxOf(readId, chat.historyEnd)
        val from = maxOf(seenId, chat.historyEnd)
        val fresh = if (shown) emptyList() else lines.filter { it.id > from && !it.mine }.takeLast(MOST_BUBBLES)
        seenId = lines.lastOrNull()?.id ?: seenId
        _view.update { before ->
            val now = before ?: PartyChatView(emptyList())
            now.copy(lines = lines, unread = unreadIn(lines), bubbles = (now.bubbles.filter { it in lines } + fresh).takeLast(MOST_BUBBLES))
        }
        fresh.forEach { line ->
            viewModelScope.launch {
                delay(timeToRead(line))
                _view.update { now -> now?.copy(bubbles = now.bubbles.filter { it.id != line.id }) }
            }
        }
    }

    private fun unreadIn(lines: List<PartyChatLine>): Int {
        if (shown) readId = maxOf(readId, lines.lastOrNull()?.id ?: 0)
        return lines.count { it.id > readId && !it.isEvent && !it.mine }
    }

    public companion object {
        /** The longest message a server takes. */
        internal const val LONGEST_MESSAGE = 500
        private const val MOST_BUBBLES = 3

        // Long enough to notice, and then to read.
        private val BUBBLE_AT_LEAST = 6.seconds
        private val BUBBLE_PER_LETTER = 60.milliseconds
        private val BUBBLE_AT_MOST = 15.seconds

        public fun factory(session: PartySession): ViewModelProvider.Factory = viewModelFactory {
            initializer { PartyChatViewModel(session) }
        }

        private fun timeToRead(line: PartyChatLine): Duration =
            (BUBBLE_AT_LEAST + BUBBLE_PER_LETTER * line.text.length).coerceAtMost(BUBBLE_AT_MOST)

        private fun linesOf(messages: List<PartyMessage>, you: Int?): List<PartyChatLine> = messages.mapIndexed { i, message ->
            val before = messages.getOrNull(i - 1)
            PartyChatLine(
                message.id,
                message.name,
                message.text,
                mine = message.from == you,
                showsName = message.name != null && (before?.name == null || before.from != message.from),
            )
        }
    }
}
