package io.github.feluminais.reelcabin.party

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartySummary
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.merge
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

/** One person in the bar and what their player is doing. */
public data class PartyPerson(val name: String, val state: MemberState, val isHost: Boolean = false)

/** The bar's line under the people, the most pressing first. */
public sealed interface PartyLine {
    /** The server can't be reached. The session rejoins by itself. */
    public data object OutOfSync : PartyLine

    /** Everyone waits for [name], whose player stalled. */
    public data class WaitingFor(val name: String) : PartyLine

    public data class Notice(val notice: PartyNotice) : PartyLine
}

/**
 * The bar across the top of every screen while in a session. [canChangeControl]: this phone is the host, so the control
 * is a button. A guest sees it as text. [inStep]: the server answers, so the room's buttons work.
 */
public data class PartyBar(
    val title: String,
    val people: List<PartyPerson>,
    val line: PartyLine?,
    val control: PartyControl,
    val canChangeControl: Boolean,
    val showStart: Boolean,
    val showContinue: Boolean,
    val showNextEpisode: Boolean,
    val inStep: Boolean,
    val playing: Boolean = false,
    val lastActionBy: String? = null,
    val lastAction: PartyCommandKind? = null,
    val pingMs: Long? = null,
    val playbackRestricted: Boolean = false,
)

/** A joinable watch-together room: "{hostName} is watching {title}". */
public data class PartyRoomRow(val id: String, val hostName: String, val title: String, val people: Int = 1)

/** The bar's buttons. */
public interface PartyBarActions {
    public fun onStart()

    public fun onContinue()

    public fun onNextEpisode()

    public fun onToggleControl()

    public fun onLeave()
}

public sealed interface PartyBarEvent {
    /** Starting or joining a session failed. */
    public data class NotEntered(val problem: PartyProblem) : PartyBarEvent
    public data object Blocked : PartyBarEvent
}

/**
 * The session bar, and the rooms offered to join in the top bar. Starting and joining go through here from every
 * screen. The rooms are refreshed while the app is visible. The last list is kept until the next refresh.
 */
public class PartyBarViewModel(private val session: PartySession, private val service: PartyService) : ViewModel(), PartyBarActions {
    public val bar: StateFlow<PartyBar?> =
        session.state.map { it?.let(::barOf) }.stateIn(viewModelScope, SharingStarted.Eagerly, session.state.value?.let(::barOf))

    private val _all = MutableStateFlow<List<PartySummary>>(emptyList())
    private val roomsVisible = MutableStateFlow(false)

    /** Rooms to join, but not the one this phone is in. */
    public val rooms: StateFlow<List<PartyRoomRow>> =
        combine(_all, session.state) { all, now ->
            all.filter { it.id != now?.room?.id }.map { PartyRoomRow(it.id, it.hostName, it.title, it.people.coerceAtLeast(1)) }
        }.stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    private val _events = MutableSharedFlow<PartyBarEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<PartyBarEvent> = _events.asSharedFlow()

    private var entering: Job? = null

    init {
        viewModelScope.launch {
            roomsVisible.collectLatest { visible ->
                if (visible) {
                    merge(flowOf(PartyNews.Changed), service.news.filter { it !is PartyNews.Lines }).conflate().collect {
                        _all.value = (service.list() as? Outcome.Ok)?.value.orEmpty()
                    }
                }
            }
        }
        viewModelScope.launch { session.blocked.collect { _events.emit(PartyBarEvent.Blocked) } }
    }

    public fun showRooms(visible: Boolean) {
        roomsVisible.value = visible
    }

    /** "Watch together" on a title page: a room on the file, with this phone as host. */
    public fun onWatchTogether(fileId: Int) {
        enter { session.start(fileId) }
    }

    public fun onJoin(id: String) {
        enter { session.join(id) }
    }

    override fun onStart() {
        viewModelScope.launch { session.send(PartyCommandKind.Start) }
    }

    override fun onContinue() {
        viewModelScope.launch { session.send(PartyCommandKind.Continue) }
    }

    override fun onNextEpisode() {
        viewModelScope.launch { session.send(PartyCommandKind.Next) }
    }

    /** The host switches between Anyone and Host only. */
    override fun onToggleControl() {
        val now = bar.value?.control ?: return
        val other = if (now == PartyControl.HostOnly) PartyControl.Anyone else PartyControl.HostOnly
        viewModelScope.launch { session.setControl(other) }
    }

    /** Leaves the room. The player plays on. */
    override fun onLeave() {
        viewModelScope.launch { session.leave() }
    }

    // A start or join while another is on its way is ignored.
    private fun enter(call: suspend () -> PartyProblem?) {
        if (entering?.isActive == true) return
        entering = viewModelScope.launch { call()?.let { _events.tryEmit(PartyBarEvent.NotEntered(it)) } }
    }

    // Only the newest read is shown: an older answer can arrive after a newer one.
    public companion object {
        public fun factory(session: PartySession, service: PartyService): ViewModelProvider.Factory = viewModelFactory {
            initializer { PartyBarViewModel(session, service) }
        }

        /** What the bar shows of a session: the line from the most pressing down, and the host's buttons. */
        internal fun barOf(now: PartySessionState): PartyBar {
            val room = now.room
            val host = room.members.any { it.id == room.you && it.isHost }
            val waiting = room.waitingFor
            return PartyBar(
                title = room.title,
                people = room.members.map { PartyPerson(it.name, it.state, it.isHost) },
                line = when {
                    now.outOfSync -> PartyLine.OutOfSync
                    waiting != null -> PartyLine.WaitingFor(waiting)
                    else -> now.notice?.let(PartyLine::Notice)
                },
                control = room.control,
                canChangeControl = host,
                showStart = host && !room.started,
                showContinue = host && room.started && waiting != null,
                showNextEpisode = host && room.ended && room.canMoveOn,
                inStep = !now.outOfSync,
                playing = room.playing,
                lastActionBy = room.lastActionBy,
                lastAction = room.lastAction,
                pingMs = now.pingMs,
                playbackRestricted = room.members.any { it.id == room.you && it.playbackRestricted },
            )
        }
    }
}
