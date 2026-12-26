package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommand
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyState
import io.github.feluminais.reelcabin.net.PartyStatus
import io.github.feluminais.reelcabin.player.Player
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlin.math.max
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds

/** Open the room's file in the built-in player. */
public data class PartyOpen(val titleId: Int, val fileId: Int)

/** Where a player that joins a room opens: where the room is now, paused unless the room plays. */
public data class PartyStart(val startS: Double, val paused: Boolean)

/** Why a session couldn't be started or joined. */
public enum class PartyProblem { Unreachable, Gone, NotShared, Failed, Blocked }

/** The room as last heard, the last [notice] for the person, whether the server is out of reach, and latest [pingMs]. */
public data class PartySessionState(
    val room: PartyState,
    val notice: PartyNotice? = null,
    val outOfSync: Boolean = false,
    val pingMs: Long? = null,
) {
    /**
     * Whether this phone may play, pause and seek now. With the server out of reach the player is the person's own.
     */
    val canSteer: Boolean get() = outOfSync || room.started && room.canSteer(room.you)
}

/** How the built-in player takes its seat in a session. */
public interface PartySeat {
    /** The player the session follows, or null. */
    public val followed: StateFlow<Player?>

    /** Whether this phone may play, pause and seek the room now. The player's controls follow it. */
    public val canSteer: StateFlow<Boolean>

    /**
     * What the viewer pressed in the followed player: play, pause, or a seek to [atS] seconds. Moves the player at once
     * and tells the room, which has the last word: a press it refuses is undone. Does nothing while [canSteer] is false,
     * or for Play while the room waits for someone. On the main thread.
     */
    public fun press(kind: PartyCommandKind, atS: Double? = null)

    /**
     * Seats [player] when the session plays [fileId]. True when it does. A player opening another file while in a
     * session leaves it, as one device plays one file at a time.
     */
    public fun attach(fileId: Int, player: Player): Boolean

    /** Where a seated [player] opens, or null when it isn't seated. */
    public fun startFor(player: Player): PartyStart?

    /** The player closed. Closing on the room's file leaves the session. */
    public fun detach(player: Player)

    /**
     * Whether a seated player's end of a file [durationS] long is the room's end too: the room has ended, or is within
     * [PartyRules.endMargin] of the end. Any other end the session sends back to where the room is.
     */
    public fun isRoomsEnd(durationS: Double): Boolean

    /**
     * The seated player while its end is the room's end too, or null. A person's skip to the end reaches the room after
     * the player has ended: this changes when it does.
     */
    public val endedWithRoom: StateFlow<Player?>
}

/**
 * This phone's seat in one watch-together room at a time. It asks for the room's file in the built-in player through
 * [opens], keeps the seated player in step through a [PartyFollower], at every change to the room and every
 * [PartyRules.tickEvery], and sends the room a status every [PartyRules.statusEvery]. Leaving, or the room going, leaves
 * the player playing on its own.
 *
 * Only the built-in player joins: another app's player can't be driven. The tick, the wake that a change to the room
 * gives and the calls below take turns under one gate. A tick that finds it taken is skipped, and a wake waits. A server
 * that can't be reached makes the session out of sync: the player is left alone and each tick asks to rejoin. The app out
 * of sight for more than [LEAVE_IN_BACKGROUND_AFTER] leaves the session.
 *
 * Keep in step with PartySession.cs: when it reports, rejoins and ends decides how the room sees this phone.
 *
 * @param monotonicMs a clock in milliseconds that only moves forward.
 * @param wallMs the phone's Unix time in milliseconds.
 * @param main the thread the player takes commands on.
 */
