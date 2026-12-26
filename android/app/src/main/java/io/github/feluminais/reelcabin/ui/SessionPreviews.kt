package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.connect.ConnectMessage
import io.github.feluminais.reelcabin.connect.ConnectStep
import io.github.feluminais.reelcabin.connect.Form
import io.github.feluminais.reelcabin.connect.FoundServer
import io.github.feluminais.reelcabin.connect.Nearby
import io.github.feluminais.reelcabin.connect.Notice
import io.github.feluminais.reelcabin.library.SettingsState
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.party.PartyBar
import io.github.feluminais.reelcabin.party.PartyBarActions
import io.github.feluminais.reelcabin.party.PartyChatActions
import io.github.feluminais.reelcabin.party.PartyChatLine
import io.github.feluminais.reelcabin.party.PartyChatView
import io.github.feluminais.reelcabin.party.PartyLine
import io.github.feluminais.reelcabin.party.PartyPerson
import io.github.feluminais.reelcabin.party.SayOutcome
import io.github.feluminais.reelcabin.player.Chapter
import io.github.feluminais.reelcabin.player.PlaybackActions
import io.github.feluminais.reelcabin.player.PlayerProblem
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.player.VideoFit
import io.github.feluminais.reelcabin.ui.party.PartyBarView
import io.github.feluminais.reelcabin.ui.player.LocalNow
import io.github.feluminais.reelcabin.ui.player.PartyChatOverlay
import io.github.feluminais.reelcabin.ui.player.PartyOverlay
import io.github.feluminais.reelcabin.ui.player.PartySheetContent
import io.github.feluminais.reelcabin.ui.theme.PlayerTheme
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import java.time.LocalDateTime
import java.time.ZoneId

// Connect, Settings, the player's controls and the watch-together bar in the states DesignPreviews.kt leaves out.
// Previews double as the screenshot tests' cases.

@Composable
private fun Connect(state: ConnectUiState) {
    ReelCabinTheme { ConnectContent(state, ConnectCallbacks()) }
}

private fun connectState(
    step: ConnectStep,
    nearby: Nearby = Nearby.NothingFound,
    form: Form = Form(),
    notice: Notice? = null,
    serverName: String? = null,
) = ConnectUiState(step, nearby, form, busy = false, notice = notice, serverName = serverName, handoff = null)

