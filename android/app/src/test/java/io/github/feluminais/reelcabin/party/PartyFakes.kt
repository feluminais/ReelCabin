package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommand
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyLines
import io.github.feluminais.reelcabin.net.PartyMember
import io.github.feluminais.reelcabin.net.PartyMessage
import io.github.feluminais.reelcabin.net.PartyState
import io.github.feluminais.reelcabin.net.PartyStatus
import io.github.feluminais.reelcabin.net.PartySummary
import io.github.feluminais.reelcabin.player.ConnectionStats
import io.github.feluminais.reelcabin.player.FilmSource
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.player.Player
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.player.VideoFit
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.Collections
import java.util.concurrent.atomic.AtomicInteger

internal const val T0 = 1_800_000_000_000L
internal const val ME = 0
internal const val HOST_SEAT = 5
internal const val TITLE_ID = 3
internal const val FILE_ID = 12
internal const val HOUR_S = 6_000.0
internal const val BYTES_PER_S = 1_500_000L

/**
 * One room on a server, as the server holds it, with this phone in seat [ME]. [room] null is a room that is gone;
 * [unreachable] a server that can't be reached. Each reply is the room as this phone sees it, at [now].
 */
internal class FakeParties(private val now: () -> Long) : PartyService {
    var room: PartyState? = null
    var unreachable: Boolean = false
    var others: List<PartySummary> = emptyList()

    val calls: MutableList<String> = Collections.synchronizedList(mutableListOf())
    val commands: MutableList<PartyCommand> = Collections.synchronizedList(mutableListOf())
    val reports: MutableList<PartyStatus> = Collections.synchronizedList(mutableListOf())

    private val _news = MutableSharedFlow<PartyNews>(extraBufferCapacity = 8)
    override val news: Flow<PartyNews> = _news

    val lines: MutableList<PartyMessage> = Collections.synchronizedList(mutableListOf())

    /** What [say] answers instead of putting the text into the chat. */
    var refusal: AppError? = null

    /** A new line in the room's chat, which this phone hears of when [told]. */
    fun write(text: String, name: String? = null, from: Int? = name?.let { HOST_SEAT }, replaces: Long? = null, told: Boolean = true) {
        val line = add(text, name, from, replaces)
        if (told) _news.tryEmit(PartyNews.Lines(PartyLines(ROOM_ID, listOf(line))))
    }

    private fun add(text: String, name: String?, from: Int?, replaces: Long? = null): PartyMessage {
        val line = PartyMessage((lines.lastOrNull()?.id ?: 0) + 1, now(), text, from, name, replaces)
        lines += line
        room = room?.copy(lastMessageId = line.id)
        return line
    }

    override suspend fun say(id: String, text: String): Outcome<PartyMessage?> = act("say") {
        refusal?.let { Outcome.Err(it) } ?: Outcome.Ok(room?.let { add(text, "Phone", ME) })
    }

    override suspend fun messages(id: String, after: Long): Outcome<List<PartyMessage>?> = act("messages") {
        Outcome.Ok(room?.let { lines.filter { line -> line.id > after } })
    }

    fun raiseChanged() {
        _news.tryEmit(PartyNews.Changed)
    }

    /** Sends this phone the room as it is now, or as it was. */
    fun pushState(state: PartyState = checkNotNull(room)) {
        _news.tryEmit(PartyNews.State(state.copy(you = ME, nowMs = now())))
    }

    /** A room Anna (the host) started [startedAgoMs] ago at [startS], playing ever since. */
    fun openStartedRoom(startS: Double = 100.0, startedAgoMs: Long = 10_000, control: PartyControl = PartyControl.Anyone) {
        room = PartyState(
            id = ROOM_ID, fileId = FILE_ID, titleId = TITLE_ID, title = "The Film", control = control, started = true,
            playing = true, positionS = startS, atMs = now() - startedAgoMs, seq = 1, ended = false,
            members = listOf(PartyMember(HOST_SEAT, "Anna", MemberState.Playing, isHost = true)), you = -1, nowMs = now(),
        )
    }

    /** Changes the room as another member's command would, moving its Seq on. */
    fun change(edit: (PartyState) -> PartyState) {
        val current = checkNotNull(room)
        room = edit(current).copy(seq = current.seq + 1)
    }

    /** The host pauses where the room is now. */
    fun hostPauses() = change { it.copy(playing = false, positionS = expectedS(it), atMs = now()) }

    fun expectedS(state: PartyState): Double = if (state.playing) state.positionS + (now() - state.atMs) / 1000.0 else state.positionS

    override suspend fun list(): Outcome<List<PartySummary>> = act("list") {
        Outcome.Ok(others + listOfNotNull(room?.let { PartySummary(it.id, it.fileId, it.titleId, it.title, "Anna", it.members.size) }))
    }

    override suspend fun create(fileId: Int): Outcome<PartyState?> = act("create") {
        room = PartyState(
            id = ROOM_ID, fileId = fileId, titleId = TITLE_ID, title = "The Film", control = PartyControl.Anyone, started = false,
            playing = false, positionS = 0.0, atMs = now(), seq = 1, ended = false,
            members = listOf(PartyMember(ME, "Phone", MemberState.Loading, isHost = true)), you = ME, nowMs = now(),
        )
        reply()
    }

    override suspend fun get(id: String): Outcome<PartyState?> = act("get") { reply() }

