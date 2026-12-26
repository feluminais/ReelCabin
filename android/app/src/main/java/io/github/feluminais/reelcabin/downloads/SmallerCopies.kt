package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.QualityNames
import io.github.feluminais.reelcabin.net.SmallerCopyProgress
import io.github.feluminais.reelcabin.net.SmallerCopyReply
import io.github.feluminais.reelcabin.net.SmallerCopyRequest
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.delay
import kotlin.time.Duration.Companion.seconds

/**
 * The copies at a lower quality that the PC makes for this phone. A copy is whole before its first byte can be
 * downloaded. The PC keeps one for each phone, and forgets it after half an hour without a question about it.
 */
internal class SmallerCopies(private val api: Api) {
    /**
     * Asks for the copy of [fileId] at [quality], and waits until the PC has made it or can't. The PC answers with the one
     * it already has, so a download that broke off goes on. [onState] gets every answer, and null while the PC makes
     * another phone's copy first.
     */
    suspend fun ready(fileId: Int, quality: String, onState: suspend (SmallerCopyReply?) -> Unit): Outcome<SmallerCopyReply> {
        var answer = begin(fileId, quality, onState)
        while (true) {
            val copy = (answer as? Outcome.Ok)?.value ?: return answer
            // The name becomes part of a route.
            if (!QualityNames.isSession(copy.copy)) return Outcome.Err(AppError.Api(ApiErrorCode.Unknown))
            onState(copy)
            if (copy.state != SmallerCopyProgress.Working) return answer
            delay(ASK_EVERY)
            answer = apiCall { api.get("smaller/${copy.copy}") }
        }
    }

    /** The PC needn't keep or finish the copy. One it isn't told about goes by itself. */
    suspend fun drop(copy: String) {
        apiCall { api.send<Unit>("DELETE", "smaller/$copy") }
    }

    private suspend fun begin(fileId: Int, quality: String, onState: suspend (SmallerCopyReply?) -> Unit): Outcome<SmallerCopyReply> {
        var tries = 0
        while (true) {
            val answer = apiCall { api.send<SmallerCopyReply>("POST", "files/$fileId/smaller", SmallerCopyRequest(quality)) }
            val busy = ((answer as? Outcome.Err)?.error as? AppError.Api)?.code == ApiErrorCode.QualityBusy
            if (!busy || ++tries >= BUSY_TRIES) return answer
            onState(null)
            delay(ASK_AGAIN)
        }
    }

    private companion object {
        val ASK_EVERY = 3.seconds
        val ASK_AGAIN = 15.seconds

        /** Ten minutes. Then the queue rests, and Android runs it again later. */
        const val BUSY_TRIES = 40
    }
}