private val livingRoom = FoundServer("192.168.1.20:47880", "fp", "Living room PC", 1)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun ConnectLoadingPreview() {
    Connect(connectState(ConnectStep.Loading))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun ConnectErrorPreview() {
    Connect(connectState(ConnectStep.Code, notice = Notice(ConnectMessage.WrongCode), serverName = "Living room PC"))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun ConnectLongTitlePreview() {
    Connect(connectState(ConnectStep.Code, form = Form(code = "481516"), serverName = PREVIEW_LONG_NAME))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun ConnectLargeTextPreview() {
    Connect(connectState(ConnectStep.Start, nearby = Nearby.Found(listOf(livingRoom))))
}

@Composable
private fun Settings(state: SettingsState) {
    ReelCabinTheme {
        SettingsScreen(
            state = state,
            snackbars = remember { SnackbarHostState() },
            onPlayerChange = {},
            onAnotherPlayerPick = {},
            onPickerDismiss = {},
            onSignOut = {},
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SettingsLongTitlePreview() {
    Settings(
        SettingsState(serverName = PREVIEW_LONG_NAME, address = "192.168.1.20:47880", accountName = PREVIEW_LONG_NAME),
    )
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun SettingsLargeTextPreview() {
    Settings(SettingsState(serverName = "Living room PC", address = "192.168.1.20:47880", accountName = "Anna"))
}

/** The whole page, tall enough to show the playback settings. */
@Preview(showBackground = true, widthDp = 390, heightDp = 1900)
@Composable
internal fun SettingsPlaybackPreview() {
    Settings(SettingsState(serverName = "Living room PC", address = "192.168.1.20:47880", accountName = "Anna"))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 2200, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun SettingsPlaybackLargeTextPreview() {
    Settings(SettingsState(serverName = "Living room PC", address = "192.168.1.20:47880", accountName = "Anna"))
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun CreditsPreview() {
    ReelCabinTheme { Surface { Credits() } }
}

// The controls stay up while the player is paused, so each preview shows them.
private val paused = PlayerState(
    playing = false,
    positionS = 1_390.0,
    durationS = 3_480.0,
    chapters = listOf(Chapter("Cold open", 0.0), Chapter("The Detail", 1_200.0), Chapter("Credits", 3_400.0)),
)

private object NoPlayback : PlaybackActions {
    override fun onPlayPause() = Unit

    override fun onSeek(positionS: Double) = Unit

    override fun onSkip(deltaS: Double) = Unit

    override fun onAudioPicked(id: Int) = Unit

    override fun onSubtitlePicked(id: Int?) = Unit

    override fun onSpeedPicked(speed: Double) = Unit

    override fun onFitPicked(fit: VideoFit) = Unit
}

/** The same time of day wherever and whenever the preview is drawn. */
@Composable
private fun AtTen(content: @Composable () -> Unit) {
    val ten = LocalDateTime.of(2026, 12, 26, 22, 0).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
    CompositionLocalProvider(LocalNow provides { ten }) { ReelCabinTheme(content = content) }
}

@Composable
internal fun Player(state: PlayerScreenState, playback: PlayerState = paused) {
    AtTen {
        PlayerScreen(
            state,
            playback,
            output = null,
            actions = NoPlayback,
            onPlayNext = {},
            onOpenElsewhere = {},
            onBack = {},
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PlayerLoadingPreview() {
    Player(PlayerScreenState(title = "The Wire", episode = "S01E02"), PlayerState())
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PlayerErrorPreview() {
    Player(PlayerScreenState(title = "The Wire", loading = false, problem = PlayerProblem.Unreachable))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PlayerFullPreview() {
    Player(PlayerScreenState(title = "The Wire", episode = "S01E02", loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PlayerLongTitlePreview() {
    Player(PlayerScreenState(title = PREVIEW_LONG_NAME, episode = "S01E02", loading = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun PlayerLargeTextPreview() {
    Player(PlayerScreenState(title = "The Wire", episode = "S01E02", loading = false))
}

private object NoPartyActions : PartyBarActions {
    override fun onStart() = Unit

    override fun onContinue() = Unit

    override fun onNextEpisode() = Unit

    override fun onToggleControl() = Unit

    override fun onLeave() = Unit
}

private fun partyBar(title: String = "The Wire", line: PartyLine? = null, inStep: Boolean = true) = PartyBar(
    title = title,
    people = listOf(
        PartyPerson("Phone", MemberState.Ready, isHost = true),
        PartyPerson("Anna", MemberState.Playing),
        PartyPerson("Sam", MemberState.Buffering),
    ),
    line = line,
    control = PartyControl.Anyone,
    canChangeControl = true,
    showStart = true,
    showContinue = false,
    showNextEpisode = false,
    inStep = inStep,
)

@Composable
private fun Party(bar: PartyBar) {
    ReelCabinTheme { PartyBarView(bar, NoPartyActions) }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 200)
@Composable
internal fun PartyBarFullPreview() {
    Party(partyBar())
}

@Preview(showBackground = true, widthDp = 390, heightDp = 200)
@Composable
internal fun PartyBarErrorPreview() {
    Party(partyBar(line = PartyLine.OutOfSync, inStep = false))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 200)
@Composable
internal fun PartyBarLongTitlePreview() {
    Party(partyBar(title = PREVIEW_LONG_NAME, line = PartyLine.WaitingFor("Sam")))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 200, fontScale = 1.3f)
@Composable
internal fun PartyBarLargeTextPreview() {
    Party(partyBar(line = PartyLine.WaitingFor("Sam")))
}

private object NoChatActions : PartyChatActions {
    override fun onChatShown(shown: Boolean) = Unit

    override fun onDraftChange(text: String) = Unit

    override fun onSend() = Unit
}

private val chatLines = listOf(
    PartyChatLine(1, null, "Anna opened the room"),
    PartyChatLine(2, null, "Phone joined", mine = true),
    PartyChatLine(3, "Anna", "Ready when you are"),
    PartyChatLine(4, "Phone", "Two minutes, making tea", mine = true),
    PartyChatLine(5, null, "Anna started playback"),
    PartyChatLine(6, "Sam", "Is that the same bridge as in the first episode? It looks a lot like it from this side"),
    PartyChatLine(7, "Sam", "The lamps are different", showsName = false),
    PartyChatLine(8, null, "Anna went to 42:10"),
)

private fun chatView(bubbles: Int = 0, unread: Int = 0, draft: String = "", problem: SayOutcome? = null) =
    PartyChatView(chatLines, unread, chatLines.filter { !it.isEvent && !it.mine }.takeLast(bubbles), draft, problem)

private fun room(chat: PartyChatView) =
    PartyOverlay(partyBar().copy(showStart = false, playing = true), NoPartyActions, PartyChatOverlay(chat, NoChatActions))

@Composable
private fun PlayerInRoom(chat: PartyChatView, playback: PlayerState = paused) {
    AtTen {
        PlayerScreen(
            PlayerScreenState(title = "The Wire", episode = "S01E02", loading = false, inRoom = true),
            playback,
            output = null,
            actions = NoPlayback,
            onPlayNext = {},
            onOpenElsewhere = null,
            onBack = {},
            party = room(chat),
        )
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PlayerChatBubblesPreview() {
    PlayerInRoom(chatView(bubbles = 3, unread = 3))
}

@Preview(showBackground = true, widthDp = 640, heightDp = 360, fontScale = 1.3f)
@Composable
internal fun PlayerChatBubblesLandscapePreview() {
    PlayerInRoom(chatView(bubbles = 3, unread = 3))
}

@Composable
private fun RoomSheet(chat: PartyChatView, chatShown: Boolean = true) {
    ReelCabinTheme {
        PlayerTheme {
            Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
                PartySheetContent(room(chat), connection = { null }, chatShown, onChatShownChange = {}, onDismiss = {})
            }
        }
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 480)
@Composable
internal fun RoomChatPreview() {
    RoomSheet(chatView())
}

@Preview(showBackground = true, widthDp = 390, heightDp = 480, fontScale = 1.3f)
@Composable
internal fun RoomChatErrorPreview() {
    RoomSheet(chatView(draft = "Wait for me", problem = SayOutcome.Unreachable))
}

// What the keyboard leaves of a phone on its side.
@Preview(showBackground = true, widthDp = 640, heightDp = 150)
@Composable
internal fun RoomChatLandscapeTypingPreview() {
    RoomSheet(chatView(draft = "Wait for me"))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 480)
@Composable
internal fun RoomPeoplePreview() {
    RoomSheet(chatView(unread = 2), chatShown = false)
}
