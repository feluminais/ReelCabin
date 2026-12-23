package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.player.PlaybackTracks
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

public sealed interface MediaInfoState {
    public data object Loading : MediaInfoState

    public data object Failed : MediaInfoState

    /** The server is older than Media info. */
    public data object ServerBehind : MediaInfoState

    public data class Ready(val info: MediaInfoReply) : MediaInfoState
}

/**
 * The audio and subtitles of a title: [picked] for it, over the phone's own [defaults]. [choices] is null while the
 * file is read. [notSaved]: the last pick couldn't be kept.
 */
public data class TitleTracksState(
    val picked: PlaybackTracks = PlaybackTracks(),
    val defaults: PlaybackTracks = PlaybackTracks(),
    val choices: TrackChoices? = null,
    val notSaved: Boolean = false,
)

/** What a title's page tells and sets about one of its files. Each state is null while its sheet is closed. */
public class TitleFileViewModel(
    private val library: LibraryRepository,
    private val tracks: TitleTracks,
    private val preferences: Preferences,
    private val titleId: Int,
) : ViewModel() {
    private val _info = MutableStateFlow<MediaInfoState?>(null)
    public val info: StateFlow<MediaInfoState?> = _info.asStateFlow()

    private val _picking = MutableStateFlow<TitleTracksState?>(null)
    public val picking: StateFlow<TitleTracksState?> = _picking.asStateFlow()

    /** Something was picked for this title. */
    public val edited: StateFlow<Boolean> =
        tracks.all.map { titleId in it }.stateIn(viewModelScope, SharingStarted.Eagerly, titleId in tracks.all.value)

    private var infoFile = 0
    private var reading: Job? = null

    init {
        viewModelScope.launch { tracks.load() }
    }

    public fun onInfoOpened(fileId: Int) {
        infoFile = fileId
        onInfoRetry()
    }

    public fun onInfoRetry() {
        reading?.cancel()
        _info.value = MediaInfoState.Loading
        reading = viewModelScope.launch {
            _info.value = when (val outcome = library.mediaInfo(infoFile)) {
                is Outcome.Err -> MediaInfoState.Failed
                is Outcome.Ok -> outcome.value?.let(MediaInfoState::Ready) ?: MediaInfoState.ServerBehind
            }
        }
    }

    public fun onInfoClosed() {
        reading?.cancel()
        _info.value = null
    }

    public fun onTracksOpened(fileId: Int) {
        reading?.cancel()
        _picking.value = TitleTracksState()
        reading = viewModelScope.launch {
            coroutineScope {
                val info = async { (library.mediaInfo(fileId) as? Outcome.Ok)?.value }
                val defaults = (preferences.tracks() as? Outcome.Ok)?.value ?: PlaybackTracks()
                val picked = tracks.load()[titleId] ?: PlaybackTracks()
                _picking.value = TitleTracksState(picked, defaults, TrackChoices.of(info.await(), defaults))
            }
        }
    }

    public fun onTracksClosed() {
        reading?.cancel()
        _picking.value = null
    }

    /** Null follows Settings. */
    public fun onAudioPicked(code: String?) {
        pick { it.copy(audioLanguage = code) }
    }

    /** Null follows Settings. */
    public fun onSubtitlesPicked(code: String?) {
        pick { it.copy(subtitles = code) }
    }

    public fun onTracksReset() {
        pick { PlaybackTracks() }
    }

    private fun pick(change: (PlaybackTracks) -> PlaybackTracks) {
        val before = _picking.value ?: return
        val next = change(before.picked)
        _picking.value = before.copy(picked = next, notSaved = false)
        viewModelScope.launch {
            if (tracks.set(titleId, next) is Outcome.Err) _picking.update { it?.copy(picked = before.picked, notSaved = true) }
        }
    }

    public companion object {
        public fun factory(
            library: LibraryRepository,
            tracks: TitleTracks,
            preferences: Preferences,
            titleId: Int,
        ): ViewModelProvider.Factory = viewModelFactory { initializer { TitleFileViewModel(library, tracks, preferences, titleId) } }
    }
}
