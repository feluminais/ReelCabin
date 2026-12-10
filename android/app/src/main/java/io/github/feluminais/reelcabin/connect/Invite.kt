package io.github.feluminais.reelcabin.connect

import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ServerEndpoint
import kotlinx.serialization.Serializable
import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.CodingErrorAction
import java.util.Base64

/**
 * What an invite carries. [addresses] are where to reach the server, in the order to try them. [fingerprint] is the
 * SHA-256 of its certificate, which the client pins. [code] is spent by redeeming it, so toString leaves it out.
 */
@Serializable
public class InvitePayload(
    public val serverName: String,
    public val addresses: List<String>,
    public val fingerprint: String,
    public val code: String,
) {
    public val endpoint: ServerEndpoint get() = ServerEndpoint(serverName, addresses, fingerprint)

    override fun toString(): String = "InvitePayload(serverName=$serverName, addresses=$addresses)"
}

/** The one string a person passes on to invite someone: "mb1-" and the payload as base64url JSON. */
public object Invite {
    /** What every invite starts with. */
    public const val PREFIX: String = "mb1-"

    /**
     * Takes pasted text as it comes, so spaces and line breaks picked up on the way are ignored.
     *
     * @return null unless the text is an invite with every field present.
     */
    public fun decode(text: String): InvitePayload? {
        val compact = text.filterNot { it.isWhitespace() }
        if (!compact.startsWith(PREFIX)) return null

        val decoded = try {
            val bytes = Base64.getUrlDecoder().decode(compact.substring(PREFIX.length))
            val json = Charsets.UTF_8.newDecoder()
                .onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT)
                .decode(ByteBuffer.wrap(bytes))
                .toString()
            ApiJson.decodeFromString<InvitePayload>(json)
        } catch (_: IllegalArgumentException) {
            // Not base64, or JSON that isn't an invite: SerializationException is an IllegalArgumentException.
            null
        } catch (_: CharacterCodingException) {
            null
        }

        return decoded?.takeIf { it.isComplete() }
    }

    // The JSON comes from a stranger's paste, so the declared types promise nothing yet.
    private fun InvitePayload.isComplete(): Boolean =
        serverName.isNotEmpty() &&
            ServerEndpoint.isFingerprint(fingerprint) &&
            code.isNotEmpty() &&
            addresses.isNotEmpty() &&
            addresses.all { it.isNotEmpty() }
}
