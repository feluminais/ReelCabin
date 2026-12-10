package io.github.feluminais.reelcabin.connect

import io.github.feluminais.reelcabin.Fixtures
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.PairConfirmReply
import io.github.feluminais.reelcabin.net.PairConfirmRequest
import io.github.feluminais.reelcabin.net.PairRound1Reply
import io.github.feluminais.reelcabin.net.PairRound1Request
import io.github.feluminais.reelcabin.net.PairRound2Reply
import io.github.feluminais.reelcabin.net.PairRound2Request
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Test
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.security.SecureRandom
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertTrue

class PairingTest {
    private val exchange: JsonObject = Fixtures.json("pairing/exchange.json")
    private val session = text("session")
    private val fingerprint = text("fingerprint")

    // The desktop's two ends with fixed randoms wrote this exchange. The device side here, with the same randoms, must
    // send the same bytes and come out with the same key.
    @Test
    fun Pairing_MatchesTheServerExchange() {
        val device = PairingExchange(text("code"), FixedRandom(text("deviceRandom")))

        assertEquals(read<PairRound1Request>("round1").round1, device.round1)
        assertEquals(read<PairRound2Request>("round2").round2, device.receive(read<PairRound1Reply>("round1Reply").round1))
        device.receive(read<PairRound2Reply>("round2Reply").round2)

        assertEquals(read<PairConfirmRequest>("confirm").tag, device.tag(session, fingerprint))
        assertTrue(device.isServerTag(read<PairConfirmReply>("confirmReply").tag, session, fingerprint))
        assertTrue(device.isServerTag(read<PairConfirmReply>("confirmReply").tag, session, fingerprint.uppercase()))
    }

    @Test
    fun Pairing_WrongCode_TagsDiffer() {
        val device = PairingExchange("481517", FixedRandom(text("deviceRandom")))
        device.receive(read<PairRound1Reply>("round1Reply").round1)
        device.receive(read<PairRound2Reply>("round2Reply").round2)

        assertNotEquals(read<PairConfirmRequest>("confirm").tag, device.tag(session, fingerprint))
        assertFalse(device.isServerTag(read<PairConfirmReply>("confirmReply").tag, session, fingerprint))
    }

    // A relay in the middle shows its own certificate, so the device tags another fingerprint.
    @Test
    fun Pairing_AnotherCertificateOrSession_TagsDiffer() {
        val device = PairingExchange(text("code"), FixedRandom(text("deviceRandom")))
        device.receive(read<PairRound1Reply>("round1Reply").round1)
        device.receive(read<PairRound2Reply>("round2Reply").round2)
        val serverTag = read<PairConfirmReply>("confirmReply").tag

        assertFalse(device.isServerTag(serverTag, session, "b".repeat(64)))
        assertFalse(device.isServerTag(serverTag, "another-session", fingerprint))
        assertFalse(device.isServerTag(device.tag(session, fingerprint), session, fingerprint))
    }

    @Test
    fun Pairing_BadNumbers_AreRefused() {
        val round = read<PairRound1Reply>("round1Reply").round1
        val huge = java.util.Base64.getEncoder().encodeToString(ByteArray(4096) { 0x7f })
        val bad = listOf(
            round.copy(gx2 = ""),
            round.copy(gx2 = "not base64!"),
            round.copy(gx2 = "AA=="),
            round.copy(gx2 = "AQ=="),
            round.copy(proof1 = round.proof1.take(1)),
            round.copy(proof2 = listOf(round.proof2[0], huge)),
        )

        bad.forEach { assertFailsWith<PairingMessageException> { PairingExchange(text("code")).receive(it) } }
    }

    @Test
    fun Pairing_NoTag_BeforeTheExchangeIsDone() {
        assertFailsWith<IllegalStateException> { PairingExchange(text("code")).tag(session, fingerprint) }
    }

    private fun text(name: String): String = exchange.getValue(name).jsonPrimitive.content

    private inline fun <reified T> read(name: String): T = ApiJson.decodeFromJsonElement(exchange.getValue(name))

    /**
     * SHA-256(label + big-endian 32-bit block number), blocks from 0, bytes taken in order: the fixture's randoms.
     *
     * BouncyCastle for Java also blinds each exponent with a 7-bit random multiple of the group order, drawn as one byte,
     * which BouncyCastle for .NET doesn't. Blinding changes no number either end sends, so those draws are kept out of
     * the stream.
     */
    private class FixedRandom(label: String) : SecureRandom() {
        private val label = label.encodeToByteArray()
        private var block = ByteArray(0)
        private var blocks = 0
        private var used = 0

        override fun nextBytes(bytes: ByteArray) {
            if (bytes.size == 1) {
                bytes[0] = 0
                return
            }
            for (i in bytes.indices) {
                if (used == block.size) {
                    block = MessageDigest.getInstance("SHA-256").digest(label + ByteBuffer.allocate(4).putInt(blocks++).array())
                    used = 0
                }
                bytes[i] = block[used++]
            }
        }
    }
}
