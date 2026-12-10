package io.github.feluminais.reelcabin.ui.party

import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.ProcessLifecycleOwner
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.party.PartyBarEvent
import io.github.feluminais.reelcabin.party.PartyBarViewModel
import io.github.feluminais.reelcabin.party.PartyOpen
import io.github.feluminais.reelcabin.party.PartyProblem
import io.github.feluminais.reelcabin.party.PartySession

/** Says why a session couldn't be started or joined. */
@Composable
internal fun PartyEvents(party: PartyBarViewModel, snackbars: SnackbarHostState) {
    val problems = mapOf(
        PartyProblem.Unreachable to stringResource(R.string.player_unreachable),
        PartyProblem.Gone to stringResource(R.string.party_gone),
        PartyProblem.NotShared to stringResource(R.string.player_not_shared),
        PartyProblem.Failed to stringResource(R.string.party_failed),
        PartyProblem.Blocked to stringResource(R.string.party_blocked),
    )
    LaunchedEffect(party) {
        party.events.collect { event ->
            when (event) {
                is PartyBarEvent.NotEntered -> snackbars.showSnackbar(problems.getValue(event.problem))
                PartyBarEvent.Blocked -> snackbars.showSnackbar(problems.getValue(PartyProblem.Blocked))
            }
        }
    }
}

/** Hands [onOpen] each file the room asks to open in the built-in player. */
@Composable
internal fun PartyOpens(party: PartySession, onOpen: (PartyOpen) -> Unit) {
    val open by rememberUpdatedState(onOpen)
    LaunchedEffect(party) { party.opens.collect { open(it) } }
}

/** The app out of sight for long leaves the session. Back in time, it stays. */
@Composable
internal fun PartyInBackground(party: PartySession) {
    DisposableEffect(party) {
        val app = ProcessLifecycleOwner.get().lifecycle
        val observer = LifecycleEventObserver { _, event ->
            when (event) {
                Lifecycle.Event.ON_STOP -> party.onBackground()
                Lifecycle.Event.ON_START -> party.onForeground()
                else -> Unit
            }
        }
        app.addObserver(observer)
        onDispose { app.removeObserver(observer) }
    }
}