    override suspend fun join(id: String): Outcome<PartyState?> = act("join") {
        room = room?.let { r ->
            if (r.blocked || r.members.any { it.id == ME }) {
                r
            } else {
                r.copy(members = r.members + PartyMember(ME, "Phone", MemberState.Loading, false))
            }
        }
        reply()
    }

    override suspend fun leave(id: String): Outcome<Unit> = act("leave") {
        room = room?.let { r -> r.copy(members = r.members.filter { it.id != ME }) }
        Outcome.Ok(Unit)
    }

    /** What a command waits for on its way to the room. */
    var way: suspend () -> Unit = {}

    override suspend fun command(id: String, command: PartyCommand): Outcome<PartyState?> {
        way()
        return take(command)
    }

    private fun take(command: PartyCommand): Outcome<PartyState?> = act("command") {
        commands += command
        if (command.seq == room?.seq && room?.let { r -> r.canSteer(ME) } == true) obey(command)
        reply()
    }

    // Moves the room as the server would.
    private fun obey(command: PartyCommand) {
        val to = command.positionS
        when {
            command.kind == PartyCommandKind.Seek && to != null -> change { it.copy(positionS = to, atMs = now()) }
            command.kind == PartyCommandKind.Pause -> hostPauses()
            command.kind == PartyCommandKind.Play -> change { it.copy(playing = true, atMs = now()) }
        }
    }

    override suspend fun setControl(id: String, control: PartyControl): Outcome<PartyState?> = act("control") {
        room = room?.copy(control = control)
        reply()
    }

    override suspend fun report(id: String, status: PartyStatus): Outcome<PartyState?> = act("status") {
        reports += status
        reply()
    }

    private fun reply(): Outcome<PartyState?> {
        val r = room ?: return Outcome.Ok(null)
        if (r.blocked) return Outcome.Ok(r.copy(you = -1, members = emptyList(), nowMs = now()))
        return Outcome.Ok(if (r.members.any { it.id == ME }) r.copy(you = ME, nowMs = now()) else null)
    }

    private fun <T> act(call: String, answer: () -> Outcome<T>): Outcome<T> {
        calls += call
        return if (unreachable) Outcome.Err(AppError.Unreachable()) else answer()
    }

    companion object {
        const val ROOM_ID = "r1"
    }
}

/** A player that runs on the test's clock from where it was last put, and keeps the commands it was given. */
internal class ClockPlayer(private val now: () -> Long) : Player {
    private val _state = MutableStateFlow(PlayerState())
    override val state: StateFlow<PlayerState> = _state.asStateFlow()
    val commands: MutableList<String> = Collections.synchronizedList(mutableListOf())
    var closed: Boolean = false
        private set

    val speeds: MutableList<Double> = Collections.synchronizedList(mutableListOf())
    private var speed = 1.0
    private var anchorS = 0.0
    private var anchorMs = 0L
    private var playing = false
    private var loaded = false

    /** What is read ahead, and how often anyone asked. */
    var bufferedS = 60.0
    val statsReads = AtomicInteger()

    // At the end of the file until it is seeked, as mpv keeps it.
    private var atEnd = false

    /** The file is open at [positionS], playing or not. */
    fun load(positionS: Double, playing: Boolean) {
        loaded = true
        put(positionS, playing)
    }

    /** Has no file open, as while it opens one again. */
    fun unload() {
        loaded = false
        _state.value = PlayerState()
    }

    /** Shows where it has run to by [atMs]. */
    fun runTo(atMs: Long) {
        if (!loaded) return
        _state.value = PlayerState(open = "film", playing = playing, positionS = positionAt(atMs), durationS = HOUR_S, ended = atEnd)
    }

    /** Has no more data to play. */
    fun starve() {
        _state.value = _state.value.copy(buffering = true)
    }

    /** Reached the end of the file, where it stays paused until a seek. */
    fun ended() {
        atEnd = true
        put(positionAt(now()), playing = false)
    }

    override fun open(source: FilmSource, startS: Double, paused: Boolean, subtitleUrls: List<String>, tracks: PlaybackTracks) = Unit

    override fun reopen(startS: Double, paused: Boolean) = Unit

    override fun change(source: FilmSource, startS: Double, paused: Boolean) = Unit

    override fun play() {
        commands += "play"
        put(positionAt(now()), playing = true)
    }

    override fun pause() {
        commands += "pause"
        put(positionAt(now()), playing = false)
    }

    override fun seek(positionS: Double) {
        commands += "seek $positionS"
        atEnd = false
        put(positionS, playing)
    }

    override fun selectAudio(id: Int) = Unit

    override fun selectSubtitle(id: Int?) = Unit

    override fun setSpeed(speed: Double) {
        speeds += speed
        val at = positionAt(now())
        this.speed = speed
        put(at, playing)
    }

    override fun setFit(fit: VideoFit) = Unit

    override suspend fun readConnectionStats(): ConnectionStats {
        statsReads.incrementAndGet()
        return ConnectionStats(BYTES_PER_S, bufferedS)
    }

    override fun close() {
        closed = true
    }

    private fun positionAt(atMs: Long): Double = if (playing) anchorS + (atMs - anchorMs) / 1000.0 * speed else anchorS

    private fun put(positionS: Double, playing: Boolean) {
        anchorS = positionS
        anchorMs = now()
        this.playing = playing
        runTo(now())
    }
}
