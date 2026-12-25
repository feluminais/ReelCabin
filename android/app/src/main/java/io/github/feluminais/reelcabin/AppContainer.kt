package io.github.feluminais.reelcabin

import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.storage.StorageManager
import androidx.core.content.FileProvider
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ProcessLifecycleOwner
import androidx.lifecycle.ViewModelProvider
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.AndroidLocalNetwork
import io.github.feluminais.reelcabin.connect.ConnectViewModel
import io.github.feluminais.reelcabin.connect.ConnectionStore
import io.github.feluminais.reelcabin.connect.KeystoreTokenStore
import io.github.feluminais.reelcabin.connect.ServerJoiner
import io.github.feluminais.reelcabin.connect.UdpServerFinder
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.LogFile
import io.github.feluminais.reelcabin.downloads.DownloadDatabase
import io.github.feluminais.reelcabin.downloads.DownloadWork
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.NotificationAccess
import io.github.feluminais.reelcabin.library.AppTheme
import io.github.feluminais.reelcabin.library.LibrarySession
import io.github.feluminais.reelcabin.library.Preferences
import io.github.feluminais.reelcabin.library.Sessions
import io.github.feluminais.reelcabin.library.posterDiskCache
import io.github.feluminais.reelcabin.library.posterLoader
import io.github.feluminais.reelcabin.player.PlaybackService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import java.io.File
import java.io.IOException

/** Builds what the app is made of, once, and hands each screen what it needs. */
public class AppContainer(context: Context, private val logs: LogFile, private val about: String) {
    private val app = context.applicationContext

    // For work that outlives a screen, such as a network search several requests wait on.
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    private val finder = UdpServerFinder()

    public val account: Account = Account(
        ConnectionStore(File(app.filesDir, "connection.json")),
        KeystoreTokenStore(File(app.noBackupFilesDir, "token")),
    )

    private val preferences = Preferences(File(app.filesDir, "preferences.json"))

    /** Live active theme. Loaded once at app startup so Connect and Library both wear it immediately. */
    public val theme: StateFlow<AppTheme> = preferences.themeFlow

    init {
        scope.launch { preferences.theme() }
    }

    // In app-private storage, which no other app reads and no backup copies. Another player reads a file by a content URI.
    private val downloadsDir = File(app.filesDir, "downloads")

    /** Kept across sessions: a server's sign-out locks them. Signing out in Settings, or another account signing in, deletes them. */
    public val downloads: DownloadsRepository = DownloadsRepository(
        DownloadDatabase.open(app).downloads(),
        downloadsDir,
        freeBytes = ::freeBytes,
        start = { bytes -> DownloadWork.start(app, bytes) },
        scope = scope,
    )

    // What the phone can give the downloads folder, counting cached data it would clear. Unknown counts as nothing.
    private fun freeBytes(): Long {
        val storage = app.getSystemService(StorageManager::class.java)
        return try {
            storage.getAllocatableBytes(storage.getUuidForPath(app.filesDir))
        } catch (e: IOException) {
            Log.w("Downloads", "The free space couldn't be read: ${Log.kinds(e)}")
            0
        }
    }

    /** Whether to ask for the notification a download shows. */
    public val notifications: () -> Boolean = NotificationAccess(app)::needsAsking

    /** The content URI another player reads a downloaded file by, for as long as the intent that carries it. */
    public fun contentUri(file: File): String = FileProvider.getUriForFile(app, "${app.packageName}.files", file).toString()

    private val inFront = ProcessLifecycleOwner.get().lifecycle.currentStateFlow.map { it.isAtLeast(Lifecycle.State.STARTED) }

    // One for every session's loader: two caches on one folder would corrupt it.
    private val posters by lazy { posterDiskCache(app) }

    public val sessions: Sessions = Sessions(account) { saved ->
        val playing = { on: Boolean -> PlaybackService.hold(app, on) }
        LibrarySession(saved, account, preferences, finder, scope, outboxes = app.filesDir, downloads, inFront, playing) { api ->
            posterLoader(app, api, posters)
        }
    }

    /**
     * A share of the log file, for the viewer to send to whoever looks into a problem, or null when it couldn't be
     * written. Blocks while it is written.
     */
    public fun logShare(): Intent? {
        val file = logs.export(about) ?: return null
        val uri = FileProvider.getUriForFile(app, "${app.packageName}.files", file)
        val send = Intent(Intent.ACTION_SEND)
            .setType("text/plain")
            .putExtra(Intent.EXTRA_STREAM, uri)
            .putExtra(Intent.EXTRA_SUBJECT, file.name)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        return Intent.createChooser(send, null)
    }

    public fun connectViewModels(): ViewModelProvider.Factory =
        ConnectViewModel.factory(account, ServerJoiner(finder, scope), finder, AndroidLocalNetwork(app), downloads, Build.MODEL)
}
