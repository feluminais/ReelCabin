package io.github.feluminais.reelcabin.connect

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

class TokenStoreTest {
    @get:Rule
    val folder = TemporaryFolder()

    // The Android Keystore isn't on the JVM. A key of the same kind stands in for it.
    private val key = aesKey()

    @Test
    fun Token_RoundTrips_AcrossInstances() {
        val file = folder.root.resolve("token")
        store(file).write(TOKEN)

        assertEquals(TOKEN, store(file).read())
    }

    @Test
    fun Token_IsNotInTheFileInClear() {
        val file = folder.root.resolve("token")
        store(file).write(TOKEN)

        val bytes = file.readBytes()
        assertFalse(TOKEN in bytes.decodeToString())
        assertFalse(TOKEN in bytes.toString(Charsets.ISO_8859_1))
    }

    @Test
    fun Null_RemovesTheToken() {
        val file = folder.root.resolve("token")
        val store = store(file)
        store.write(TOKEN)

        store.write(null)

        assertNull(store.read())
        assertNull(store(file).read())
        assertFalse(file.exists())
    }

    @Test
    fun FileUnderAnotherKey_OrDamaged_ReadsAsNull() {
        val file = folder.root.resolve("token")
        store(file).write(TOKEN)

        assertNull(KeystoreTokenStore(file) { aesKey() }.read())

        val bytes = file.readBytes()
        bytes[bytes.size - 1] = (bytes[bytes.size - 1] + 1).toByte()
        file.writeBytes(bytes)
        assertNull(store(file).read())

        file.writeBytes(ByteArray(3))
        assertNull(store(file).read())
    }

    @Test
    fun NothingSaved_ReadsAsNull() {
        assertNull(store(folder.root.resolve("token")).read())
        assertTrue(folder.root.listFiles().isNullOrEmpty())
    }

    private fun store(file: java.io.File) = KeystoreTokenStore(file) { key }

    private companion object {
        const val TOKEN = "device-token-7f3a9c"

        fun aesKey(): SecretKey = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
    }
}
