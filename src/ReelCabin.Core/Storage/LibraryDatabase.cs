using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using ReelCabin.Core.Parsing;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <summary>Why the library database did not open, as far as the error and the step it came from tell.</summary>
public enum LibraryProblemKind
{
    /// <summary>Another program holds the file, or it can't be written.</summary>
    Busy,

    /// <summary>The file is damaged, or is not a database.</summary>
    Damaged,

    /// <summary>The copy made before an upgrade failed, so the upgrade did not start.</summary>
    BackupFailed,

    /// <summary>An upgrade step failed. The upgrade is one transaction, so the file is as it was.</summary>
    UpgradeFailed,

    /// <summary>A newer version of the app saved the file.</summary>
    NewerThanApp,

    Other,
}

/// <param name="Backup">The full path of the backup that fits this problem, or null when there is none.</param>
public sealed record LibraryProblem(LibraryProblemKind Kind, string? Backup);

/// <summary>
/// The file's schema is newer than this version reads. A <see cref="SqliteException"/>, so whoever handles a database
/// that won't open handles this too.
/// </summary>
public sealed class LibraryNewerException(long found, int supported)
    : SqliteException("The file is from a newer version of ReelCabin.", 1)
{
    public long Found { get; } = found;

    public int Supported { get; } = supported;
}

/// <summary>
/// Opens connections to the library database and brings its schema up to date.
/// Every store takes one of these and calls <see cref="Open"/> per operation.
/// </summary>
public sealed class LibraryDatabase
{
    private const int CurrentVersion = 34;

    // The first release whose library is kept was 0.3, at version 19. Older files come from the 0.1 and 0.2 test
    // releases (versions 4 and 7) and from builds between them and 0.3 that were never released. They are set aside
    // and a new library is started (see SetAside).
    private const int OldestUpgradable = 19;
    private const string SchemaResource = "Schema.sql";

    // SQLite's primary result codes that say whose problem a failed open is.
    private const int SqlitePermission = 3;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteReadOnly = 8;
    private const int SqliteCorrupt = 11;
    private const int SqliteCantOpen = 14;
    private const int SqliteNotADatabase = 26;

    private enum Step { Opening, BackingUp, Upgrading }

    /// <summary>The person at this PC. The migration creates the row, and it is never removed.</summary>
    public const int OwnerId = 1;

    // One count per database file this process opened, shared by every object on that file.
    private static readonly ConcurrentDictionary<string, WriteCount> Counts = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _connectionString;
    private readonly WriteCount _writes;
    private readonly object _initLock = new();
    private bool _initialized;
    private readonly Lock _openGate = new();
    private int _openConnections;
    private TaskCompletionSource? _closed; // not null once CloseAsync was called

    // Where ApplySchema is, for Describe. Written under _initLock.
    private volatile Step _step;
    private long _upgradingFrom;

