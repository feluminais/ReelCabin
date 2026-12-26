package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.Log
import kotlinx.serialization.DeserializationStrategy
import kotlinx.serialization.SerializationException

/**
 * Something the server said on the events connection.
 *
 * @param data what it sent along, as one line of JSON. Empty for an event that only says something happened.
 */
public data class ServerEvent(val name: String, val data: String = "") {
    /** What it sent along, or null when that is nothing, or nothing this version can read. */
    internal fun <T : Any> read(deserializer: DeserializationStrategy<T>): T? {
        if (data.isEmpty()) return null
        return try {
            ApiJson.decodeFromString(deserializer, data)
        } catch (e: SerializationException) {
            Log.w(TAG, "The event $name couldn't be read: ${e.javaClass.simpleName}")
            null
        }
    }

    private companion object {
        const val TAG = "Events"
    }
}
