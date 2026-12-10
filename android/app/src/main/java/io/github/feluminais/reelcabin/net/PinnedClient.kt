package io.github.feluminais.reelcabin.net

import android.annotation.SuppressLint
import okhttp3.ConnectionSpec
import okhttp3.OkHttpClient
import java.net.Proxy
import java.security.MessageDigest
import java.security.cert.Certificate
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

/**
 * The HTTPS client for one server. It trusts a certificate only when the certificate's SHA-256 equals the pin: no
 * system CA, no hostname check, no fallback. A server's certificate is self-signed and is reached by address, so the
 * pin is the whole check.
 */
public object PinnedClient {
    private const val CONNECT_TIMEOUT_S = 5L
    private const val READ_TIMEOUT_S = 30L

    /** [fingerprint] is the SHA-256 of the server's certificate in hex. Anything else is a pin nothing matches. */
    public fun create(fingerprint: String): OkHttpClient {
        val trust = PinTrustManager(pinOf(fingerprint))
        return builder(trust)
            .hostnameVerifier { _, session -> trust.isPinned(session.peerCertificates.firstOrNull()) }
            .build()
    }

    /** The SHA-256 of [certificate] in lowercase hex, as a fingerprint is written. */
    public fun fingerprintOf(certificate: Certificate): String = sha256(certificate.encoded).toHex()

    /** What every client of a server shares, whatever it trusts. */
    internal fun builder(trust: X509TrustManager): OkHttpClient.Builder {
        val context = SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), null) }
        return OkHttpClient.Builder()
            .sslSocketFactory(context.socketFactory, trust)
            .connectionSpecs(listOf(ConnectionSpec.MODERN_TLS))
            .connectTimeout(CONNECT_TIMEOUT_S, TimeUnit.SECONDS)
            .readTimeout(READ_TIMEOUT_S, TimeUnit.SECONDS)
            .followRedirects(false)
            .followSslRedirects(false)
            // A request the server may have acted on is never sent twice. Api moves on to the next address itself.
            .retryOnConnectionFailure(false)
            .proxy(Proxy.NO_PROXY)
    }

    private fun pinOf(fingerprint: String): ByteArray? =
        if (ServerEndpoint.isFingerprint(fingerprint)) fingerprint.chunked(2).map { it.toInt(HEX).toByte() }.toByteArray() else null
}

/** A handshake met a certificate other than the pinned one. */
internal class PinMismatchException : CertificateException("The certificate isn't the pinned one.")

// Lint warns about any custom trust manager. This one is the pin: it refuses every certificate but one.
@SuppressLint("CustomX509TrustManager")
private class PinTrustManager(private val pin: ByteArray?) : X509TrustManager {
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        throw CertificateException("This client checks no client certificates.")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        if (!isPinned(chain?.firstOrNull())) throw PinMismatchException()
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

    fun isPinned(certificate: Certificate?): Boolean =
        pin != null && certificate != null && MessageDigest.isEqual(sha256(certificate.encoded), pin)
}

internal fun sha256(bytes: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").digest(bytes)

internal fun ByteArray.toHex(): String = buildString(size * 2) {
    for (byte in this@toHex) {
        val value = byte.toInt() and BYTE_MASK
        append(HEX_DIGITS[value ushr NIBBLE_BITS])
        append(HEX_DIGITS[value and NIBBLE_MASK])
    }
}

private const val HEX = 16
private const val HEX_DIGITS = "0123456789abcdef"
private const val BYTE_MASK = 0xff
private const val NIBBLE_MASK = 0x0f
private const val NIBBLE_BITS = 4
