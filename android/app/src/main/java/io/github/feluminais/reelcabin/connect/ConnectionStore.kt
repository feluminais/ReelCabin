package io.github.feluminais.reelcabin.connect

import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ServerEndpoint
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption

/** The server this device joined, the account it joined as and what the device is called there. */
@Serializable
public data class SavedConnection(
    public val endpoint: ServerEndpoint,
    public val accountName: String,
    public val deviceName: String,
    public val pendingAccountName: String? = null,
)

/**
 * The saved connection, as a JSON file in app-private storage. It holds no token: that is [TokenStore]'s alone. Every
 * method reads or writes the file, so callers keep it off the main thread.
 */
public class ConnectionStore(private val file: File) {
    private val gate = Any()

    /**
     * @return null when none is saved, or the file can't be read as one.
     * @throws IOException the file couldn't be read.
     */
    public fun read(): SavedConnection? = synchronized(gate) { load() }

    /** @throws IOException it couldn't be saved. */
    public fun write(connection: SavedConnection) {
        synchronized(gate) { file.writeAtomically(ApiJson.encodeToString(connection).encodeToByteArray()) }
    }

    /** @throws IOException the file couldn't be deleted. */
    public fun clear() {
        synchronized(gate) {
            if (file.exists() && !file.delete()) throw IOException("The connection file couldn't be deleted.")
        }
    }

    /**
     * Puts [address] first among the saved server's addresses. Nothing else about the connection changes, and nothing
     * at all when the saved server is another one or there is none, as after a sign-out.
     *
     * Keep in step with ConnectionAddresses in ServerLocator.cs: both keep the same number of addresses.
     *
     * @throws IOException it couldn't be saved.
     */
    public fun remember(fingerprint: String, address: String) {
        synchronized(gate) {
            val saved = load() ?: return
            val endpoint = saved.endpoint
            if (!endpoint.fingerprint.equals(fingerprint, ignoreCase = true)) return
            if (endpoint.addresses.firstOrNull().equals(address, ignoreCase = true)) return

            val addresses = (listOf(address) + endpoint.addresses.filterNot { it.equals(address, ignoreCase = true) }).take(MOST)
            val connection = saved.copy(endpoint = endpoint.copy(addresses = addresses))
            file.writeAtomically(ApiJson.encodeToString(connection).encodeToByteArray())
        }
    }

    /**
     * Updates the saved account name and optional queued rename when [fingerprint] matches the saved server.
     *
     * @throws IOException it couldn't be saved.
     */
    public fun updateName(fingerprint: String, accountName: String, pendingAccountName: String?) {
        synchronized(gate) {
            val saved = load() ?: return
            if (!saved.endpoint.fingerprint.equals(fingerprint, ignoreCase = true)) return
            if (saved.accountName == accountName && saved.pendingAccountName == pendingAccountName) return

            val connection = saved.copy(accountName = accountName, pendingAccountName = pendingAccountName)
            file.writeAtomically(ApiJson.encodeToString(connection).encodeToByteArray())
        }
    }

    private fun load(): SavedConnection? {
        if (!file.exists()) return null
        return try {
            ApiJson.decodeFromString<SavedConnection>(file.readText())
        } catch (e: IllegalArgumentException) {
            // Damaged: the device joins again.
            Log.w(TAG, "The saved connection can't be read: ${e.javaClass.simpleName}")
            null
        }
    }

    private companion object {
        const val TAG = "Connection"

        // Enough for a home address, a public one and a few the router has handed out since.
        const val MOST = 8
    }
}

/** What redeeming an invite gave: the token is the device's from now on, so toString leaves it out. */
public class Joined(public val endpoint: ServerEndpoint, public val token: String, public val accountName: String) {
    override fun toString(): String = "Joined(server=${endpoint.serverName}, accountName=$accountName)"
}

/** The saved connection and its token, which are no use apart. */
public class Account(
    private val connections: ConnectionStore,
    private val tokens: TokenStore,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) {
    /** The saved connection, or null when there is none or its token is gone. */
    public suspend fun saved(): Outcome<SavedConnection?> = ioCall {
        withContext(io) { connections.read()?.takeIf { tokens.read() != null } }
    }

    /** The token first: a connection saved without one would read as nothing saved anyway. */
    public suspend fun save(joined: Joined, deviceName: String): Outcome<Unit> = ioCall {
        withContext(io) {
            tokens.write(joined.token)
            connections.write(SavedConnection(joined.endpoint, joined.accountName, deviceName))
        }
    }

    public suspend fun signOut(): Outcome<Unit> = ioCall {
        withContext(io) {
            tokens.write(null)
            connections.clear()
        }
    }

    /** For a [io.github.feluminais.reelcabin.net.ServerLocator]: an address that answered with the pinned certificate. */
    public fun remember(fingerprint: String, address: String) {
        connections.remember(fingerprint, address)
    }

    /** Persists a confirmed or offline-queued account rename for the saved server. */
    public suspend fun updateName(fingerprint: String, accountName: String, pendingAccountName: String?): Outcome<Unit> = ioCall {
        withContext(io) { connections.updateName(fingerprint, accountName, pendingAccountName) }
    }

    /** For [io.github.feluminais.reelcabin.net.Api], which asks per request. */
    public fun token(): String? = tokens.read()
}

/**
 * Writes beside the file and moves the result over it, so a crash leaves the old file or the new one. The bytes reach
 * the disk before the move, or a power cut could leave the new one empty. That wait can be long, so the main thread
 * passes false for [throughToDisk].
 */
internal fun File.writeAtomically(bytes: ByteArray, throughToDisk: Boolean = true) {
    parentFile?.mkdirs()
    val temporary = File(parentFile, "$name.new")
    FileOutputStream(temporary).use {
        it.write(bytes)
        if (throughToDisk) it.fd.sync()
    }
    Files.move(temporary.toPath(), toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
}
