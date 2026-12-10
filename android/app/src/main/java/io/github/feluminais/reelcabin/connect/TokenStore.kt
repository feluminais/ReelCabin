package io.github.feluminais.reelcabin.connect

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import io.github.feluminais.reelcabin.core.Log
import java.io.File
import java.io.IOException
import java.security.GeneralSecurityException
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Where the device's token lives between runs. */
public interface TokenStore {
    /** @return null when none is saved, or the saved one can no longer be read. */
    public fun read(): String?

    /**
     * Saves [token], or removes the saved one when null.
     *
     * @throws IOException it couldn't be saved.
     */
    public fun write(token: String?)
}

/**
 * The token, encrypted with AES-GCM under a key the Android Keystore holds and never hands out. [file] is in
 * app-private storage and holds the IV and the ciphertext, which are no use without the key. The token is read from
 * disk once and then kept in memory.
 *
 * @param key the Keystore key. A test passes a key of the same kind, as the Keystore isn't on the JVM.
 */
public class KeystoreTokenStore(private val file: File, private val key: () -> SecretKey = ::keystoreKey) : TokenStore {
    private val gate = Any()
    private var loaded = false
    private var token: String? = null

    override fun read(): String? = synchronized(gate) {
        if (!loaded) {
            token = load()
            loaded = true
        }
        token
    }

    override fun write(token: String?) {
        synchronized(gate) {
            if (token == null) {
                if (file.exists() && !file.delete()) throw IOException("The token file couldn't be deleted.")
            } else {
                file.writeAtomically(encrypt(token))
            }
            this.token = token
            loaded = true
        }
    }

    private fun encrypt(token: String): ByteArray = try {
        val cipher = Cipher.getInstance(TRANSFORMATION).apply { init(Cipher.ENCRYPT_MODE, key()) }
        val iv = cipher.iv
        byteArrayOf(iv.size.toByte()) + iv + cipher.doFinal(token.encodeToByteArray())
    } catch (e: GeneralSecurityException) {
        throw IOException("The token couldn't be encrypted.", e)
    }

    private fun load(): String? {
        if (!file.exists()) return null
        val bytes = file.readBytes()
        val ivSize = bytes.firstOrNull()?.toInt() ?: return null
        if (ivSize <= 0 || bytes.size <= 1 + ivSize) return null

        return try {
            val spec = GCMParameterSpec(TAG_BITS, bytes, 1, ivSize)
            val cipher = Cipher.getInstance(TRANSFORMATION).apply { init(Cipher.DECRYPT_MODE, key(), spec) }
            cipher.doFinal(bytes, 1 + ivSize, bytes.size - 1 - ivSize).decodeToString()
        } catch (e: GeneralSecurityException) {
            // A key that was reset, or a damaged file: the device signs in again.
            Log.w(TAG, "The saved token can't be read: ${e.javaClass.simpleName}")
            null
        }
    }

    private companion object {
        const val TAG = "Token"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val TAG_BITS = 128
    }
}

private const val KEYSTORE = "AndroidKeyStore"
private const val KEY_ALIAS = "reelcabin-token"
private const val KEY_BITS = 256

/** The Keystore's key for the token, made the first time it is asked for. */
private fun keystoreKey(): SecretKey {
    val store = KeyStore.getInstance(KEYSTORE).apply { load(null) }
    (store.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }

    val spec = KeyGenParameterSpec.Builder(KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
        .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
        .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
        .setKeySize(KEY_BITS)
        .build()
    return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE).apply { init(spec) }.generateKey()
}
