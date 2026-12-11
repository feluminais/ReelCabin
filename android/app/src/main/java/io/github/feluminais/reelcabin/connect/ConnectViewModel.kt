package io.github.feluminais.reelcabin.connect

import android.os.Bundle
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.createSavedStateHandle
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.downloads.StoredDownloads
import io.github.feluminais.reelcabin.net.ApiErrorCode
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.net.Inet6Address
import java.net.InetAddress
import java.net.UnknownHostException

public enum class ConnectStep { Loading, Start, Code, NewPassword, KnownPassword, Connected }

/** Two beats shown between reading a QR/invite and entering a password so fast LAN replies don't feel abrupt. */
public enum class HandoffPhase { Connecting, Accepted }

public data class ConnectHandoff(
    val serverName: String,
    val fromQrScan: Boolean,
    val phase: HandoffPhase,
)

/** The list of servers on this network that wait for a new device. */
public sealed interface Nearby {
    public data object Searching : Nearby

    /** In name order. Never empty. */
    public data class Found(val servers: List<FoundServer>) : Nearby

    public data object NothingFound : Nearby

    /** Android's permission to reach the local network was refused, so nothing can be searched for. */
    public data object Refused : Nearby
}

/** What Connect tells the viewer. The screen picks the words. */
public enum class ConnectMessage {
    NotAnInvite,
    ScanFailed,
    EnterCode,
    WrongCode,
    DeadCode,
    NoNearbyAnswer,
    NotVerified,
    Unreachable,
    IdentityChanged,
    InviteDead,
    Locked,
    Busy,
    Disabled,
    PasswordTooShort,
    PasswordTooEasy,
    PasswordsDiffer,
    EnterPassword,
    WrongPassword,
    Refused,
    SaveFailed,
    OtherDownloads,
    NotDeleted,
    Failed,
}

/** [canRetry]: the main button sends the same thing again. */
public data class Notice(val message: ConnectMessage, val canRetry: Boolean = false)

/** What the fields hold. A class, not a data class: its toString would print the passwords. */
public class Form(
    public val invite: String = "",
    public val code: String = "",
    public val password: String = "",
    public val repeat: String = "",
) {
    public fun copy(
        invite: String = this.invite,
        code: String = this.code,
        password: String = this.password,
        repeat: String = this.repeat,
    ): Form = Form(invite, code, password, repeat)

    override fun toString(): String = "Form(code=$code)"
}

public data class Connected(val serverName: String, val accountName: String)

public sealed interface ConnectEvent {
    /** Ask Android for the local network permission, and answer with [ConnectViewModel.onLocalNetworkAnswer]. */
    public data object AskLocalNetwork : ConnectEvent
}

/**
 * Joining a server: a nearby one with the 6-digit code it shows, or any one with a pasted invite. Both end in a
 * redeem, which saves the connection. A password stays in its field only until the server has answered.
 *
 * Downloads kept for another account, or from another server, are deleted before the new one is saved. The same account
 * on the same server gets back the ones the server's sign-out locked.
 *
 * @param deviceName what the server's owner sees this phone called.
 * @param savedState keeps the typed text and the step when Android ends the process in the background, which the
 *   normal way to connect invites: the invite or the code is looked up in another app. The factory always gives one.
 */
