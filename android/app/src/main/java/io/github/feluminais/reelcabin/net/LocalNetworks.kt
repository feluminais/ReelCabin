package io.github.feluminais.reelcabin.net

import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketException

/** An address this phone has, and how many of its leading bits are its network's. */
public data class LocalAddress(val address: InetAddress, val networkBits: Int)

/** The networks this phone is on. */
public object LocalNetworks {
    /** This phone's address on each network but a VPN's. Empty when Android won't say. */
    public fun addresses(): Set<LocalAddress> =
        try {
            NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
                .filter { it.isUp && !it.isLoopback && !it.isPointToPoint }
                .flatMap { it.interfaceAddresses }
                .map { LocalAddress(it.address, it.networkPrefixLength.toInt()) }
                .toSet()
        } catch (_: SocketException) {
            emptySet()
        }

    /** Whether [address] is this phone or on one of the networks of [own], and so not somewhere out on the internet. */
    public fun isNearby(address: InetAddress, own: Set<LocalAddress>): Boolean =
        address.isLoopbackAddress || own.any { it.networkBits > 0 && sameStart(it.address.address, address.address, it.networkBits) }

    private fun sameStart(one: ByteArray, other: ByteArray, bits: Int): Boolean =
        one.size == other.size && (0 until bits).all { bit ->
            val mask = HIGHEST_BIT ushr bit % Byte.SIZE_BITS
            val at = bit / Byte.SIZE_BITS
            one[at].toInt() and mask == other[at].toInt() and mask
        }

    private const val HIGHEST_BIT = 0x80
}
