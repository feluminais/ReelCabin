package io.github.feluminais.reelcabin.library

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.downloads.Download
import io.github.feluminais.reelcabin.external.ExternalPlayer
import io.github.feluminais.reelcabin.external.InstalledPlayers
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.player.QualitySettings
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * [address] is the first the phone tries. Empty text until the saved connection has been read. [anotherPlayer]: the name
 * of the app that plays files for Another player, while it is installed. [picking]: the apps to choose that one from.
 * [hasDownloads]: signing out deletes downloads, so the screen asks first.
 */
public enum class RenameError { Empty, TooLong, Taken, Invalid }

public data class SettingsState(
    val theme: AppTheme = AppTheme.Default,
    val player: PlayerChoice = PlayerChoice.BuiltIn,
    val gestures: Gestures = Gestures(),
    val tracks: PlaybackTracks = PlaybackTracks(),
    val quality: QualitySettings = QualitySettings(),
    val anotherPlayer: String? = null,
    val picking: List<ExternalPlayer>? = null,
    val serverName: String = "",
    val address: String = "",
    val accountName: String = "",
    val pendingAccountName: String? = null,
    val renaming: Boolean = false,
    val renameError: RenameError? = null,
    val savingName: Boolean = false,
    val signingOut: Boolean = false,
    val hasDownloads: Boolean = false,
)

public class PlaybackSettingsActions(
    public val onSkipChange: (Int) -> Unit = {},
    public val onSwipesChange: (Boolean) -> Unit = {},
    public val onHorizontalSeekChange: (Boolean) -> Unit = {},
    public val onHoldSpeedChange: (Double) -> Unit = {},
    public val onChaptersChange: (Boolean) -> Unit = {},
    public val onVolumeBoostChange: (Boolean) -> Unit = {},
    public val onFloatOnHomeChange: (Boolean) -> Unit = {},
    public val onChatBubblesChange: (Boolean) -> Unit = {},
    public val onEndSkipsCreditsChange: (Boolean) -> Unit = {},
    public val onAudioLanguageChange: (String?) -> Unit = {},
    public val onSubtitlesChange: (String?) -> Unit = {},
    public val onQualityShownChange: (Boolean) -> Unit = {},
    public val onQualityAtHomeChange: (String) -> Unit = {},
    public val onQualityAwayChange: (String) -> Unit = {},
)

public sealed interface SettingsEvent {
    /** App-private storage refused. The phone is still signed in. */
    public data object SignOutFailed : SettingsEvent

    /** The player choice couldn't be saved. */
    public data object NotSaved : SettingsEvent

    /** A playback setting couldn't be saved. */
    public data object GestureNotSaved : SettingsEvent

    /** The theme choice couldn't be saved. */
    public data object ThemeNotSaved : SettingsEvent

    /** The account name was updated on the server. */
    public data object NameUpdated : SettingsEvent

    /** The account rename was saved on the phone and will sync once the server is back. */
    public data object NameQueued : SettingsEvent
}

/**
 * Settings: the player choice, the player's gestures, the server and account this phone is signed in to, and Sign out,
 * which deletes downloads.
 */
