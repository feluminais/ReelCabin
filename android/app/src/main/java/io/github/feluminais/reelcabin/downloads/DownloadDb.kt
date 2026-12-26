package io.github.feluminais.reelcabin.downloads

import android.content.Context
import androidx.room.AutoMigration
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.Update
import kotlinx.coroutines.flow.Flow

/**
 * [Queued] waits its turn, [Running] is the one downloading, [Paused] lost the connection and goes on from its bytes
 * when the server is back, [Done] is on the phone whole, [Failed] was refused and says why in [Download.reason].
 * [Locked]: the server signed this phone out, so the file waits for the same account to sign in again.
 */
public enum class DownloadState { Queued, Running, Paused, Done, Failed, Locked }

/**
 * Why a download was refused or stopped, for the screen to say. [ServerBehind]: the server is from before downloads and
 * sends no size or version stamp for a file.
 */
public enum class DownloadProblem { DownloadsOff, NoSpace, NotShared, Missing, Unreachable, Storage, Failed, ServerBehind, Stopped }

/**
 * One file kept on the phone, or on its way. [account] and [fingerprint] say whose it is: only that account on that
 * server may play it. [version] is the server's stamp of the bytes when it was queued.
 *
 * [fileName] is the name on the server, which gives the kept file its extension. [localName] is the kept file's name in
 * the downloads folder once it is whole. [queuedAt] orders the queue. [creditsStartS] is where the closing credits start,
 * as the server knew it when it was queued.
 *
 * [quality] is the lower quality it is downloaded at, by the server's id of it, and null for the file as it is.
 * [copyPercent] is how far the PC is with the copy at that quality, and null while it isn't making one. Until the copy is
 * made, [sizeBytes] is an estimate.
 */
@Entity(tableName = "downloads")
public data class Download(
    @PrimaryKey val fileId: Int,
    val titleId: Int,
    val title: String,
    val episodeLabel: String?,
    val sizeBytes: Long,
    val doneBytes: Long,
    val version: String,
    val state: DownloadState,
    val reason: DownloadProblem?,
    val account: String,
    val fingerprint: String,
    val fileName: String,
    val localName: String? = null,
    val queuedAt: Long = 0,
    val creditsStartS: Double? = null,
    val quality: String? = null,
    val copyPercent: Int? = null,
)

/** How far the PC is with the copy it makes first, or else how much of the file is on the phone. */
internal val Download.percent: Int
    get() = copyPercent ?: if (sizeBytes > 0) (doneBytes * WHOLE / sizeBytes).toInt().coerceIn(0, WHOLE) else 0

private const val WHOLE = 100

/**
 * The table of downloads. The rules for what changes live in [DownloadsRepository], which reads and writes whole rows,
 * so a test stands in for this with a list.
 */
@Dao
public interface DownloadDb {
    @Query("SELECT * FROM downloads ORDER BY queuedAt, fileId")
    public fun all(): Flow<List<Download>>

    @Query("SELECT * FROM downloads ORDER BY queuedAt, fileId")
    public suspend fun list(): List<Download>

    /** A file already in the table keeps its row. */
    @Insert(onConflict = OnConflictStrategy.IGNORE)
    public suspend fun insert(downloads: List<Download>)

    @Update
    public suspend fun update(downloads: List<Download>)

    @Query("DELETE FROM downloads WHERE fileId = :fileId")
    public suspend fun delete(fileId: Int)

    @Query("DELETE FROM downloads")
    public suspend fun deleteAll()
}

@Database(entities = [Download::class], version = 2, exportSchema = true, autoMigrations = [AutoMigration(from = 1, to = 2)])
public abstract class DownloadDatabase : RoomDatabase() {
    public abstract fun downloads(): DownloadDb

    public companion object {
        /** In app-private storage, which the backup rules keep on the phone. */
        public fun open(context: Context): DownloadDatabase =
            Room.databaseBuilder(context.applicationContext, DownloadDatabase::class.java, "downloads.db").build()
    }
}
