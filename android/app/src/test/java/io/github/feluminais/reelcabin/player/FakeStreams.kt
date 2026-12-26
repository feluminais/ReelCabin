package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.net.ApiErrorCode
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow

// Shared by the player view model's tests and the player screen's.

internal class FakeStreams : StreamUrls, QualityUrls {
    private val _failures = MutableSharedFlow<Pair<String, ApiErrorCode>>(extraBufferCapacity = 8)
    override val failures: SharedFlow<Pair<String, ApiErrorCode>> = _failures
    val handedOut = mutableListOf<String>()
    val released = mutableListOf<String>()

    /** The playbacks at a lower quality that are open. */
    val folders = mutableListOf<String>()

    fun fail(url: String, code: ApiErrorCode) {
        _failures.tryEmit(url to code)
    }

    override fun urlFor(fileId: Int, fileName: String): String =
        "http://127.0.0.1:1/${handedOut.size}/$fileName".also { handedOut += it }

    override fun extraUrlFor(fileId: Int, n: Int, name: String): String =
        "http://127.0.0.1:1/${handedOut.size}/$name".also { handedOut += it }

    override fun qualityUrlFor(url: String, session: String): String? =
        "http://127.0.0.1:1/$session/".takeIf { url in handedOut }?.also { folders += it }

    override fun releaseQuality(folder: String): Job {
        folders -= folder
        released += folder
        return Job().apply { complete() }
    }

    override fun release(url: String) {
        released += url
    }
}
