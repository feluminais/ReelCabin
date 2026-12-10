package io.github.feluminais.reelcabin.player

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import io.github.feluminais.reelcabin.MainActivity
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.core.Log

/**
 * Keeps the app in the foreground while the stream proxy listens, so Android neither ends it nor cuts its network
 * while a film plays behind a locked screen or in another player. It holds nothing itself: the proxy and the player
 * live in the library session, and the proxy says when this is needed.
 */
public class PlaybackService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val manager = getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL, getString(R.string.playback_channel), NotificationManager.IMPORTANCE_LOW),
        )
        val open = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val notification = NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.ic_media_play)
            .setContentTitle(getString(R.string.playback_notification))
            .setContentIntent(open)
            .setOngoing(true)
            .setSilent(true)
            .build()
        ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK)
        // Nothing to come back to after Android ends the app: the proxy went with it.
        return START_NOT_STICKY
    }

    public companion object {
        private const val TAG = "Playback"
        private const val CHANNEL = "playback"
        private const val NOTIFICATION_ID = 1

        /** Starts or stops the service, for the proxy's [StreamProxy] onListening. */
        public fun hold(context: Context, on: Boolean) {
            val intent = Intent(context, PlaybackService::class.java)
            if (!on) {
                context.stopService(intent)
                return
            }
            try {
                ContextCompat.startForegroundService(context, intent)
            } catch (e: IllegalStateException) {
                // Android refuses a start from the background. Playback goes on. Only the protection is missing.
                Log.w(TAG, "The playback service couldn't start: ${e.javaClass.simpleName}")
            }
        }
    }
}
