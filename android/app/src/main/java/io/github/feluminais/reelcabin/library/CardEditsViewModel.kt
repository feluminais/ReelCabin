package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.launch

public sealed interface CardEvent {
    /** The server didn't take the change. The cards stay as they were. */
    public data object NotSaved : CardEvent

    /** The title left Recently added, which the event's message can undo. */
    public data class RemovedFromRecent(val titleId: Int, val name: String) : CardEvent

    /** The title left Continue watching, which the event's message can undo. */
    public data class RemovedFromContinue(val titleId: Int, val name: String) : CardEvent
}

/** The edits a long press on a title's card offers. Every open page reads its lists again after one. */
public class CardEditsViewModel(private val library: LibraryRepository) : ViewModel() {
    private val _events = MutableSharedFlow<CardEvent>(extraBufferCapacity = 4)
    public val events: SharedFlow<CardEvent> = _events.asSharedFlow()

    public fun onResetProgress(titleId: Int) {
        edit(null) { library.resetProgress(titleId) }
    }

    public fun onRemoveFromRecent(titleId: Int, name: String) {
        edit(CardEvent.RemovedFromRecent(titleId, name)) { library.setRecentDismissed(titleId, dismissed = true) }
    }

    public fun onRestoreRecent(titleId: Int) {
        edit(null) { library.setRecentDismissed(titleId, dismissed = false) }
    }

    public fun onRemoveFromContinue(titleId: Int, name: String) {
        edit(CardEvent.RemovedFromContinue(titleId, name)) { library.setContinueDismissed(titleId, dismissed = true) }
    }

    public fun onRestoreContinue(titleId: Int) {
        edit(null) { library.setContinueDismissed(titleId, dismissed = false) }
    }

    private fun edit(done: CardEvent?, change: suspend () -> Outcome<Unit>) {
        viewModelScope.launch {
            val event = if (change() is Outcome.Ok) done else CardEvent.NotSaved
            if (event != null) _events.emit(event)
        }
    }

    public companion object {
        public fun factory(library: LibraryRepository): ViewModelProvider.Factory = viewModelFactory {
            initializer { CardEditsViewModel(library) }
        }
    }
}
