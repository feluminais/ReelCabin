package io.github.feluminais.reelcabin.ui.player

import io.github.feluminais.reelcabin.party.PartyBar

/**
 * Secondary player actions and overlay callbacks wired from [PlayerScreen] into [PlayerControls].
 */
internal class PlayerMenu(
    val onTracks: () -> Unit,
    val onQuality: () -> Unit,
    val onEpisodes: () -> Unit,
    val onChapters: () -> Unit,
    val onSleepTimer: () -> Unit,
    val onOpenElsewhere: (() -> Unit)?,
    val onLock: () -> Unit,
    val onRotate: () -> Unit,
    val skipSeconds: Int,
    val chaptersEnabled: Boolean = true,
    val sleepRemainingMin: Int? = null,
    val onPictureInPicture: (() -> Unit)? = null,
    val endSkipsCredits: Boolean = true,
    val onEndSkipsCreditsChange: (Boolean) -> Unit = {},
)

/** Overlay lifecycle and navigation callbacks shared across [PlayerControls] sub-bars. */
internal class ControlsCallbacks(
    val onPlayNext: (Int) -> Unit,
    val onBack: () -> Unit,
    val onBottomCover: (Int) -> Unit,
    val onInteract: () -> Unit,
    val onHoldOpenChange: (Boolean) -> Unit,
    val onFitToast: (Int) -> Unit,
    val onTopCover: (Int) -> Unit = {},
    val party: PartyPill? = null,
)

/** What the watch-together chip shows and opens. */
internal class PartyPill(val bar: PartyBar, val unread: Int, val onClick: () -> Unit)

/** Callbacks from the video gesture surface to playback and the screen. */
internal class GestureCallbacks(
    val onTap: () -> Unit,
    val onPlayPause: () -> Unit,
    val onSkip: (Double) -> Unit,
    val onSeek: (Double) -> Unit,
    val onHoldSpeed: (Boolean) -> Unit,
    val onVolumeBoost: (Int) -> Unit,
)