public class SettingsViewModel(
    private val account: Account,
    private val preferences: Preferences,
    private val signOut: SignOut,
    downloads: Flow<List<Download>>,
    private val players: InstalledPlayers,
    private val accountProfile: AccountProfile? = null,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) : ViewModel() {
    private val _state = MutableStateFlow(SettingsState())
    public val state: StateFlow<SettingsState> = _state.asStateFlow()

    /** The rename field's text, as snapshot state for the reason given at ConnectViewModel.form. */
    public var renameInput: String by mutableStateOf("")
        private set

    private val _events = MutableSharedFlow<SettingsEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<SettingsEvent> = _events.asSharedFlow()

    init {
        viewModelScope.launch { downloads.collect { rows -> _state.update { it.copy(hasDownloads = rows.isNotEmpty()) } } }
        accountProfile?.let { profile ->
            viewModelScope.launch {
                profile.state.collect { identity ->
                    _state.update {
                        it.copy(
                            serverName = identity.serverName,
                            address = identity.address,
                            accountName = identity.accountName,
                            pendingAccountName = identity.pendingAccountName,
                        )
                    }
                }
            }
        }
        viewModelScope.launch {
            val theme = (preferences.theme() as? Outcome.Ok)?.value ?: AppTheme.Default
            val player = (preferences.player() as? Outcome.Ok)?.value ?: PlayerChoice.BuiltIn
            val another = (preferences.anotherPlayer() as? Outcome.Ok)?.value
            val gestures = (preferences.gestures() as? Outcome.Ok)?.value ?: Gestures()
            val tracks = (preferences.tracks() as? Outcome.Ok)?.value ?: PlaybackTracks()
            val quality = (preferences.quality() as? Outcome.Ok)?.value ?: QualitySettings()
            val saved = if (accountProfile == null) (account.saved() as? Outcome.Ok)?.value else null
            val label = another?.let { name -> installed().firstOrNull { it.packageName == name }?.label }
            _state.update {
                it.copy(
                    theme = theme,
                    player = player,
                    gestures = gestures,
                    tracks = tracks,
                    quality = quality,
                    anotherPlayer = label,
                    serverName = saved?.endpoint?.serverName ?: it.serverName,
                    address = saved?.endpoint?.addresses?.firstOrNull() ?: it.address,
                    accountName = saved?.accountName ?: it.accountName,
                    pendingAccountName = saved?.pendingAccountName ?: it.pendingAccountName,
                )
            }
        }
    }

    public fun onThemeChosen(theme: AppTheme) {
        _state.update { it.copy(theme = theme) }
        viewModelScope.launch {
            if (preferences.setTheme(theme) is Outcome.Err) _events.tryEmit(SettingsEvent.ThemeNotSaved)
        }
    }

    /** Another player first asks which app. The choice changes once one is picked. */
    public fun onPlayerChosen(choice: PlayerChoice) {
        if (choice == PlayerChoice.AnotherPlayer) {
            viewModelScope.launch {
                val found = installed()
                _state.update { it.copy(picking = found) }
            }
            return
        }
        _state.update { it.copy(player = choice) }
        viewModelScope.launch {
            if (preferences.setPlayer(choice) is Outcome.Err) _events.tryEmit(SettingsEvent.NotSaved)
        }
    }

    public fun onAnotherPlayerPicked(player: ExternalPlayer) {
        _state.update { it.copy(player = PlayerChoice.AnotherPlayer, anotherPlayer = player.label, picking = null) }
        viewModelScope.launch {
            if (preferences.setAnotherPlayer(player.packageName) is Outcome.Err) _events.tryEmit(SettingsEvent.NotSaved)
        }
    }

    public fun onSkipChosen(seconds: Int) {
        _state.update { it.copy(gestures = it.gestures.copy(skipSeconds = seconds)) }
        viewModelScope.launch {
            if (preferences.setSkipSeconds(seconds) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onSwipesChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(swipes = on)) }
        viewModelScope.launch {
            if (preferences.setSwipes(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onHorizontalSeekChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(horizontalSeek = on)) }
        viewModelScope.launch {
            if (preferences.setHorizontalSeek(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onHoldSpeedChosen(speed: Double) {
        _state.update { it.copy(gestures = it.gestures.copy(holdSpeed = speed)) }
        viewModelScope.launch {
            if (preferences.setHoldSpeed(speed) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onChaptersChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(chapters = on)) }
        viewModelScope.launch {
            if (preferences.setChapters(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onVolumeBoostChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(volumeBoost = on)) }
        viewModelScope.launch {
            if (preferences.setVolumeBoost(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onFloatOnHomeChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(floatOnHome = on)) }
        viewModelScope.launch {
            if (preferences.setFloatOnHome(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onChatBubblesChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(chatBubbles = on)) }
        viewModelScope.launch {
            if (preferences.setChatBubbles(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onEndSkipsCreditsChanged(on: Boolean) {
        _state.update { it.copy(gestures = it.gestures.copy(endSkipsCredits = on)) }
        viewModelScope.launch {
            if (preferences.setEndSkipsCredits(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onAudioLanguageChosen(language: String?) {
        viewModelScope.launch {
            if (preferences.setAudioLanguage(language) is Outcome.Ok) {
                _state.update { it.copy(tracks = it.tracks.copy(audioLanguage = language)) }
            } else {
                _events.tryEmit(SettingsEvent.GestureNotSaved)
            }
        }
    }

    public fun onSubtitlesChosen(choice: String?) {
        viewModelScope.launch {
            if (preferences.setSubtitles(choice) is Outcome.Ok) {
                _state.update { it.copy(tracks = it.tracks.copy(subtitles = choice)) }
            } else {
                _events.tryEmit(SettingsEvent.GestureNotSaved)
            }
        }
    }

    public fun onQualityShownChanged(on: Boolean) {
        _state.update { it.copy(quality = it.quality.copy(shown = on)) }
        viewModelScope.launch {
            if (preferences.setQualityShown(on) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onQualityAtHomeChosen(pick: String) {
        _state.update { it.copy(quality = it.quality.copy(atHome = pick)) }
        viewModelScope.launch {
            if (preferences.setQualityAtHome(pick) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onQualityAwayChosen(pick: String) {
        _state.update { it.copy(quality = it.quality.copy(away = pick)) }
        viewModelScope.launch {
            if (preferences.setQualityAway(pick) is Outcome.Err) _events.tryEmit(SettingsEvent.GestureNotSaved)
        }
    }

    public fun onPickerDismissed() {
        _state.update { it.copy(picking = null) }
    }

    public fun onRenameStart() {
        if (accountProfile == null || _state.value.signingOut) return
        val current = _state.value
        renameInput = current.pendingAccountName ?: current.accountName
        _state.update { it.copy(renaming = true, renameError = null) }
    }

    public fun onRenameChange(value: String) {
        renameInput = value.take(AccountProfile.MAX_NAME_LENGTH)
        _state.update { it.copy(renameError = null) }
    }

    public fun onRenameDismiss() {
        if (_state.value.savingName) return
        _state.update { it.copy(renaming = false, renameError = null) }
    }

    public fun onRenameSave() {
        val profile = accountProfile ?: return
        if (_state.value.savingName) return
        val trimmed = renameInput.trim()
        if (trimmed.isEmpty()) {
            _state.update { it.copy(renameError = RenameError.Empty) }
            return
        }
        if (trimmed.length > AccountProfile.MAX_NAME_LENGTH) {
            _state.update { it.copy(renameError = RenameError.TooLong) }
            return
        }

        _state.update { it.copy(savingName = true, renameError = null) }
        viewModelScope.launch {
            when (profile.rename(trimmed)) {
                RenameOutcome.Synced -> {
                    _state.update { it.copy(savingName = false, renaming = false, renameError = null) }
                    _events.tryEmit(SettingsEvent.NameUpdated)
                }
                RenameOutcome.Queued -> {
                    _state.update { it.copy(savingName = false, renaming = false, renameError = null) }
                    _events.tryEmit(SettingsEvent.NameQueued)
                }
                RenameOutcome.Taken -> _state.update { it.copy(savingName = false, renameError = RenameError.Taken) }
                RenameOutcome.Invalid -> _state.update { it.copy(savingName = false, renameError = RenameError.Invalid) }
            }
        }
    }

    public fun onSignOut() {
        if (_state.value.signingOut) return
        _state.update { it.copy(signingOut = true) }
        viewModelScope.launch {
            // Success ends the session, which the pages hear from SignOut.progress whether or not this screen is still up.
            val failed = signOut(deleteDownloads = true) is Outcome.Err
            _state.update { it.copy(signingOut = false) }
            if (failed) _events.tryEmit(SettingsEvent.SignOutFailed)
        }
    }

    // The package manager, off the main thread. With no answer the list is empty, and the picker says so.
    private suspend fun installed(): List<ExternalPlayer> =
        (ioCall { withContext(io) { players.installed() } } as? Outcome.Ok)?.value.orEmpty()

    public companion object {
        public fun factory(
            account: Account,
            preferences: Preferences,
            signOut: SignOut,
            downloads: Flow<List<Download>>,
            accountProfile: AccountProfile? = null,
            players: InstalledPlayers,
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer { SettingsViewModel(account, preferences, signOut, downloads, players, accountProfile) }
        }
    }
}
