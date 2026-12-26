package io.github.feluminais.reelcabin.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.net.ConnectionSpeed
import io.github.feluminais.reelcabin.net.QualityOffer
import io.github.feluminais.reelcabin.net.QualityOption
import io.github.feluminais.reelcabin.player.ConnectionStats
import io.github.feluminais.reelcabin.player.EpisodeChoice
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.QualityActions
import io.github.feluminais.reelcabin.player.QualityMenu
import io.github.feluminais.reelcabin.player.QualityPick
import io.github.feluminais.reelcabin.player.QualityProblem
import io.github.feluminais.reelcabin.ui.player.QualitySheetContent
import io.github.feluminais.reelcabin.ui.theme.PlayerTheme
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

private val auto = QualityMenu(
    offer = QualityOffer(
        sourceHeight = 2160,
        sourceBitsPerSecond = 18_400_000,
        choices = listOf(
            QualityOption("1080p", 1080, 8_000_000),
            QualityOption("720p", 720, 4_000_000),
            QualityOption("480p", 480, 1_500_000),
        ),
    ),
    picked = QualityPick.AUTO,
    playing = "720p",
    recommended = "720p",
)

@Composable
private fun QualitySheetOf(menu: QualityMenu) {
    ReelCabinTheme {
        PlayerTheme {
            Surface(color = MaterialTheme.colorScheme.surfaceContainer) {
                QualitySheetContent(menu, connection = { ConnectionStats(1_012_500, 34.0) }, actions = object : QualityActions {})
            }
        }
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 420)
@Composable
internal fun QualitySheetPreview() {
    QualitySheetOf(auto)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 420)
@Composable
internal fun QualitySheetTestingPreview() {
    QualitySheetOf(auto.copy(picked = QualityPick.ORIGINAL, playing = QualityPick.ORIGINAL, recommended = null, testing = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 520, fontScale = 1.3f)
@Composable
internal fun QualitySheetErrorPreview() {
    QualitySheetOf(auto.copy(picked = "1080p", playing = "1080p", speed = ConnectionSpeed(7_000_000, 24), problem = QualityProblem.Busy))
}

@Preview(showBackground = true, widthDp = 640, heightDp = 300)
@Composable
internal fun QualitySheetLandscapePreview() {
    QualitySheetOf(auto)
}

private val episode = PlayerScreenState(
    title = "The Wire",
    episode = "S01E02",
    loading = false,
    nextFileId = 3,
    episodes = listOf(EpisodeChoice(1, "S01E01", "The Target", true), EpisodeChoice(2, "S01E02", "The Detail", false)),
    quality = auto.copy(playing = "1080p"),
)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PlayerQualityPreview() {
    Player(episode)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, fontScale = 1.3f)
@Composable
internal fun PlayerQualityLargeTextPreview() {
    Player(episode)
}

@Preview(showBackground = true, widthDp = 844, heightDp = 390)
@Composable
internal fun PlayerQualityLandscapePreview() {
    Player(episode)
}