public class ConnectViewModel(
    private val account: Account,
    private val joiner: Joiner,
    private val finder: ServerFinder,
    private val localNetwork: LocalNetworkAccess,
    private val downloads: StoredDownloads,
    private val deviceName: String,
    private val handoffDelayMs: Long = 0L,
    private val savedState: SavedStateHandle? = null,
) : ViewModel() {
    private val _step = MutableStateFlow(ConnectStep.Loading)
    public val step: StateFlow<ConnectStep> = _step.asStateFlow()

    private val _nearby = MutableStateFlow<Nearby>(Nearby.Searching)
    public val nearby: StateFlow<Nearby> = _nearby.asStateFlow()

    /**
     * Snapshot state, which a recomposition reads as soon as it is written. A text field takes its text back from the
     * screen, and a flow would reach the screen only after a dispatch: a recomposition in between hands the field the
     * text from before the last key.
     */
    public var form: Form by mutableStateOf(Form())
        private set

    private val _busy = MutableStateFlow(false)
    public val busy: StateFlow<Boolean> = _busy.asStateFlow()

    private val _notice = MutableStateFlow<Notice?>(null)
    public val notice: StateFlow<Notice?> = _notice.asStateFlow()

    /** The server the code or password is for. */
    private val _serverName = MutableStateFlow<String?>(null)
    public val serverName: StateFlow<String?> = _serverName.asStateFlow()

    private val _connected = MutableStateFlow<Connected?>(null)
    public val connected: StateFlow<Connected?> = _connected.asStateFlow()

    private val _handoff = MutableStateFlow<ConnectHandoff?>(null)
    public val handoff: StateFlow<ConnectHandoff?> = _handoff.asStateFlow()

    private val _events = MutableSharedFlow<ConnectEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<ConnectEvent> = _events.asSharedFlow()

    private var opened = false
    private var search: Job? = null
    private var picked: FoundServer? = null

    // What a code got, until the server has taken it: the code itself is spent by then.
    private var paired: InvitePayload? = null
    private var invite: InvitePayload? = null
    private var pendingFromQr = false

    // Redeemed but not saved: the invite is spent, so a retry saves this again.
    private var joined: Joined? = null

    // Asked once before an invite's first connection to a private address. The answer stands for the rest of the screen.
    private var askedForInvite = false

    // The invite waits for that answer.
    private var waitingForAnswer = false

    // The step a restored draft goes back to once no saved connection turns up.
    private var resumeAt = ConnectStep.Start

    // Restored into a later step, nothing has searched the nearby list in this process yet.
    private var searchOnStart = false

    init {
        restoreDraft()
        savedState?.setSavedStateProvider(DRAFT) { draft() }
        viewModelScope.launch {
            val saved = (account.saved() as? Outcome.Ok)?.value
            if (saved != null) {
                _connected.value = Connected(saved.endpoint.serverName, saved.accountName)
                _step.value = ConnectStep.Connected
            } else {
                _step.value = resumeAt
                if (opened && resumeAt == ConnectStep.Start) beginNearby()
            }
        }
    }

    /**
     * The screen listens to [events]: on the first step the nearby list starts filling, once Android allows it. Later
     * calls do nothing.
     */
    public fun onOpened() {
        if (opened) return
        opened = true
        if (_step.value == ConnectStep.Start) beginNearby()
    }

    /** Back on the screen: a permission refused here may have been allowed in the app's settings meanwhile. */
    public fun onResumed() {
        if (_nearby.value == Nearby.Refused && !localNetwork.needsAsking()) onSearch()
    }

    /**
     * The phone signed out of the library it had joined: back to the first step. The nearby list fills once the screen
     * is open again and listening.
     */
    public fun onLeft() {
        opened = false
        joined = null
        askedForInvite = false
        waitingForAnswer = false
        forget()
        stopSearching(Nearby.Searching)
        _notice.value = null
        _busy.value = false
        _handoff.value = null
        _connected.value = null
        moveTo(ConnectStep.Start)
    }

    public fun onLocalNetworkAnswer(granted: Boolean) {
        if (granted) onSearch() else stopSearching(Nearby.Refused)

        // Asked before an invite's private address. Refused, its other addresses may still work.
        val waiting = invite.takeIf { waitingForAnswer }
        if (waiting != null) viewModelScope.launch { join(waiting, pendingFromQr) }
    }

    /** Fills the nearby list. Run again, it searches again. */
    public fun onSearch() {
        search?.cancel()
        _nearby.value = Nearby.Searching
        search = viewModelScope.launch {
            val found = finder.find(null)
                .filter { it.name != null }
                .sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER) { it.name.orEmpty() })
            _nearby.value = if (found.isEmpty()) Nearby.NothingFound else Nearby.Found(found)
        }
    }

    public fun onPick(server: FoundServer) {
        if (_busy.value) return
        picked = server
        paired = null
        _serverName.value = server.name
        form = form.copy(code = "")
        moveTo(ConnectStep.Code)
    }

    public fun onInviteChanged(text: String) {
        form = form.copy(invite = text)
        typed()
    }

    /** A scanned code holds the whole invite, so the viewer goes on at once. */
    public fun onInviteScanned(text: String) {
        if (_busy.value) return
        onInviteChanged(text)
        pendingFromQr = true
        onContinue()
    }

    /** The scanner couldn't open, for instance on a device without Google Play services. */
    public fun onScanFailed() {
        if (!_busy.value) say(ConnectMessage.ScanFailed)
    }

    public fun onCodeChanged(text: String) {
        form = form.copy(code = text)
        typed()
    }

    public fun onPasswordChanged(text: String) {
        form = form.copy(password = text)
        typed()
    }

    public fun onRepeatChanged(text: String) {
        form = form.copy(repeat = text)
        typed()
    }

    public fun onContinue() {
        if (_busy.value) return
        _notice.value = null
        _busy.value = true
        viewModelScope.launch {
            val saving = joined
            when {
                saving != null -> save(saving)
                _step.value == ConnectStep.Code -> pair()
                _step.value == ConnectStep.NewPassword -> setPassword()
                _step.value == ConnectStep.KnownPassword -> enterPassword()
                _step.value == ConnectStep.Start -> readInvite()
                else -> Unit
            }
            // A step that waits for the local network answer stays busy until it comes.
            if (!waitingForAnswer) _busy.value = false
        }
    }

    /** The answer to [ConnectMessage.OtherDownloads]: deletes them, then saves the account the server let in. */
    public fun onDeleteDownloads() {
        val saving = joined ?: return
        if (_busy.value) return
        _notice.value = null
        _busy.value = true
        viewModelScope.launch {
            if (downloads.removeAll() is Outcome.Err) say(ConnectMessage.NotDeleted) else save(saving)
            _busy.value = false
        }
    }

    /** Back from a step to the one before. A spent code leaves only the way back to the start. */
    public fun onBack() {
        if (_busy.value || joined != null) return
        when (_step.value) {
            ConnectStep.Code, ConnectStep.NewPassword, ConnectStep.KnownPassword -> {
                paired = null
                picked = null
                moveTo(ConnectStep.Start)
            }
            else -> Unit
        }
    }

    private suspend fun readInvite() {
        val fromQr = pendingFromQr
        val decoded = Invite.decode(form.invite)
        if (decoded == null) {
            pendingFromQr = false
            say(ConnectMessage.NotAnInvite)
            return
        }
        invite = decoded
        if (localNetwork.needsAsking() && !askedForInvite && decoded.addresses.any(::isLocalAddress)) {
            askedForInvite = true
            waitingForAnswer = true
            _events.tryEmit(ConnectEvent.AskLocalNetwork)
            return
        }
        join(decoded, fromQr)
    }

    private suspend fun pair() {
        // The code is shown in two halves, and may be typed that way.
        val code = form.code.filterNot { it.isWhitespace() }
        if (code.length != CODE_DIGITS || !code.all { it in '0'..'9' }) {
            say(ConnectMessage.EnterCode)
            return
        }
        val server = picked ?: return

        val invite = paired ?: when (val outcome = joiner.pair(server.address, code)) {
            is Outcome.Ok -> outcome.value.also { paired = it }
            is Outcome.Err -> {
                failed(outcome.error)
                return
            }
        }
        join(invite, fromQrScan = false)
    }

    /** A redeem with no password asks which form to show, and the server's refusal is the answer. */
    private suspend fun join(invite: InvitePayload, fromQrScan: Boolean) {
        waitingForAnswer = false
        pendingFromQr = false
        _busy.value = true
        this.invite = invite
        _serverName.value = invite.serverName
        _handoff.value = ConnectHandoff(invite.serverName, fromQrScan, HandoffPhase.Connecting)
        val outcome = coroutineScope {
            val request = async { joiner.redeem(invite, null, deviceName) }
            val dwell = launch { if (handoffDelayMs > 0L) delay(handoffDelayMs) }
            val result = request.await()
            val nextStep = nextStepFor(result)
            if (nextStep == null && result is Outcome.Err) {
                dwell.cancel()
            } else {
                dwell.join()
                if (handoffDelayMs > 0L) {
                    _handoff.value = ConnectHandoff(invite.serverName, fromQrScan, HandoffPhase.Accepted)
                    delay(handoffDelayMs)
                }
            }
            result
        }
        _handoff.value = null
        when (outcome) {
            is Outcome.Ok -> save(outcome.value)
            is Outcome.Err -> when (val next = nextStepFor(outcome)) {
                null -> failed(outcome.error)
                else -> moveTo(next)
            }
        }
        _busy.value = false
    }

    private fun nextStepFor(outcome: Outcome<Joined>): ConnectStep? {
        val code = ((outcome as? Outcome.Err)?.error as? AppError.Api)?.code
        return when (code) {
            ApiErrorCode.PasswordTooShort -> ConnectStep.NewPassword
            ApiErrorCode.WrongPassword -> ConnectStep.KnownPassword
            else -> null
        }
    }

    private suspend fun setPassword() {
        val typed = form
        when {
            typed.password.length < MIN_PASSWORD_LENGTH -> say(ConnectMessage.PasswordTooShort)
            typed.password != typed.repeat -> {
                form = typed.copy(repeat = "")
                say(ConnectMessage.PasswordsDiffer)
            }
            else -> redeem(typed.password)
        }
    }

    private suspend fun enterPassword() {
        val password = form.password
        if (password.isEmpty()) say(ConnectMessage.EnterPassword) else redeem(password)
    }

    private suspend fun redeem(password: String) {
        val current = invite ?: return
        when (val outcome = joiner.redeem(current, password, deviceName)) {
            is Outcome.Ok -> save(outcome.value)
            is Outcome.Err -> failed(outcome.error)
        }
    }

    private suspend fun save(redeemed: Joined) {
        clearPasswords()
        joined = redeemed
        val owner = Owner(redeemed.accountName, redeemed.endpoint.fingerprint)
        if (downloads.owner()?.same(owner) == false) return say(ConnectMessage.OtherDownloads)
        when (account.save(redeemed, deviceName)) {
            is Outcome.Ok -> {
                joined = null
                downloads.unlock(owner)
                forget()
                _connected.value = Connected(redeemed.endpoint.serverName, redeemed.accountName)
                _step.value = ConnectStep.Connected
            }
            is Outcome.Err -> say(ConnectMessage.SaveFailed, canRetry = true)
        }
    }

    private fun failed(error: AppError) {
        clearPasswords()
        val step = _step.value
        val notice = when (error) {
            is AppError.Api -> refusal(error.code, step)
            is AppError.Unreachable -> {
                // With no invite yet there is no server name to give.
                val message = if (step == ConnectStep.Code && paired == null) ConnectMessage.NoNearbyAnswer else ConnectMessage.Unreachable
                Notice(message, canRetry = true)
            }
            AppError.IdentityChanged -> {
                val message = if (step == ConnectStep.Code) ConnectMessage.NotVerified else ConnectMessage.IdentityChanged
                Notice(message, canRetry = true)
            }
            else -> Notice(ConnectMessage.Failed, canRetry = true)
        }
        _notice.value = notice
    }

    private fun refusal(code: ApiErrorCode, step: ConnectStep): Notice {
        val message = when (code) {
            ApiErrorCode.WrongCode -> ConnectMessage.WrongCode.also { form = form.copy(code = "") }
            // The code ran out, was used or was cancelled.
            ApiErrorCode.NotFound -> if (step == ConnectStep.Code) ConnectMessage.DeadCode else ConnectMessage.Refused
            ApiErrorCode.InviteDead -> ConnectMessage.InviteDead.also { moveTo(ConnectStep.Start) }
            ApiErrorCode.Locked -> ConnectMessage.Locked
            ApiErrorCode.Busy -> ConnectMessage.Busy
            ApiErrorCode.Disabled -> ConnectMessage.Disabled
            ApiErrorCode.PasswordTooShort -> ConnectMessage.PasswordTooShort
            ApiErrorCode.PasswordTooEasy -> ConnectMessage.PasswordTooEasy
            ApiErrorCode.WrongPassword -> ConnectMessage.WrongPassword
            else -> ConnectMessage.Refused
        }
        return Notice(message)
    }

    private fun moveTo(step: ConnectStep) {
        clearPasswords()
        _step.value = step
        if (step == ConnectStep.Start) {
            _serverName.value = null
            if (searchOnStart && opened) beginNearby()
        }
    }

    /**
     * What is kept for a process Android ends in the background. The system writes it to disk, so passwords, the invite
     * a code got and a redeemed token stay out, and a step that rests on one of them is kept as the step before it.
     */
    private fun draft(): Bundle {
        val now = if (_step.value == ConnectStep.Loading) resumeAt else _step.value
        val step = when {
            // The invite or code is spent and the token is gone.
            joined != null -> ConnectStep.Start
            // After a code, the password step rests on the invite the code got.
            picked != null && (now == ConnectStep.NewPassword || now == ConnectStep.KnownPassword) -> ConnectStep.Code
            else -> now
        }
        return Bundle().apply {
            putString(STEP, step.name)
            // The field takes any paste, and an oversized one would fail the whole save.
            putString(INVITE, form.invite.takeIf { it.length <= MAX_DRAFT_LENGTH })
            // A code the server took is spent.
            putString(CODE, form.code.takeIf { paired == null && it.length <= MAX_DRAFT_LENGTH })
            picked?.takeIf { step == ConnectStep.Code }?.let { server ->
                putString(ADDRESS, server.address)
                putString(FINGERPRINT, server.fingerprint)
                putString(NAME, server.name)
                putInt(API, server.api)
            }
        }
    }

    // No network call: Continue sends what was typed, as before the process ended.
    private fun restoreDraft() {
        val draft = savedState?.get<Bundle>(DRAFT) ?: return
        form = Form(invite = draft.getString(INVITE).orEmpty(), code = draft.getString(CODE).orEmpty())
        val address = draft.getString(ADDRESS)
        val fingerprint = draft.getString(FINGERPRINT)
        if (address != null && fingerprint != null) {
            picked = FoundServer(address, fingerprint, draft.getString(NAME), draft.getInt(API))
        }
        val step = ConnectStep.entries.firstOrNull { it.name == draft.getString(STEP) }
        // Which password form to show was the server's answer to this invite.
        if (step == ConnectStep.NewPassword || step == ConnectStep.KnownPassword) invite = Invite.decode(form.invite)
        resumeAt = when {
            step == ConnectStep.Code && picked != null -> step
            invite != null && step != null -> step
            else -> ConnectStep.Start
        }
        _serverName.value = if (resumeAt == ConnectStep.Code) picked?.name else invite?.serverName
        searchOnStart = resumeAt != ConnectStep.Start
    }

    private fun beginNearby() {
        searchOnStart = false
        if (localNetwork.needsAsking()) _events.tryEmit(ConnectEvent.AskLocalNetwork) else onSearch()
    }

    private fun stopSearching(to: Nearby) {
        search?.cancel()
        search = null
        _nearby.value = to
    }

    private fun say(message: ConnectMessage, canRetry: Boolean = false) {
        _notice.value = Notice(message, canRetry)
    }

    // What the message was about has changed. A field emptied by code leaves its message alone: the code says it next.
    private fun typed() {
        if (!_busy.value) _notice.value = null
    }

    private fun clearPasswords() {
        form = form.copy(password = "", repeat = "")
    }

    private fun forget() {
        form = Form()
        paired = null
        invite = null
        picked = null
        pendingFromQr = false
    }

    public companion object {
        private const val CODE_DIGITS = 6

        private const val DRAFT = "connect"
        private const val STEP = "step"
        private const val INVITE = "invite"
        private const val CODE = "code"
        private const val ADDRESS = "address"
        private const val FINGERPRINT = "fingerprint"
        private const val NAME = "name"
        private const val API = "api"

        // Far above a real invite, which is a few hundred characters, and far below the limit of saved state.
        private const val MAX_DRAFT_LENGTH = 4096

        // Keep in step with Passwords.MinLength in Passwords.cs: the server refuses anything shorter.
        public const val MIN_PASSWORD_LENGTH: Int = 10

        /** Duration per handoff beat (connecting, then accepted) so fast LAN responses remain legible. */
        public const val DEFAULT_HANDOFF_DELAY_MS: Long = 480L

        public fun factory(
            account: Account,
            joiner: Joiner,
            finder: ServerFinder,
            localNetwork: LocalNetworkAccess,
            downloads: StoredDownloads,
            deviceName: String,
            handoffDelayMs: Long = DEFAULT_HANDOFF_DELAY_MS,
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer {
                val saved = createSavedStateHandle()
                ConnectViewModel(account, joiner, finder, localNetwork, downloads, deviceName, handoffDelayMs, saved)
            }
        }
    }
}

