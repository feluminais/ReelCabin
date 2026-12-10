package io.github.feluminais.reelcabin.connect

import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.toHex
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.SocketException
import java.net.SocketTimeoutException
import java.security.SecureRandom
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.time.TimeSource

/** A server that answered. [address] is host and port with no scheme. [name] is null unless it waits for a new device. */
public data class FoundServer(
    public val address: String,
    public val fingerprint: String,
    public val name: String?,
    public val api: Int,
)

/** Looks for servers on the local network. */
public interface ServerFinder {
    /**
     * Whoever answers, one entry per certificate. Nothing here proves who answered: only the pin of a later connection
     * does. Empty when nobody does, or when there is no network to ask on. [fingerprint] asks for that server alone.
     */
    public suspend fun find(fingerprint: String?): List<FoundServer>
}

/** Whether Android needs to be asked before this app reaches devices on the local network. */
public interface LocalNetworkAccess {
    public fun needsAsking(): Boolean
}

/** "Who is sharing here?" [nonce] comes back in the reply. [fingerprint] asks one server alone, or every one when null. */
@Serializable
public data class DiscoveryProbe(
    public val app: String,
    public val v: Int,
    public val nonce: String,
    public val fingerprint: String?,
)

/** [port] is where the server's HTTPS listens. Its address is wherever the reply came from. */
@Serializable
public data class DiscoveryReply(
    public val app: String,
    public val v: Int,
    public val nonce: String,
    public val port: Int,
    public val fingerprint: String,
    public val api: Int,
    public val name: String? = null,
)

/**
 * The datagrams that find a server on a local network: one JSON object each, over UDP.
 *
 * Keep in step with Discovery.cs: the desktop's server reads these bytes, and tests/fixtures/discovery holds what it
 * sends and takes.
 */
public object Discovery {
    /** Fixed, whatever TCP port the server uses: a device that is looking can't know that one. */
    public const val PORT: Int = 47880
    public const val MAX_BYTES: Int = 512

    private const val APP = "reelcabin"
    private const val VERSION = 1
    private const val MAX_NONCE = 64
    private const val MAX_NAME = 64
    private const val MAX_PORT = 65535

    private val writer = Json { explicitNulls = true }
    private val reader = Json { ignoreUnknownKeys = true }

    public fun probe(nonce: String, fingerprint: String?): ByteArray =
        writer.encodeToString(DiscoveryProbe.serializer(), DiscoveryProbe(APP, VERSION, nonce, fingerprint)).encodeToByteArray()

    /** The reply in [data], or null for anything that isn't exactly one: anyone on the network can send these bytes. */
    public fun readReply(data: ByteArray): DiscoveryReply? {
        if (data.isEmpty() || data.size > MAX_BYTES) return null
        val reply = try {
            reader.decodeFromString(DiscoveryReply.serializer(), data.decodeToString(throwOnInvalidSequence = true))
        } catch (_: SerializationException) {
            return null
        } catch (_: IllegalArgumentException) {
            return null
        } catch (_: CharacterCodingException) {
            return null
        }
        val valid = reply.app == APP && reply.v == VERSION && reply.nonce.length in 1..MAX_NONCE &&
            reply.port in 1..MAX_PORT && ServerEndpoint.isFingerprint(reply.fingerprint)
        return if (valid) reply.copy(name = cleanName(reply.name)) else null
    }

    // Whoever is on the network wrote it, and it lands on screen: direction overrides could make it read as something else.
    private fun cleanName(name: String?): String? {
        if (name == null) return null
        val plain = name.codePoints().filter { Character.getType(it).toByte() !in HIDDEN }.toArray()
        val trimmed = String(plain, 0, plain.size).trim()
        val kept = trimmed.codePoints().limit(MAX_NAME.toLong()).toArray().let { String(it, 0, it.size) }.trim()
        return kept.ifEmpty { null }
    }

    private val HIDDEN = setOf(Character.CONTROL, Character.FORMAT, Character.LINE_SEPARATOR, Character.PARAGRAPH_SEPARATOR)
}

/**
 * Broadcasts [Discovery] probes and gathers the replies.
 *
 * Keep in step with ServerFinder.cs: how often the probe goes out, how long replies are taken and which reply wins for
 * a server reached over two networks.
 *
 * [targets] gives where to send. By default the broadcast address of each Wi-Fi or Ethernet network the phone is on.
 */