    public LibraryDatabase(string path)
    {
        FilePath = path;
        _writes = Counts.GetOrAdd(Path.GetFullPath(path), _ => new WriteCount());
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
        }.ToString();
    }

    public string FilePath { get; }

    /// <summary>
    /// Where a library file too old to upgrade was moved before a new library was started, or null when none was. A
    /// copy of that version that was already there is kept, and the file itself is deleted then.
    /// </summary>
    public string? SetAside { get; private set; }

    /// <summary>
    /// Moves each time something is written to the file through any <see cref="LibraryDatabase"/> on it, except through
    /// <see cref="OpenUncounted"/>, and never on a read. A write counts when its commit starts, which is before other
    /// connections can see it, and again when its connection closes. A read holds every commit so far when this is the
    /// same before and after it and <see cref="HasOpenWriter"/> is false after it.
    /// </summary>
    public long Writes => _writes.Value;

    /// <summary>Whether a connection that committed something is still open: its commits may not be over.</summary>
    public bool HasOpenWriter => _writes.OpenWriters > 0;

    /// <summary>Opens a new connection with WAL and foreign keys on. The caller disposes it.</summary>
    public SqliteConnection Open()
    {
        EnsureInitialized();
        return OpenConnection();
    }

    /// <summary>
    /// Opens a connection whose writes <see cref="Writes"/> does not count: for bookkeeping that no page shows, so it
    /// does not make every page read the library again.
    /// </summary>
    public SqliteConnection OpenUncounted()
    {
        EnsureInitialized();
        return OpenConnection(counted: false);
    }

    /// <summary>
    /// Refuses new connections from here on, and ends when the last open one is closed. For tests, which delete the file
    /// next: the app lets its process end instead, whatever still reads.
    /// </summary>
    internal Task CloseAsync()
    {
        lock (_openGate)
        {
            _closed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_openConnections == 0) _closed.TrySetResult();
            return _closed.Task;
        }
    }

    /// <summary>
    /// Sorts an exception from <see cref="Open"/> by what the person at this PC can do about it, and names the backup
    /// to go back to: the newest one for a damaged file, the one made before the upgrade for an upgrade that failed,
    /// and the one this version's format was saved under for a file from a newer version.
    /// </summary>
    public LibraryProblem Describe(Exception e)
    {
        var step = _step;
        var kind = e switch
        {
            LibraryNewerException => LibraryProblemKind.NewerThanApp,
            SqliteException { SqliteErrorCode: SqliteCorrupt or SqliteNotADatabase } => LibraryProblemKind.Damaged,
            SqliteException { SqliteErrorCode: SqliteBusy or SqliteLocked } => LibraryProblemKind.Busy,
            _ when step == Step.BackingUp => LibraryProblemKind.BackupFailed,
            _ when step == Step.Upgrading => LibraryProblemKind.UpgradeFailed,
            SqliteException { SqliteErrorCode: SqliteReadOnly or SqliteCantOpen or SqlitePermission } => LibraryProblemKind.Busy,
            IOException or UnauthorizedAccessException => LibraryProblemKind.Busy,
            _ => LibraryProblemKind.Other,
        };

        var backup = kind switch
        {
            LibraryProblemKind.Damaged => NewestBackup(),
            LibraryProblemKind.UpgradeFailed => ExistingBackup(Interlocked.Read(ref _upgradingFrom)),
            LibraryProblemKind.NewerThanApp => ExistingBackup(CurrentVersion),
            _ => null,
        };
        return new LibraryProblem(kind, backup);
    }

    private void EnsureInitialized()
    {
        if (Volatile.Read(ref _initialized)) return;
        lock (_initLock)
        {
            if (_initialized) return;
            ApplySchema();
            Volatile.Write(ref _initialized, true);
        }
    }

    private SqliteConnection OpenConnection(bool counted = true)
    {
        CountOpening();
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            connection.StateChange += (_, e) =>
            {
                if (e.CurrentState == ConnectionState.Closed) CountClosed();
            };
            // WAL is stored in the file, but setting it is cheap and keeps a copied or reset file honest.
            // NORMAL syncs the disk at checkpoints, where the default syncs on every commit (milliseconds per saved
            // position). In WAL mode a power cut can then lose the last commits and cannot damage the file.
            Execute(connection, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL");
            if (counted) CountWrites(connection);
            else SQLitePCL.raw.sqlite3_commit_hook(connection.Handle, null, null); // a pooled connection may have one
            return connection;
        }
        catch
        {
            if (connection.State == ConnectionState.Closed) CountClosed(); // it never opened, so no change will say so
            connection.Dispose();
            throw;
        }
    }

    // Before the connection opens, so CloseAsync never misses one that is on its way.
    private void CountOpening()
    {
        lock (_openGate)
        {
            ObjectDisposedException.ThrowIf(_closed is not null, this);
            _openConnections++;
        }
    }

    private void CountClosed()
    {
        lock (_openGate)
        {
            if (--_openConnections == 0) _closed?.TrySetResult();
        }
    }

    private void ApplySchema()
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        _step = Step.Opening;
        SetAsideIfTooOld();
        using var connection = OpenConnection();
        _step = Step.BackingUp;
        BackUpBeforeUpgrade(connection);
        _step = Step.Opening;
        // Not deferred: BEGIN IMMEDIATE takes the write lock up front, so two instances
        // opening a new file cannot both apply the schema.
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = ReadVersion(connection);

        // A newer version may have changed what the tables mean, so this one does not read or write it.
        if (version > CurrentVersion) throw new LibraryNewerException(version, CurrentVersion);
        if (version == CurrentVersion) return;

        if (version == 0)
        {
            Execute(connection, LoadSchema());
            // A new database holds no parses yet, so none of them is out of date.
            Execute(connection,
                $"INSERT INTO meta(key, value) VALUES ('parser_version', '{PathParser.Version.ToString(CultureInfo.InvariantCulture)}')");
        }
        else
        {
            Interlocked.Exchange(ref _upgradingFrom, version);
            _step = Step.Upgrading;
            if (version < 20) MigrateToV20(connection);
            if (version < 21) MigrateToV21(connection);
            if (version < 22) MigrateToV22(connection);
            if (version < 23) MigrateToV23(connection);
            if (version < 24) MigrateToV24(connection);
            if (version < 25) MigrateToV25(connection);
            if (version < 26) MigrateToV26(connection);
            if (version < 27) MigrateToV27(connection);
            if (version < 28) MigrateToV28(connection);
            if (version < 29) MigrateToV29(connection);
            if (version < 30) MigrateToV30(connection);
            if (version < 31) MigrateToV31(connection);
            if (version < 32) MigrateToV32(connection);
            if (version < 33) MigrateToV33(connection);
            if (version < 34) MigrateToV34(connection);
        }

        Execute(connection, $"PRAGMA user_version = {CurrentVersion}");
        transaction.Commit();
        _step = Step.Opening;
        if (version > 0) DeleteOlderUpgradeBackups(version);
    }

    // The copy made before this upgrade covers an upgrade that went wrong, and the weekly copies cover the rest, so the
    // copies from earlier upgrades only take space: a library that followed the betas would keep one per schema version.
    // A library set aside as too old to upgrade is the person's only copy of it, and stays.
    private void DeleteOlderUpgradeBackups(long upgradedFrom)
    {
        for (var older = OldestUpgradable; older < upgradedFrom; older++)
        {
            try
            {
                File.Delete(BackupPath(older));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left for the next upgrade to try again.
            }
        }
    }

    private void SetAsideIfTooOld()
    {
        long version;
        using (var connection = OpenConnection())
        {
            version = ReadVersion(connection);
            if (version is < 1 or >= OldestUpgradable) return;

            // Folds the WAL into the file, which then moves alone. A pooled connection would keep the file open.
            Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE)");
            SqliteConnection.ClearPool(connection);
        }

        var kept = BackupPath(version);
        if (File.Exists(kept)) File.Delete(FilePath);
        else File.Move(FilePath, kept);
        File.Delete(FilePath + "-wal");
        File.Delete(FilePath + "-shm");
        SetAside = kept;
    }

    /// <summary>
    /// An upgrade can't be undone, so an older database is backed up first, once, and the backup is never replaced:
    /// library.vN.bak for version N. The SQLite backup API reads
    /// through the connection, so commits that are still only in the WAL are included. It writes to a .tmp name and
    /// moves it into place, so an interrupted backup is never mistaken for a finished one. A failure here stops the
    /// migration, which then retries on the next launch.
    /// </summary>
    private void BackUpBeforeUpgrade(SqliteConnection connection)
    {
        var version = ReadVersion(connection);
        if (version is < OldestUpgradable or >= CurrentVersion) return;

        var backup = BackupPath(version);
        if (File.Exists(backup)) return;

        var temp = backup + ".tmp";
        File.Delete(temp);
        using (var destination = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
        {
            destination.Open();
            connection.BackupDatabase(destination);
        }

        File.Move(temp, backup);
    }

    /// <summary>How old the weekly copy gets before <see cref="BackUpIfDue"/> replaces it.</summary>
    public static readonly TimeSpan BackupEvery = TimeSpan.FromDays(7);

    /// <summary>
    /// Copies the library to library.weekly.bak when the copy there is a week old or missing, and keeps the copy before
    /// it as library.weekly.old.bak. Watched marks, edits and collections exist nowhere else, and the copy made before
    /// an upgrade can be months old. A library that fails SQLite's own check is not copied, so damage never replaces a
    /// good copy. The two copies take twice the library's size on disk.
    /// </summary>
    /// <returns>Whether a copy was made.</returns>
    /// <exception cref="SqliteException">The library failed its check; <see cref="Describe"/> sorts it as damaged.</exception>
    public bool BackUpIfDue(TimeProvider time)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var weekly = WeeklyBackupPath;
        if (File.Exists(weekly) && now - File.GetLastWriteTimeUtc(weekly) < BackupEvery) return false;

        using var connection = Open();
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA quick_check(1)";
            if (check.ExecuteScalar() as string != "ok")
                throw new SqliteException("The library file failed its check.", SqliteCorrupt);
        }

        var temp = weekly + ".tmp";
        try
        {
            File.Delete(temp);
            using (var destination = new SqliteConnection(
                       new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
            {
                destination.Open();
                connection.BackupDatabase(destination);
            }

            // The file's own time is what says when the next copy is due, so it comes from the same clock.
            File.SetLastWriteTimeUtc(temp, now);
            if (File.Exists(weekly)) File.Move(weekly, WeeklyBeforePath, overwrite: true);
            File.Move(temp, weekly);
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private string BackupFolder => Path.GetDirectoryName(Path.GetFullPath(FilePath))!;

    private string WeeklyBackupPath => Path.Combine(BackupFolder, "library.weekly.bak");

    private string WeeklyBeforePath => Path.Combine(BackupFolder, "library.weekly.old.bak");

    private string BackupPath(long version) =>
        Path.Combine(BackupFolder, string.Create(CultureInfo.InvariantCulture, $"library.v{version}.bak"));

    private string? ExistingBackup(long version) => version >= 1 && File.Exists(BackupPath(version)) ? BackupPath(version) : null;

    // The copy written last: a weekly one, or the one made before the latest upgrade when that came after it.
    private string? NewestBackup()
    {
        try
        {
            var beforeUpgrade = Directory.EnumerateFiles(BackupFolder, "library.v*.bak")
                .Select(path => (Path: path, Name: Path.GetFileName(path)))
                .Select(file => (file.Path, Version: int.TryParse(file.Name.AsSpan("library.v".Length, file.Name.Length - "library.v.bak".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : -1))
                .Where(file => file.Version > 0)
                .OrderByDescending(file => file.Version)
                .Select(file => file.Path)
                .FirstOrDefault();
            return new[] { beforeUpgrade, WeeklyBackupPath, WeeklyBeforePath }
                .Where(path => path is not null && File.Exists(path))
                .MaxBy(path => File.GetLastWriteTimeUtc(path!));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // To v20: track when a progress row last changed separately from when the file was last played, so a reset or
    // watched edit beats an older delayed report without changing Continue watching order. Same text as Schema.sql.
    private static void MigrateToV20(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE progress ADD COLUMN updated_at TEXT;
        UPDATE progress SET updated_at = last_played WHERE updated_at IS NULL;
        """);

    // To v21: per-title audio and subtitle overrides. Same text as Schema.sql.
    private static void MigrateToV21(SqliteConnection connection) => Execute(connection,
        """
        CREATE TABLE title_tracks (
            title_id       INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
            audio_language TEXT,
            subtitles      TEXT
        );
        """);

    // To v22: the tags read from each file and the poster found for a title in its files.
    private static void MigrateToV22(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE files ADD COLUMN tags TEXT;
        ALTER TABLE titles ADD COLUMN file_poster TEXT;
        """);

    // To v23: tags with a name outside ASCII, which FileTagsJson writes as \u escapes, were read in the PC's code page
    // instead of UTF-8. Forgotten, they are read from the file again. The tables stay as they are.
    private static void MigrateToV23(SqliteConnection connection) => Execute(connection,
        """
        UPDATE files SET tags = NULL WHERE instr(tags, '\u') > 0;
        """);

    // To v24: a time per progress field, so a report that leaves a field out neither changes nor blocks it. An existing
    // row gets the time of its whole row for each field, so the next report settles as it did before. No unwatch is
    // known to be newer than a stored position.
    private static void MigrateToV24(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE progress ADD COLUMN watched_at TEXT;
        ALTER TABLE progress ADD COLUMN duration_at TEXT;
        ALTER TABLE progress ADD COLUMN unwatched_at TEXT;
        UPDATE progress SET updated_at = COALESCE(updated_at, last_played);
        UPDATE progress SET watched_at = updated_at, duration_at = updated_at;
        """);

    // To v25: the PC's account was named "Owner" until renamed, and is named "Admin" in a new library. The old name stays
    // when another account already took the new one. The tables stay as they are.
    private static void MigrateToV25(SqliteConnection connection) => Execute(connection,
        """
        UPDATE OR IGNORE users SET name = 'Admin' WHERE id = 1 AND name = 'Owner';
        """);

    // To v26: a collection has a folder colour and a photo blur, belongs to an account, and counts its changes.
    // The ones made before are the owner's.
    private static void MigrateToV26(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE collections ADD COLUMN color TEXT;
        ALTER TABLE collections ADD COLUMN blur INTEGER;
        ALTER TABLE collections ADD COLUMN user_id INTEGER REFERENCES users(id) ON DELETE CASCADE;
        ALTER TABLE collections ADD COLUMN revision INTEGER NOT NULL DEFAULT 1;
        ALTER TABLE collections ADD COLUMN name_revision INTEGER NOT NULL DEFAULT 1;
        UPDATE collections SET user_id = 1;
        CREATE INDEX ix_collections_user ON collections(user_id);
        """);

    private static void MigrateToV27(SqliteConnection connection) => Execute(connection,
        """
        CREATE TABLE numbering_cache (
            tmdb_id    INTEGER PRIMARY KEY,
            json       TEXT    NOT NULL,
            fetched_at TEXT    NOT NULL
        );
        """);

    // To v28: every title the app keeps has a titles row. A saved title gets one from its stored details (one with none
    // stored was never shown, and goes), and the watchlist and collections point at it. A title with no file that is
    // in a collection or was watched is archived, and one that nothing keeps is deleted. Same text as Schema.sql.
    private static void MigrateToV28(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE titles ADD COLUMN archived_at TEXT;

        INSERT INTO titles(tmdb_id, kind, name, year, end_year, overview, rating, poster_path, fetched_at, facts,
                           tmdb_rating, imdb_rating, rating_source)
        SELECT c.tmdb_id, c.kind, json_extract(c.json, '$.name'), json_extract(c.json, '$.year'),
               json_extract(c.json, '$.endYear'), json_extract(c.json, '$.overview'),
               COALESCE(json_extract(c.json, '$.rating'), json_extract(c.json, '$.imdbRating')),
               json_extract(c.json, '$.posterPath'), c.fetched_at, json_extract(c.json, '$.facts'),
               CASE WHEN json_extract(c.json, '$.ratingFrom') IS NULL THEN json_extract(c.json, '$.rating')
                    ELSE json_extract(c.json, '$.tmdbRating') END,
               json_extract(c.json, '$.imdbRating'),
               COALESCE(lower(json_extract(c.json, '$.ratingFrom')),
                        CASE WHEN json_extract(c.json, '$.rating') IS NOT NULL THEN 'tmdb'
                             WHEN json_extract(c.json, '$.imdbRating') IS NOT NULL THEN 'imdb' END)
        FROM title_cache c
        WHERE c.scope = 'library' AND json_valid(c.json) AND json_extract(c.json, '$.name') IS NOT NULL
          AND (EXISTS (SELECT 1 FROM watchlist w WHERE w.kind = c.kind AND w.tmdb_id = c.tmdb_id)
               OR EXISTS (SELECT 1 FROM collection_saved s WHERE s.kind = c.kind AND s.tmdb_id = c.tmdb_id))
          AND NOT EXISTS (SELECT 1 FROM titles t WHERE t.kind = c.kind AND t.tmdb_id = c.tmdb_id);

        ALTER TABLE watchlist RENAME TO watchlist_v27;
        CREATE TABLE watchlist (
            title_id INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
            added_at TEXT    NOT NULL
        );
        INSERT INTO watchlist(title_id, added_at)
        SELECT t.id, w.added_at FROM watchlist_v27 w JOIN titles t ON t.kind = w.kind AND t.tmdb_id = w.tmdb_id;
        DROP TABLE watchlist_v27;

        INSERT OR IGNORE INTO collection_titles(collection_id, title_id, position)
        SELECT s.collection_id, t.id, s.position FROM collection_saved s JOIN titles t ON t.kind = s.kind AND t.tmdb_id = s.tmdb_id;
        DROP TABLE collection_saved;

        UPDATE titles SET archived_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        WHERE NOT EXISTS (SELECT 1 FROM file_titles f WHERE f.title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM watchlist w WHERE w.title_id = titles.id)
          AND (EXISTS (SELECT 1 FROM collection_titles c WHERE c.title_id = titles.id)
               OR EXISTS (SELECT 1 FROM title_watched w WHERE w.title_id = titles.id)
               OR EXISTS (SELECT 1 FROM episode_watched w JOIN episodes e ON e.id = w.episode_id WHERE e.title_id = titles.id));

        DELETE FROM titles
        WHERE archived_at IS NULL
          AND NOT EXISTS (SELECT 1 FROM file_titles f WHERE f.title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM watchlist w WHERE w.title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM collection_titles c WHERE c.title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM match_rules r WHERE r.title_id = titles.id);
        """);

    // To v29: a table of overrides for each kind of target, so an override goes with the row it was set on. A season's
    // old id was its title's id * 1000 + its number (LibraryIds). One whose row is gone is dropped. Same text as Schema.sql.
    private static void MigrateToV29(SqliteConnection connection) => Execute(connection,
        """
        CREATE TABLE title_overrides (
            title_id     INTEGER PRIMARY KEY REFERENCES titles(id) ON DELETE CASCADE,
            display_name TEXT,
            hidden       INTEGER NOT NULL DEFAULT 0,
            poster_path  TEXT
        );

        CREATE TABLE season_overrides (
            title_id     INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
            season       INTEGER NOT NULL,
            display_name TEXT,
            hidden       INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (title_id, season)
        );

        CREATE TABLE episode_overrides (
            episode_id   INTEGER PRIMARY KEY REFERENCES episodes(id) ON DELETE CASCADE,
            display_name TEXT,
            hidden       INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE file_overrides (
            file_id      INTEGER PRIMARY KEY REFERENCES files(id) ON DELETE CASCADE,
            display_name TEXT,
            hidden       INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE folder_overrides (
            folder_id    INTEGER PRIMARY KEY REFERENCES folders(id) ON DELETE CASCADE,
            display_name TEXT,
            hidden       INTEGER NOT NULL DEFAULT 0
        );

        INSERT INTO title_overrides(title_id, display_name, hidden, poster_path)
        SELECT target_id, display_name, hidden, poster_path FROM overrides
        WHERE target_kind = 'title' AND target_id IN (SELECT id FROM titles);

        INSERT INTO season_overrides(title_id, season, display_name, hidden)
        SELECT target_id / 1000, target_id % 1000, display_name, hidden FROM overrides
        WHERE target_kind = 'season' AND target_id / 1000 IN (SELECT id FROM titles);

        INSERT INTO episode_overrides(episode_id, display_name, hidden)
        SELECT target_id, display_name, hidden FROM overrides
        WHERE target_kind = 'episode' AND target_id IN (SELECT id FROM episodes);

        INSERT INTO file_overrides(file_id, display_name, hidden)
        SELECT target_id, display_name, hidden FROM overrides
        WHERE target_kind = 'file' AND target_id IN (SELECT id FROM files);

        INSERT INTO folder_overrides(folder_id, display_name, hidden)
        SELECT target_id, display_name, hidden FROM overrides
        WHERE target_kind = 'folder' AND target_id IN (SELECT id FROM folders);

        DROP TABLE overrides;
        """);

    // To v30: every account has a watchlist of its own. The titles saved before are the owner's. Same text as Schema.sql.
    private static void MigrateToV30(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE watchlist RENAME TO watchlist_v29;
        CREATE TABLE watchlist (
            user_id  INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            title_id INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
            added_at TEXT    NOT NULL,
            PRIMARY KEY (user_id, title_id)
        );
        CREATE INDEX ix_watchlist_title ON watchlist(title_id);
        INSERT INTO watchlist(user_id, title_id, added_at) SELECT 1, title_id, added_at FROM watchlist_v29;
        DROP TABLE watchlist_v29;
        """);

    // To v31: where the closing credits of each file start. Same text as Schema.sql.
    private static void MigrateToV31(SqliteConnection connection) => Execute(connection,
        """
        CREATE TABLE credits (
            file_id    INTEGER PRIMARY KEY REFERENCES files(id) ON DELETE CASCADE,
            own_s      REAL,
            size       INTEGER,
            mtime      INTEGER,
            reader     INTEGER,
            signs      TEXT,
            start_s    REAL,
            method     TEXT,
            confidence TEXT
        );
        """);

    // To v32: titles taken off Continue watching, and files a scan set aside as extras. Same text as Schema.sql.
    private static void MigrateToV32(SqliteConnection connection) => Execute(connection,
        """
        CREATE TABLE continue_dismissed (
            user_id   INTEGER NOT NULL REFERENCES users(id)  ON DELETE CASCADE,
            title_id  INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
            played_at TEXT    NOT NULL,
            PRIMARY KEY (user_id, title_id)
        );
        CREATE INDEX ix_continue_dismissed_title ON continue_dismissed(title_id);
        ALTER TABLE files ADD COLUMN extra INTEGER;
        """);

    // To v33: collections that keep a filter, and what was done by hand to its matches. Same text as Schema.sql.
    private static void MigrateToV33(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE collections ADD COLUMN filter TEXT;
        CREATE TABLE collection_matches (
            collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
            title_id      INTEGER NOT NULL REFERENCES titles(id) ON DELETE CASCADE,
            position      INTEGER,
            left_out      INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (collection_id, title_id)
        );
        CREATE INDEX ix_collection_matches_title ON collection_matches(title_id);
        """);

    // To v34: what is in a folder, and which set-aside files are on the Other media page. Same text as Schema.sql.
    private static void MigrateToV34(SqliteConnection connection) => Execute(connection,
        """
        ALTER TABLE files ADD COLUMN other INTEGER NOT NULL DEFAULT 0;
        CREATE TABLE folder_contents (
            folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
            rel_path  TEXT    NOT NULL COLLATE NOCASE,
            contents  TEXT    NOT NULL CHECK (contents IN ('titles', 'other', 'ignored')),
            PRIMARY KEY (folder_id, rel_path)
        );
        """);

    private static long ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return (long)command.ExecuteScalar()!;
    }

    // SQLite calls the hook as a commit that wrote something starts, before other connections can see it.
    private void CountWrites(SqliteConnection connection)
    {
        var writer = new Writer(_writes);
        SQLitePCL.raw.sqlite3_commit_hook(connection.Handle, writer.OnCommit, null);
        connection.StateChange += writer.OnStateChange;
    }

    private sealed class WriteCount
    {
        private long _value;
        private int _openWriters;

        public long Value => Interlocked.Read(ref _value);

        public int OpenWriters => Volatile.Read(ref _openWriters);

        // A reader checks the count and then the writers, so each step leaves one of the two saying "don't keep".
        public void Committing(bool first)
        {
            if (first) Interlocked.Increment(ref _openWriters);
            Interlocked.Increment(ref _value);
        }

        public void Closed()
        {
            Interlocked.Increment(ref _value);
            Interlocked.Decrement(ref _openWriters);
        }
    }

    private sealed class Writer(WriteCount count)
    {
        private int _wrote;

        public int OnCommit(object userData)
        {
            count.Committing(first: Interlocked.Exchange(ref _wrote, 1) == 0);
            return 0; // let the commit go ahead
        }

        public void OnStateChange(object sender, StateChangeEventArgs e)
        {
            if (e.CurrentState == ConnectionState.Closed && Interlocked.Exchange(ref _wrote, 0) == 1) count.Closed();
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string LoadSchema()
    {
        using var stream = typeof(LibraryDatabase).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException($"Embedded resource {SchemaResource} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
