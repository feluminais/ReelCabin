package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.SavedConnection
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.RenameAccountRequest
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

public data class AccountIdentity(
    val serverName: String,
    val address: String,
    val accountName: String,
    val pendingAccountName: String? = null,
    val ownerName: String? = null,
)

public enum class RenameOutcome { Synced, Queued, Taken, Invalid }

/**
 * Keeps the signed-in account's name in step with the server: pulls updates on connect and `account-changed` SSE,
 * renames via `PUT me/name`, queues a rename on disk while offline, and notifies [onRenamed] when the confirmed name
 * changes so local stores (progress outbox, library cache, downloads) move with it.
 *
 * Keep in step with ViewerAccount.cs.
 */
public class AccountProfile(
    initial: SavedConnection,
    private val api: Api,
    private val monitor: ConnectionMonitor,
    private val account: Account,
    private val onRenamed: suspend (oldName: String, newName: String) -> Unit = { _, _ -> },
) {
    private val fingerprint = initial.endpoint.fingerprint
    private val gate = Mutex()

    private val _state = MutableStateFlow(
        AccountIdentity(
            serverName = initial.endpoint.serverName,
            address = initial.endpoint.addresses.firstOrNull().orEmpty(),
            accountName = initial.accountName,
            pendingAccountName = initial.pendingAccountName,
        ),
    )
    public val state: StateFlow<AccountIdentity> = _state.asStateFlow()

    /**
     * Renames this account. If the server can't be reached, queues the new name on disk so the next connection
     * sends it automatically.
     */
    public suspend fun rename(name: String): RenameOutcome {
        val trimmed = name.trim()
        if (trimmed.isEmpty() || trimmed.length > MAX_NAME_LENGTH) return RenameOutcome.Invalid

        return gate.withLock {
            val now = _state.value
            if (now.accountName == trimmed) {
                if (now.pendingAccountName != null) setPending(null)
                return@withLock RenameOutcome.Synced
            }

            setPending(trimmed)

            when (val outcome = apiCall { api.send<MeReply>("PUT", ME_NAME, RenameAccountRequest(trimmed)) }) {
                is Outcome.Ok -> {
                    applyConfirmed(outcome.value)
                    RenameOutcome.Synced
                }
                is Outcome.Err -> {
                    monitor.report(outcome.error)
                    when (val error = outcome.error) {
                        is AppError.Api -> {
                            setPending(null)
                            if (error.code == ApiErrorCode.NameTaken) RenameOutcome.Taken else RenameOutcome.Invalid
                        }
                        is AppError.Unreachable, AppError.IdentityChanged -> RenameOutcome.Queued
                        else -> {
                            setPending(null)
                            RenameOutcome.Invalid
                        }
                    }
                }
            }
        }
    }

    /** Flushes any queued rename first, then pulls current account details from the server. */
    public suspend fun sync() {
        if (monitor.state.value.isFinal) return

        gate.withLock {
            val pending = _state.value.pendingAccountName
            if (pending != null) {
                when (val outcome = apiCall { api.send<MeReply>("PUT", ME_NAME, RenameAccountRequest(pending)) }) {
                    is Outcome.Ok -> {
                        applyConfirmed(outcome.value)
                        return
                    }
                    is Outcome.Err -> {
                        monitor.report(outcome.error)
                        when (val error = outcome.error) {
                            is AppError.Api -> if (error.code == ApiErrorCode.NameTaken || error.code == ApiErrorCode.BadRequest) {
                                Log.w(TAG, "Queued rename refused: ${error.code}")
                                setPending(null)
                            } else {
                                return
                            }
                            else -> return
                        }
                    }
                }
            }

            when (val outcome = apiCall { api.get<MeReply>(ME) }) {
                is Outcome.Ok -> applyConfirmed(outcome.value)
                is Outcome.Err -> monitor.report(outcome.error)
            }
        }
    }

    private suspend fun setPending(pending: String?) {
        val current = _state.value
        account.updateName(fingerprint, current.accountName, pending)
        _state.value = current.copy(pendingAccountName = pending)
    }

    private suspend fun applyConfirmed(me: MeReply) {
        val current = _state.value
        val oldName = current.accountName
        val nameChanged = oldName != me.name
        if (nameChanged) onRenamed(oldName, me.name)
        if (nameChanged || current.pendingAccountName != null) {
            account.updateName(fingerprint, me.name, null)
        }
        _state.value = current.copy(
            accountName = me.name,
            pendingAccountName = null,
            ownerName = me.ownerName,
        )
    }

    public companion object {
        public const val MAX_NAME_LENGTH: Int = 64
        public const val ACCOUNT_CHANGED_EVENT: String = "account-changed"
        private const val TAG = "Account"
        private const val ME = "me"
        private const val ME_NAME = "me/name"
    }
}