/**
 * Whether [address], host and port, is on the local network as far as its text tells: a private, link-local or
 * loopback IP, or a .local name. Any other name is left to DNS, which this doesn't ask.
 */
internal fun isLocalAddress(address: String): Boolean {
    val host = if (address.startsWith("[")) address.substringAfter('[').substringBefore(']') else address.substringBeforeLast(':')
    if (host.endsWith(".local", ignoreCase = true)) return true

    // Only a literal goes to InetAddress, which would look any other text up in DNS.
    val ipv4 = IPV4.matches(host) && host.split('.').all { it.toInt() <= MAX_OCTET }
    val ipv6 = ':' in host && host.all { it in IPV6_CHARACTERS }
    if (!ipv4 && !ipv6) return false

    val ip = try {
        InetAddress.getByName(host)
    } catch (_: UnknownHostException) {
        return false
    }
    val uniqueLocal = ip is Inet6Address && (ip.address[0].toInt() and UNIQUE_LOCAL_MASK) == UNIQUE_LOCAL_PREFIX
    return ip.isSiteLocalAddress || ip.isLinkLocalAddress || ip.isLoopbackAddress || uniqueLocal
}

private val IPV4 = Regex("""\d{1,3}(\.\d{1,3}){3}""")
private const val IPV6_CHARACTERS = "0123456789abcdefABCDEF:."
private const val MAX_OCTET = 255

// fc00::/7.
private const val UNIQUE_LOCAL_MASK = 0xfe
private const val UNIQUE_LOCAL_PREFIX = 0xfc
