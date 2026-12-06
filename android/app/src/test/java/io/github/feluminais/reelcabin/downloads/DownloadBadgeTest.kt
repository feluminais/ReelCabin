package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.FileView
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import org.junit.Test
import kotlin.test.assertEquals

class DownloadBadgeTest {
    @Test
    fun Movie_WithAllPlayableFilesDone_IsFull() {
        val movie = TitleDetailsView(
            titleId = 1,
            kind = TitleKind.Movie,
            name = "Heat",
            offline = false,
            hidden = false,
            missing = false,
            seasons = emptyList(),
            files = listOf(fileView(10), fileView(11, missing = true)),
        )
        val badges = downloadBadgesByTitle(listOf(done(fileId = 10, titleId = 1))) { if (it == 1) movie else null }

        assertEquals(mapOf(1 to DownloadBadge.Full), badges)
    }

    @Test
    fun Show_WithAllPlayableEpisodesDone_IsFull_AndWithSome_IsPartial() {
        val show = TitleDetailsView(
            titleId = 2,
            kind = TitleKind.Show,
            name = "The Wire",
            offline = false,
            hidden = false,
            missing = false,
            seasons = listOf(
                SeasonView(
                    id = 2001,
                    number = 1,
                    name = "Season 1",
                    hidden = false,
                    episodes = listOf(
                        episode(1, 1, fileId = 21),
                        episode(1, 2, fileId = 22),
                        episode(1, 3, fileId = null),
                        episode(1, 4, fileId = 24, missing = true),
                    ),
                ),
            ),
            files = emptyList(),
        )
        val partial = downloadBadgesByTitle(
            listOf(done(fileId = 21, titleId = 2, episodeLabel = "S01E01")),
        ) { if (it == 2) show else null }
        val full = downloadBadgesByTitle(
            listOf(
                done(fileId = 21, titleId = 2, episodeLabel = "S01E01"),
                done(fileId = 22, titleId = 2, episodeLabel = "S01E02"),
            ),
        ) { if (it == 2) show else null }

        assertEquals(mapOf(2 to DownloadBadge.Partial), partial)
        assertEquals(mapOf(2 to DownloadBadge.Full), full)
    }

    @Test
    fun NonFinishedDownloads_ProduceNoBadge() {
        val queued = done(fileId = 10, titleId = 1).copy(state = DownloadState.Queued)
        val running = done(fileId = 11, titleId = 2).copy(state = DownloadState.Running)
        val locked = done(fileId = 12, titleId = 3).copy(state = DownloadState.Locked)

        assertEquals(emptyMap(), downloadBadgesByTitle(listOf(queued, running, locked)) { null })
    }

    @Test
    fun WithoutDetails_MovieIsFull_AndShowIsPartial() {
        val badges = downloadBadgesByTitle(
            listOf(
                done(fileId = 10, titleId = 1, episodeLabel = null),
                done(fileId = 20, titleId = 2, episodeLabel = "S01E01"),
            ),
        ) { null }

        assertEquals(mapOf(1 to DownloadBadge.Full, 2 to DownloadBadge.Partial), badges)
    }

    private fun done(fileId: Int, titleId: Int, episodeLabel: String? = null) = Download(
        fileId = fileId,
        titleId = titleId,
        title = "Title $titleId",
        episodeLabel = episodeLabel,
        sizeBytes = 1000,
        doneBytes = 1000,
        version = "v1",
        state = DownloadState.Done,
        reason = null,
        account = "Anna",
        fingerprint = "FP",
        fileName = "$fileId.mkv",
        localName = "$fileId.mkv",
    )

    private fun fileView(fileId: Int, missing: Boolean = false) = FileView(
        fileId = fileId,
        name = "$fileId.mkv",
        relPath = "$fileId.mkv",
        hidden = false,
        watched = false,
        positionS = 0.0,
        durationS = 3600.0,
        missing = missing,
    )

    private fun episode(season: Int, number: Int, fileId: Int?, missing: Boolean = false) = EpisodeRow(
        episodeId = season * 100 + number,
        season = season,
        number = number,
        name = "Episode $number",
        hidden = false,
        fileId = fileId,
        watched = false,
        positionS = 0.0,
        durationS = 3600.0,
        missing = missing,
    )
}
