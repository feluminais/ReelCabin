package io.github.feluminais.reelcabin.downloads

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import io.github.feluminais.reelcabin.MainActivity
import io.github.feluminais.reelcabin.R

/**
 * The notification a running download shows: the film or episode by name, and how far it is. It holds nothing else, no
 * address and no path. Without the permission to post it, Android keeps it out of sight and the download goes on.
 */
internal class DownloadNotifications(private val context: Context) {
    private val manager = context.getSystemService(NotificationManager::class.java)

    init {
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL, context.getString(R.string.downloads_channel), NotificationManager.IMPORTANCE_LOW),
        )
    }

    /** For [rows] as they are: the file downloading, or a start while none is yet. */
    fun of(rows: List<Download>): Notification {
        val running = rows.firstOrNull { it.state == DownloadState.Running }
        val open = PendingIntent.getActivity(
            context,
            0,
            Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val builder = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_sys_download)
            .setContentIntent(open)
            .setOngoing(true)
            .setSilent(true)
            .setOnlyAlertOnce(true)
        if (running == null) {
            return builder.setContentTitle(context.getString(R.string.downloads_notification_starting)).setProgress(0, 0, true).build()
        }
        val name = listOfNotNull(running.title, running.episodeLabel).joinToString(" ")
        val title = if (running.copyPercent == null) R.string.downloads_notification else R.string.downloads_notification_preparing
        return builder.setContentTitle(context.getString(title, name))
            .setProgress(PERCENT, running.percent, false)
            .build()
    }

    fun show(notification: Notification) {
        manager.notify(NOTIFICATION_ID, notification)
    }

    companion object {
        const val NOTIFICATION_ID = 2
        private const val CHANNEL = "downloads"
        private const val PERCENT = 100
    }
}

/** Whether to ask for the notification permission: Android 13 and newer, not granted, and not asked since the app started. */
internal class NotificationAccess(private val context: Context) {
    @Volatile
    private var asked = false

    fun needsAsking(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU || asked) return false
        val permission = ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS)
        val granted = permission == PackageManager.PERMISSION_GRANTED
        asked = !granted
        return !granted
    }
}