public class UdpServerFinder(
    private val targets: () -> List<InetSocketAddress> = ::broadcasts,
    private val window: Duration = 2.seconds,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) : ServerFinder {
    override suspend fun find(fingerprint: String?): List<FoundServer> = withContext(io) {
        val to = targets()
        if (to.isEmpty()) return@withContext emptyList()

        val socket = try {
            DatagramSocket(0).apply { broadcast = true }
        } catch (_: SocketException) {
            return@withContext emptyList()
        }

        socket.use {
            val nonce = ByteArray(NONCE_BYTES).also(SecureRandom()::nextBytes).toHex()
            val probe = Discovery.probe(nonce, fingerprint)
            coroutineScope {
                val asking = launch { ask(socket, to, probe) }
                val found = listen(socket, nonce, fingerprint)
                asking.cancel()
                found
            }
        }
    }

    // A datagram can be lost, so the question goes out more than once across the window.
    private suspend fun ask(socket: DatagramSocket, to: List<InetSocketAddress>, probe: ByteArray) {
        repeat(SENDS) {
            for (target in to) {
                try {
                    socket.send(DatagramPacket(probe, probe.size, target))
                } catch (_: IOException) {
                    // One network that can't be sent to, such as one just left, says nothing about the rest.
                } catch (_: IllegalArgumentException) {
                    // An address of a kind this socket can't send to.
                }
            }
            delay(window / SENDS)
        }
    }

    private suspend fun listen(socket: DatagramSocket, nonce: String, wanted: String?): List<FoundServer> {
        val found = LinkedHashMap<String, FoundServer>()
        val deadline = TimeSource.Monotonic.markNow() + window
        // One byte over the limit, so a longer datagram shows as too long instead of arriving cut short.
        val buffer = ByteArray(Discovery.MAX_BYTES + 1)
        while (true) {
            currentCoroutineContext().ensureActive()
            val left = -deadline.elapsedNow()
            val packet = DatagramPacket(buffer, buffer.size)
            if (!left.isPositive() || !socket.receiveWithin(packet, left)) break
            keep(found, packet, nonce, wanted)
        }
        return found.values.toList()
    }

    /** False when nothing came in time, or the socket failed. */
    private fun DatagramSocket.receiveWithin(packet: DatagramPacket, left: Duration): Boolean =
        try {
            soTimeout = left.inWholeMilliseconds.coerceAtLeast(1).toInt()
            receive(packet)
            true
        } catch (_: SocketTimeoutException) {
            false
        } catch (_: IOException) {
            false
        }

    /** Adds the server [packet] answers for, when it answers this probe and isn't listed already. */
    private fun keep(found: MutableMap<String, FoundServer>, packet: DatagramPacket, nonce: String, wanted: String?) {
        val reply = Discovery.readReply(packet.data.copyOf(packet.length)) ?: return
        if (reply.nonce != nonce) return
        if (wanted != null && !reply.fingerprint.equals(wanted, ignoreCase = true)) return

        // A server reached over two networks answers on both. The reply that carries its name is the one to keep.
        val key = reply.fingerprint.lowercase()
        val known = found[key]
        val skip = if (known == null) found.size >= MOST_SERVERS else known.name != null || reply.name == null
        if (skip) return

        val host = packet.address.hostAddress ?: return
        val address = if (':' in host) "[$host]:${reply.port}" else "$host:${reply.port}"
        found[key] = FoundServer(address, key, reply.name, reply.api)
    }

    private companion object {
        const val SENDS = 3
        const val NONCE_BYTES = 16

        // Far more than a home has. Anyone on the network can reply with made-up certificates without end.
        const val MOST_SERVERS = 32
    }
}

/** The broadcast address of each network the phone is on that has one: Wi-Fi and Ethernet, not mobile data. */
private fun broadcasts(): List<InetSocketAddress> =
    try {
        NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
            .filter { it.isUp && !it.isLoopback && !it.isPointToPoint && !it.isVirtual }
            .flatMap { it.interfaceAddresses }
            .filter { it.address is Inet4Address }
            .mapNotNull { it.broadcast }
            .distinct()
            .map { InetSocketAddress(it, Discovery.PORT) }
    } catch (_: SocketException) {
        emptyList()
    }
