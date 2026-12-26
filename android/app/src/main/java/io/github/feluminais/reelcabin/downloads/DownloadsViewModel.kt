package io.github.feluminais.reelcabin.downloads

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.TitleDetailsView
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.getAndUpdate
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import java.io.File

/** One title's downloads, as the Downloads page lists them. [poster] is the saved image, when there is one. */
public data class DownloadedTitle(
    val titleId: Int,
    val name: String,
    val year: Int?,
    val endYear: Int?,
    val poster: File?,
    val files: List<Download>,
)

public data class DownloadsState(val titles: List<DownloadedTitle> = emptyList())

public sealed interface DownloadsEvent {
    /** Nothing was queued, and why. */
    public data class Refused(val problem: DownloadProblem) : DownloadsEvent

    /** Queued. The screen may ask for the notification that shows how it goes. */
    public data object AskNotifications : DownloadsEvent

    /** The phone couldn't delete a download. */
    public data object NotRemoved : DownloadsEvent
}

/**
 * The Downloads page and the download buttons on a title. It works with no connection: the list comes from the phone.
 *
 * @param notifications true while the phone hasn't been asked to show this app's notifications.
 * @param offersQuality whether to ask for the quality of a download. False downloads the files as they are.
 */
public class DownloadsViewModel(
    private val downloads: DownloadsRepository,
    private val source: DownloadSource,
    private val notifications: () -> Boolean,
    private val titleDetails: (Int) -> TitleDetailsView? = { downloads.savedTitle(it).details },
    detailsRevision: StateFlow<Int> = MutableStateFlow(0),
    private val io: CoroutineDispatcher = Dispatchers.IO,
    private val offersQuality: suspend () -> Boolean = { true },
) : ViewModel() {
    public val state: StateFlow<DownloadsState> = downloads.all
        .map { rows -> DownloadsState(titlesOf(rows)) }
        .flowOn(io)
        .stateIn(viewModelScope, SharingStarted.Eagerly, DownloadsState())

    /** Each file's download, by file id, for the title page. */
    public val byFile: StateFlow<Map<Int, Download>> = downloads.all
        .map { rows -> rows.associateBy(Download::fileId) }
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyMap())

    /** Each downloaded title's badge (partial or full), by title id, for Movies, Shows and Home. */
    public val badges: StateFlow<Map<Int, DownloadBadge>> = combine(downloads.all, detailsRevision) { rows, _ ->
        downloadBadgesByTitle(rows) { id -> titleDetails(id) ?: downloads.savedTitle(id).details }
    }
        .flowOn(io)
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyMap())

    private val _events = MutableSharedFlow<DownloadsEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<DownloadsEvent> = _events.asSharedFlow()

    private val question = MutableStateFlow<Question?>(null)

    /** The qualities to choose from before a download starts, or empty while none waits for that. */
    public val choices: StateFlow<List<DownloadChoice>> = question
        .map { it?.choices.orEmpty() }
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    /** A film, an episode or a season: [fileIds] are files of [titleId]. */
    public fun onDownload(titleId: Int, fileIds: List<Int>) {
        viewModelScope.launch {
            var isQueued = true
            val refused = downloads.enqueue(source, titleId, fileIds) { choices -> choose(choices).also { isQueued = it != null } }
            // Asked once the file is queued, so the answer can't hold the download back.
            val event = when {
                refused != null -> DownloadsEvent.Refused(refused)
                isQueued && notifications() -> DownloadsEvent.AskNotifications
                else -> null
            }
            event?.let(_events::tryEmit)
        }
    }

    /** One of [choices], or null to download nothing after all. */
    public fun onQualityPicked(choice: DownloadChoice?) {
        question.getAndUpdate { null }?.answer?.complete(choice)
    }

    private suspend fun choose(choices: List<DownloadChoice>): DownloadChoice? {
        if (!offersQuality()) return choices.first()
        val asked = Question(choices, CompletableDeferred())
        question.getAndUpdate { asked }?.answer?.complete(null)
        return asked.answer.await()
    }

    private class Question(val choices: List<DownloadChoice>, val answer: CompletableDeferred<DownloadChoice?>)

    public fun onRemove(fileId: Int) {
        viewModelScope.launch {
            if (downloads.remove(fileId) is Outcome.Err) _events.tryEmit(DownloadsEvent.NotRemoved)
        }
    }

    /** Stops a file that is downloading or waiting to. Its bytes stay for Download to go on from. */
    public fun onStop(fileId: Int) {
        viewModelScope.launch { downloads.stopDownload(fileId) }
    }

    public fun onRetry(fileId: Int) {
        viewModelScope.launch { downloads.retry(fileId) }
    }

    private fun titlesOf(rows: List<Download>): List<DownloadedTitle> = rows.groupBy(Download::titleId).map { (titleId, files) ->
        val saved = downloads.savedTitle(titleId)
        DownloadedTitle(
            titleId = titleId,
            name = saved.details?.name ?: files.first().title,
            year = saved.details?.year,
            endYear = saved.details?.endYear,
            poster = saved.poster,
            files = files,
        )
    }

    public companion object {
        public fun factory(
            downloads: DownloadsRepository,
            source: DownloadSource,
            notifications: () -> Boolean,
            titleDetails: (Int) -> TitleDetailsView? = { downloads.savedTitle(it).details },
            detailsRevision: StateFlow<Int> = MutableStateFlow(0),
            offersQuality: suspend () -> Boolean = { true },
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer {
                DownloadsViewModel(downloads, source, notifications, titleDetails, detailsRevision, offersQuality = offersQuality)
            }
        }
    }
}
