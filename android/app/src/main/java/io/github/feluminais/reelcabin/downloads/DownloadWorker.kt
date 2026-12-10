package io.github.feluminais.reelcabin.downloads

import android.app.Service
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import android.os.IBinder
import androidx.annotation.RequiresApi
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import io.github.feluminais.reelcabin.ReelCabinApp
import io.github.feluminais.reelcabin.core.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch

/**
 * Runs the download queue with the app out of sight: on Android 14 and newer as a user-initiated data transfer job, which
 * waits for a network and runs again after one drops; on older versions as a foreground service of type dataSync.
 */
public object DownloadWork {
    private const val TAG = "Downloads"
    internal const val JOB_ID = 1

    /** Asks for a run; nothing happens while one is already asked for. [bytes] is what is still to come. */
    public fun start(context: Context, bytes: Long) {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) schedule(context, bytes) else DownloadService.start(context)
        } catch (e: IllegalStateException) {
            // Android refuses a start from the background: the queue waits for the app to be opened.
            Log.w(TAG, "The download couldn't start: ${Log.kinds(e)}")
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "The download couldn't start: ${Log.kinds(e)}")
        } catch (e: SecurityException) {
            Log.w(TAG, "The download couldn't start: ${Log.kinds(e)}")
        }
    }

    @RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
    private fun schedule(context: Context, bytes: Long) {
        val scheduler = context.getSystemService(JobScheduler::class.java)
        val network = network()
        // One asked for with another network rule, as by an older version of the app, could wait for ever: it is replaced.
        if (scheduler.getPendingJob(JOB_ID)?.requiredNetwork?.capabilities?.contentEquals(network.capabilities) == true) {
            Log.d(TAG, "The download queue is waiting for the system to run it.")
            return
        }
        val job = JobInfo.Builder(JOB_ID, ComponentName(context, DownloadJob::class.java))
            .setUserInitiated(true)
            .setRequiredNetwork(network)
            .setEstimatedNetworkBytes(bytes, 0)
            .build()
        if (scheduler.schedule(job) == JobScheduler.RESULT_SUCCESS) {
            Log.d(TAG, "Asked the system to run the download queue.")
        } else {
            Log.w(TAG, "The download wasn't scheduled.")
        }
    }

    /**
     * Any network the app can use. The server is on the local network, so a network without internet access still
     * reaches it, and so does one behind a VPN: Android's own rule for "any network" drops the same defaults. Kept, the
     * default "not a VPN" means the job never runs while a VPN is on.
     */
    internal fun network(): NetworkRequest = NetworkRequest.Builder()
        .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
        .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_RESTRICTED)
        .build()

    /** One run of the queue for the signed-in account. Returns whether some of it is still to come. */
    internal suspend fun runOnce(context: Context, notifications: DownloadNotifications): Boolean {
        val session = (context.applicationContext as ReelCabinApp).container.sessions.current()
        if (session == null) {
            Log.w(TAG, "The download queue ran with no library signed in.")
            return false
        }
        Log.d(TAG, "The download queue runs.")
        val downloads = session.downloads
        coroutineScope {
            val showing = launch { downloads.all.collect { rows -> notifications.show(notifications.of(rows)) } }
            downloads.runQueue(session.downloadSource)
            showing.cancel()
        }
        return downloads.waiting(session.downloadSource.owner)
    }
}

/**
 * The run on Android 14 and newer, the only versions it is scheduled on. A run that ends with a download paused asks to
 * run again once a network is there.
 */
public class DownloadJob : JobService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var work: Job? = null

    override fun onStartJob(params: JobParameters): Boolean {
        val notifications = DownloadNotifications(this)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            val first = notifications.of(emptyList())
            setNotification(params, DownloadNotifications.NOTIFICATION_ID, first, JOB_END_NOTIFICATION_POLICY_REMOVE)
        }
        work = scope.launch {
            val again = DownloadWork.runOnce(this@DownloadJob, notifications)
            jobFinished(params, again)
        }
        return true
    }

    // Stopped by Android, as when the network went: run again later.
    override fun onStopJob(params: JobParameters): Boolean {
        work?.cancel()
        return true
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }
}

/** The run before Android 14, in the foreground until the queue is done or paused. */
public class DownloadService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var work: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val notifications = DownloadNotifications(this)
        ServiceCompat.startForeground(
            this,
            DownloadNotifications.NOTIFICATION_ID,
            notifications.of(emptyList()),
            ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC,
        )
        if (work?.isActive != true) {
            work = scope.launch {
                DownloadWork.runOnce(this@DownloadService, notifications)
                ServiceCompat.stopForeground(this@DownloadService, ServiceCompat.STOP_FOREGROUND_REMOVE)
                stopSelf()
            }
        }
        // A queue cut off with the app goes on when the app is next opened and the server answers.
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    internal companion object {
        fun start(context: Context) {
            ContextCompat.startForegroundService(context, Intent(context, DownloadService::class.java))
        }
    }
}