public class PartySession(
    private val service: PartyService,
    private val scope: CoroutineScope,
    private val monotonicMs: () -> Long,
    private val wallMs: () -> Long,
    private val main: CoroutineDispatcher,
) : PartySeat {
    private val gate = Mutex()

    // Guarded by gate.
    private var id: String? = null
    private var ticker: Job? = null
    private var reported: MemberState? = null
    private var reportedAtMs = 0L
    private var requested: Int? = null

    // The room the player last followed.
    private var followedRoom: PartyState? = null

    // Main thread only, as the player is: what a person presses waits for nothing but that.
    private var follower = PartyFollower()
    private var pressedSeekS: Double? = null
    private var pressedPlay: Boolean? = null
    private var telling = false
    private var atEnd = false

    // The player that the follower's nudge, if any, is on.
    private var led: Player? = null

    @Volatile
    private var clock = ServerClock(monotonicMs, wallMs)

    // The newest state the server sent by itself, whichever room it is of: one can come before the join it follows is
    // answered.
    @Volatile
    private var pushedRoom: PartyState? = null

    // The seated player, the background timer and when the app went out of sight, taken and read from the main thread
    // and the ticks.
    private val seatGate = Any()
    private var seat: Seat? = null
    private var background: Job? = null
    private var backgroundAtMs: Long? = null

    private val _state = MutableStateFlow<PartySessionState?>(null)

    /** The session, or null outside one. */
    public val state: StateFlow<PartySessionState?> = _state.asStateFlow()

    override val canSteer: StateFlow<Boolean> =
        _state.map { it?.canSteer == true }.stateIn(scope, SharingStarted.Eagerly, initialValue = false)

    private val _blocked = Channel<Unit>(Channel.CONFLATED)

    internal val blocked: Flow<Unit> = _blocked.receiveAsFlow()

    /** What is written and what happens in the room. */
    public val chat: PartyChat = PartyChat(service, scope, monotonicMs)

    private val _followed = MutableStateFlow<Player?>(null)
    override val followed: StateFlow<Player?> = _followed.asStateFlow()

    private val _endedWithRoom = MutableStateFlow<Player?>(null)
    override val endedWithRoom: StateFlow<Player?> = _endedWithRoom.asStateFlow()

    // The newest only: an older file to open is moot once the room has moved on.
    private val _opens = Channel<PartyOpen>(Channel.CONFLATED)

    /** Files to open in the built-in player, for the room. */
    public val opens: Flow<PartyOpen> = _opens.receiveAsFlow()

    init {
        scope.launch {
            service.news.collect { news ->
                if (news is PartyNews.Lines) {
                    chat.take(news.lines)
                    return@collect
                }
                if (news is PartyNews.State) {
                    val known = pushedRoom
                    if (known == null || known.id != news.room.id || news.room.seq > known.seq) pushedRoom = news.room
                }
                wake(fetch = news is PartyNews.Changed)
            }
        }
        // The room hears before the next tick that the player ended, or runs short of data.
        scope.launch {
            _followed.collectLatest { player ->
                player?.state?.map { it.buffering to it.ended }?.distinctUntilChanged()?.drop(1)?.collect { scope.launch { stepNow() } }
            }
        }
    }

    /** Opens a room on the file with this phone as host, paused until Start. Null, or why it couldn't. */
    public suspend fun start(fileId: Int): PartyProblem? = enter(PartyProblem.NotShared) { service.create(fileId) }

    /** Seats this phone in the room, leaving any other, and opens its file where the room is. Null, or why it couldn't. */
    public suspend fun join(id: String): PartyProblem? = enter(PartyProblem.Gone) { service.join(id) }

    /** Sends the host's Start, Continue or Next. */
    public suspend fun send(kind: PartyCommandKind) {
        require(kind in HOST_COMMANDS) { "Play, pause and seek come from the player." }
        gate.withLock {
            val id = id ?: return
            val now = _state.value ?: return
            if (!now.outOfSync) askAndFollow { service.command(id, PartyCommand(kind, null, now.room.seq)) }
        }
    }

    public suspend fun setControl(control: PartyControl) {
        gate.withLock {
            val id = id ?: return
            if (_state.value?.outOfSync == false) ask { service.setControl(id, control) }
        }
    }

    /** Writes into the room's chat. Waits for nothing else the session does. */
    public suspend fun say(text: String): SayOutcome {
        val now = _state.value ?: return SayOutcome.NotSeated
        return if (now.outOfSync) SayOutcome.Unreachable else chat.say(now.room.id, text)
    }

    /** Leaves the room. The player plays on. */
    public suspend fun leave() {
        gate.withLock { leaveCore() }
    }

    /**
     * The app went out of sight: past [LEAVE_IN_BACKGROUND_AFTER] the session is left and the player paused. A timer
     * counts it while the phone is awake. Asleep, or with the app frozen, [onForeground] finds the time gone by.
     */
    public fun onBackground() {
        synchronized(seatGate) {
            background?.cancel()
            backgroundAtMs = monotonicMs()
            background = scope.launch {
                delay(LEAVE_IN_BACKGROUND_AFTER)
                leaveInBackground()
            }
        }
    }

    public fun onForeground() {
        val away = synchronized(seatGate) {
            background?.cancel()
            background = null
            backgroundAtMs?.let { monotonicMs() - it }.also { backgroundAtMs = null }
        }
        if (away != null && away >= LEAVE_IN_BACKGROUND_AFTER.inWholeMilliseconds) scope.launch { leaveInBackground() }
    }

    override fun attach(fileId: Int, player: Player): Boolean {
        val room = _state.value?.room ?: return false
        if (fileId != room.fileId) {
            scope.launch { leave() }
            return false
        }
        synchronized(seatGate) { seat = Seat(fileId, player) }
        _followed.value = player
        return true
    }

    override fun startFor(player: Player): PartyStart? {
        if (synchronized(seatGate) { seat?.player } !== player) return null
        val room = _state.value?.room ?: return null
        return PartyStart(max(0.0, PartyFollower.expectedS(room, clock.nowMs)), paused = !room.playing)
    }

    override fun press(kind: PartyCommandKind, atS: Double?) {
        require(kind == PartyCommandKind.Play || kind == PartyCommandKind.Pause || kind == PartyCommandKind.Seek && atS != null) {
            "Only play, pause and a seek to a place are pressed in the player."
        }
        val player = _followed.value ?: return
        val now = _state.value ?: return
        if (!now.canSteer) {
            // Before Start nobody steers, so there is nothing to say about who may.
            if (now.room.started) _state.update { it?.copy(notice = refusalIn(it.room)) }
            return
        }
        if (!now.outOfSync) {
            if (kind == PartyCommandKind.Play && now.room.waitingFor != null) return
            follower.pressed(kind, atS, clock.nowMs)
            if (kind == PartyCommandKind.Seek) pressedSeekS = atS else pressedPlay = kind == PartyCommandKind.Play
            if (!telling) {
                telling = true
                scope.launch { tell() }
            }
        }
        when (kind) {
            PartyCommandKind.Play -> player.play()
            PartyCommandKind.Pause -> player.pause()
            else -> atS?.let(player::seek)
        }
    }

    private fun refusalIn(room: PartyState): PartyNotice =
        if (restricted(room)) PartyNotice.PlaybackRestricted else PartyNotice.HostOnly

    override fun detach(player: Player) {
        val left = synchronized(seatGate) {
            val seated = seat?.takeIf { it.player === player } ?: return
            seat = null
            seated
        }
        _followed.value = null
        // A player on a file the room has moved from is on its way out. One on the room's file closed.
        if (left.fileId == _state.value?.room?.fileId) scope.launch { leave() }
    }

    override fun isRoomsEnd(durationS: Double): Boolean {
        val room = _state.value?.room ?: return true
        return isRoomsEnd(room, durationS)
    }

    private fun isRoomsEnd(room: PartyState, durationS: Double): Boolean =
        room.ended || durationS - PartyFollower.expectedS(room, clock.nowMs) <= PartyRules.endMargin.inWholeMilliseconds / MS_PER_S

    private suspend fun enter(missing: PartyProblem, call: suspend () -> Outcome<PartyState?>): PartyProblem? = gate.withLock {
        leaveCore()
        val fresh = ServerClock(monotonicMs, wallMs)
        val sent = monotonicMs()
        val room = when (val outcome = call()) {
            is Outcome.Err -> return@withLock problemOf(outcome.error)
            is Outcome.Ok -> outcome.value ?: return@withLock missing
        }
        if (room.blocked) return@withLock PartyProblem.Blocked
        if (room.you < 0) return@withLock missing
        fresh.sample(sent, monotonicMs(), room.nowMs)
        clock = fresh
        id = room.id
        followAfresh()
        _state.value = PartySessionState(room, pingMs = fresh.lastTripMs)
        chat.open(room)
        takePushed()
        requested = room.fileId
        _opens.trySend(PartyOpen(room.titleId, room.fileId))
        ticker = scope.launch {
            while (isActive) {
                delay(PartyRules.tickEvery)
                tick()
            }
        }
        null
    }

    private suspend fun tick() {
        if (!gate.tryLock()) return
        try {
            follow()
        } finally {
            gate.unlock()
        }
    }

    // Unlike a tick it waits its turn: it knows of a change that whatever holds the gate may not.
    private suspend fun wake(fetch: Boolean) {
        gate.withLock {
            val id = id ?: return
            takePushed()
            if (fetch && _state.value?.outOfSync == false && !ask { service.get(id) }) return

            // A change to the members alone asks nothing of the player.
            if (_state.value?.outOfSync == true || !isFollowed()) follow()
        }
    }

    private suspend fun stepNow() {
        gate.withLock { if (id != null) follow() }
    }

    // Sends the room what was pressed, one command at a time, as each carries the seq that the one before it left. What is
    // pressed meanwhile goes together: the last place, then the last play or pause.
    private suspend fun tell() {
        while (true) {
            val (room, command) = withContext(main) { nextPressed() } ?: break
            val answer = answerOf { service.command(room, command) }
            gate.withLock { if (id == room && _state.value?.outOfSync == false) takeAnswer(answer) }
        }
        // The player goes by the room again, from where the answers left it.
        stepNow()
    }

    // On the main thread.
    private fun nextPressed(): Pair<String, PartyCommand>? {
        val room = _state.value?.takeIf { !it.outOfSync && it.canSteer }?.room
        val seekS = pressedSeekS
        val play = pressedPlay
        pressedSeekS = null
        if (room != null && seekS != null) return room.id to PartyCommand(PartyCommandKind.Seek, seekS, room.seq)

        pressedPlay = null
        if (room != null && play != null && changes(room, play)) {
            return room.id to PartyCommand(if (play) PartyCommandKind.Play else PartyCommandKind.Pause, null, room.seq)
        }
        telling = false
        follower.settled()
        return null
    }

    // Pressed twice while the first was on its way, the room is there already. One that waits for someone stands still
    // too, and only a pause ends that.
    private fun changes(room: PartyState, play: Boolean): Boolean {
        val waits = room.waitingFor != null
        return if (play) !room.playing && !waits else room.playing || waits
    }

    // Called with the gate held. Whatever the player did until now was nobody's command.
    private suspend fun followAfresh() {
        reported = null
        followedRoom = null
        letGo()
        withContext(main) { follower = PartyFollower() }
    }

    // Called with the gate held. The player plays on its own from here.
    private suspend fun letGo() {
        val player = synchronized(seatGate) { seat?.player }
        withContext(main) { follower.letGo()?.let { action -> player?.let { run(action, it) } } }
    }

    // Called with the gate held. For a call that a person made: what the room says to it reaches the player at once.
    private suspend fun askAndFollow(call: suspend () -> Outcome<PartyState?>) {
        if (ask(call) && !isFollowed()) follow()
    }

    private fun isFollowed(): Boolean {
        val room = _state.value?.room ?: return false
        return followedRoom?.samePlayback(room) == true
    }

    // Called with the gate held. A step's own requests can bring a room newer than the one it went by, which gets a step
    // too. One is enough: a room that keeps changing wakes the session each time.
    private suspend fun follow() {
        if (step() && !isFollowed()) step()
    }

    // Called with the gate held. False when the session ended or is out of step with the server.
    private suspend fun step(): Boolean {
        val id = id ?: return false
        val now = _state.value ?: return false
        if (now.outOfSync) return rejoin(id)

        val room = now.room
        followedRoom = room
        chat.follow(room)
        val seated = synchronized(seatGate) { seat }
        if (seated?.fileId != room.fileId && requested != room.fileId) {
            requested = room.fileId
            _opens.trySend(PartyOpen(room.titleId, room.fileId))
        }
        val player = seated?.takeIf { it.fileId == room.fileId }?.player
        val aheadS = readAhead(player, room)
        val (state, positionS) = withContext(main) { lead(player, room, aheadS) }
        return report(id, state, positionS)
    }

    // How far ahead the player has read counts only while it runs short, or while the room waits for somebody.
    private suspend fun readAhead(player: Player?, room: PartyState): Double {
        if (player == null || !player.state.value.buffering && room.waitingFor == null) return 0.0
        return player.readConnectionStats()?.bufferedS ?: 0.0
    }

    // On the main thread. Has the player do what the follower says, and gives the state and place to report.
    private fun lead(player: Player?, room: PartyState, aheadS: Double): Pair<MemberState, Double?> {
        if (player !== led) follower.letGo()
        led = player
        val now = player?.state?.value?.takeUnless { it.open == null || it.failed || it.durationS <= 0 }
        if (now?.ended == true && !atEnd) follower.playerEnded(now.durationS)
        atEnd = now?.ended == true
        val actions = follower.step(
            room,
            now?.let { PlayerSnapshot(it.playing, it.positionS) },
            PlayerFeed(buffering = now?.buffering == true && now.playing, aheadS),
            clock.nowMs,
        )
        if (player != null) actions.forEach { run(it, player) }
        _endedWithRoom.value = player.takeIf { now != null && now.ended && isRoomsEnd(room, now.durationS) }
        return follower.reported to now?.positionS
    }

    private fun run(action: PartyAction, player: Player) {
        when (action) {
            PartyAction.Play -> player.play()
            PartyAction.Pause -> player.pause()
            is PartyAction.Seek -> player.seek(action.positionS)
            // A room plays at the normal speed.
            is PartyAction.Nudge -> player.setSpeed(action.factor)
        }
    }

    // Called with the gate held.
    private suspend fun rejoin(id: String): Boolean {
        if (!ask { service.join(id) }) return false
        followAfresh()
        _state.update { it?.copy(outOfSync = false) }
        return true
    }

    // Called with the gate held. Silent members are dropped, so the status goes out every StatusEvery whatever happens.
    // False when the session ended or lost the server.
    private suspend fun report(id: String, state: MemberState, positionS: Double?): Boolean {
        val nowMs = monotonicMs()
        if (state == reported && nowMs - reportedAtMs < PartyRules.statusEvery.inWholeMilliseconds) return true
        reported = state
        reportedAtMs = nowMs
        return ask { service.report(id, PartyStatus(state, positionS, exact = true)) }
    }

    /**
     * Called with the gate held. Takes a reply in: the clock learns from it and it becomes the room unless it is older.
     * A room that is gone, or that this phone is no longer in, ends the session. A server that can't be reached makes it
     * out of sync.
     *
     * @return whether the session goes on in step.
     */
    private suspend fun ask(call: suspend () -> Outcome<PartyState?>): Boolean = takeAnswer(answerOf(call))

    private suspend fun answerOf(call: suspend () -> Outcome<PartyState?>): Answer {
        val sent = monotonicMs()
        return Answer(call(), sent, monotonicMs())
    }

    // Called with the gate held. As ask, which says what an answer does.
    private suspend fun takeAnswer(answer: Answer): Boolean {
        val reply = when (val outcome = answer.outcome) {
            is Outcome.Err -> {
                if (outcome.error is AppError.Unreachable) {
                    _state.update { it?.copy(outOfSync = true) }
                    letGo()
                } else {
                    Log.w(TAG, "A request was refused: ${outcome.error.javaClass.simpleName}")
                    end()
                }
                return false
            }
            is Outcome.Ok -> outcome.value
        }
        if (reply?.blocked == true) {
            toPlayer(synchronized(seatGate) { seat?.player }, Player::pause)
            _opens.tryReceive()
            _blocked.trySend(Unit)
            end()
            return false
        }
        if (reply == null || reply.you < 0) {
            end()
            return false
        }

        clock.sample(answer.sentMs, answer.receivedMs, reply.nowMs)
        takeIn(reply)
        return _state.value != null
    }

    // Called with the gate held. A state that came by itself says nothing of the clock: how long it was on its way is
    // unknown.
    private fun takePushed() {
        val room = pushedRoom ?: return
        if (room.id == id && _state.value?.outOfSync == false) takeIn(room)
    }

    // Called with the gate held. Makes it the session's room, unless that is newer.
    private fun takeIn(reply: PartyState) {
        _state.update { current ->
            when {
                current == null -> null
                reply.seq < current.room.seq -> current.copy(pingMs = clock.lastTripMs)
                else -> {
                    val notice = current.notice?.takeIf { sameRules(reply, current.room) }
                    current.copy(room = reply, notice = notice, pingMs = clock.lastTripMs)
                }
            }
        }
    }

    // Whether what a notice said of who may steer still holds.
    private fun sameRules(room: PartyState, before: PartyState): Boolean =
        room.control == before.control && restricted(room) == restricted(before)

    private suspend fun leaveInBackground() {
        gate.withLock {
            if (id == null) return
            val player = synchronized(seatGate) { seat?.player }
            leaveCore()
            // Out of sight, the player waits for the viewer, as it does when the phone is locked alone.
            if (player != null) withContext(main) { player.pause() }
        }
    }

    // Called with the gate held. The room lets a member who couldn't say goodbye go by itself.
    private suspend fun leaveCore() {
        val id = id ?: return
        end()
        service.leave(id)
    }

    // Called with the gate held. Ends the session here and leaves the player as it is.
    private suspend fun end() {
        letGo()
        ticker?.cancel()
        ticker = null
        id = null
        requested = null
        reported = null
        followedRoom = null
        _endedWithRoom.value = null
        synchronized(seatGate) { seat = null }
        _followed.value = null
        _state.value = null
        chat.close()
    }

    private suspend fun toPlayer(player: Player?, command: (Player) -> Unit) {
        if (player != null) withContext(main) { command(player) }
    }

    private fun restricted(room: PartyState): Boolean = room.members.any { it.id == room.you && it.playbackRestricted }

    private class Seat(val fileId: Int, val player: Player)

    /** What the server said to a request sent and answered at these times of the monotonic clock. */
    private class Answer(val outcome: Outcome<PartyState?>, val sentMs: Long, val receivedMs: Long)

    public companion object {
        /** How long the app may be out of sight before it leaves the session. */
        public val LEAVE_IN_BACKGROUND_AFTER: Duration = 15.seconds

        private const val TAG = "Party"
        private const val MS_PER_S = 1000.0
        private val HOST_COMMANDS = setOf(PartyCommandKind.Start, PartyCommandKind.Continue, PartyCommandKind.Next)

        private fun problemOf(error: AppError): PartyProblem =
            if (error is AppError.Unreachable) PartyProblem.Unreachable else PartyProblem.Failed
    }
}
