package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.connect.FoundServer
import io.github.feluminais.reelcabin.connect.ServerFinder
import io.github.feluminais.reelcabin.core.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.async
import java.io.IOException
import kotlin.time.Duration.Companion.seconds
import kotlin.time.TimeMark
import kotlin.time.TimeSource

/**
 * Where [Api] turns when none of a server's saved addresses works: a search of the local network for the server's
 * certificate. Nothing proves an address it finds. The pin decides.
 *
 * Keep in step with ServerLocator.cs: one search answers the requests that fail together while a server is away.
 *
 * [scope] runs the shared search, so no one caller's giving up ends it. [reached] is told an address that answered with
 * the pinned certificate, on whichever thread found out.
 */
public class ServerLocator(
    private val finder: ServerFinder,
    private val fingerprint: String,
    private val scope: CoroutineScope,
    private val reached: (String) -> Unit,
    private val time: TimeSource = TimeSource.Monotonic,
) {
    private val gate = Any()
    private var search: Deferred<List<FoundServer>>? = null
    private var searchedAt: TimeMark? = null

    /** Addresses the server may be at now. */
    public suspend fun locate(): List<String> {
        val current = synchronized(gate) {
            val last = search
            val at = searchedAt
            if (last == null || at == null || (last.isCompleted && at.elapsedNow() >= REST)) {
                scope.async { finder.find(fingerprint) }.also {
                    search = it
                    searchedAt = time.markNow()
                }
            } else {
                last
            }
        }
        return current.await().map { it.address }
    }

    /** An address answered with the pinned certificate, so it is worth keeping. */
    public fun reached(address: String) {
        try {
            reached.invoke(address)
        } catch (e: IOException) {
            // Not saved: the next start searches again.
            Log.w(TAG, "Saving the server's address failed: ${e.javaClass.simpleName}")
        }
    }

    private companion object {
        const val TAG = "Locator"
        val REST = 10.seconds
    }
}
