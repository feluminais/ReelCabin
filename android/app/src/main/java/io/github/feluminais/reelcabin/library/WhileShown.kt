package io.github.feluminais.reelcabin.library

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.transformLatest

/**
 * Each signal of this flow, once a screen shows [state]. A page under another one, or in an app out of sight, gets one
 * signal when it is shown again, however many came meanwhile. A page collects its state only while it is on screen.
 */
@OptIn(ExperimentalCoroutinesApi::class)
internal fun Flow<Unit>.whileShown(state: MutableStateFlow<*>): Flow<Unit> = transformLatest {
    state.subscriptionCount.first { it > 0 }
    emit(Unit)
}
