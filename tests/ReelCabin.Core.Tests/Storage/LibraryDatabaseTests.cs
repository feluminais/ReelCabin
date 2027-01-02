using Dapper;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class LibraryDatabaseTests : IDisposable
{
    private const string InsertFolder =
        "INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01'); SELECT last_insert_rowid()";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public LibraryDatabaseTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Open_CreatesSchemaOnce()
    {
        var db = new LibraryDatabase(DbPath);

        using (var first = db.Open())
        {
            Assert.Equal(34, first.ExecuteScalar<int>("PRAGMA user_version"));
            first.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        }

        using var second = db.Open();
        Assert.Equal(34, second.ExecuteScalar<int>("PRAGMA user_version"));
        // A second open must not re-run the schema.
        Assert.Equal(1, second.ExecuteScalar<int>("SELECT COUNT(*) FROM folders"));
    }

    [Fact]
    public void Open_NewInstanceOnExistingFile_KeepsSchemaAndData()
    {
        using (var conn = new LibraryDatabase(DbPath).Open())
            conn.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");

        using var again = new LibraryDatabase(DbPath).Open();
        Assert.Equal(34, again.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(1, again.ExecuteScalar<int>("SELECT COUNT(*) FROM folders"));
    }

    [Fact]
    public async Task Open_ConcurrentFirstOpen_AppliesSchemaOnce()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            using var conn = new LibraryDatabase(DbPath).Open();
            Assert.Equal(34, conn.ExecuteScalar<int>("PRAGMA user_version"));
        })));
    }

    [Fact]
    public void CloseAsync_RefusesNewConnections_AndEndsWhenTheLastOneCloses()
    {
        var db = new LibraryDatabase(DbPath);
        var first = db.Open();
        var last = db.OpenUncounted();

        var closed = db.CloseAsync();

        Assert.Throws<ObjectDisposedException>(() => db.Open());
        first.Dispose();
        Assert.False(closed.IsCompleted);
        last.Dispose();
        Assert.True(closed.IsCompleted);
        SqliteConnection.ClearAllPools();
        File.Delete(DbPath); // Windows refuses this while a connection holds the file
    }

    [Theory]
    [InlineData(true)] // the connection opens, and its first command fails
    [InlineData(false)] // a folder has the file's name, so the connection never opens
    public void CloseAsync_DoesNotWaitForAnOpenThatFailed(bool damaged)
    {
        if (damaged) File.WriteAllText(DbPath, new string('x', 4096));
        else Directory.CreateDirectory(DbPath);
        var db = new LibraryDatabase(DbPath);

        Assert.Throws<SqliteException>(() => db.Open());

        Assert.True(db.CloseAsync().IsCompleted);
    }

    [Fact]
    public void Open_SyncsTheDiskAtCheckpoints_NotOnEveryCommit()
    {
        var db = new LibraryDatabase(DbPath);

        using var first = db.Open();
        using var second = db.Open();

        // 1 is NORMAL. The setting belongs to the connection, so each one has to carry it.
        Assert.Equal(1, first.ExecuteScalar<int>("PRAGMA synchronous"));
        Assert.Equal(1, second.ExecuteScalar<int>("PRAGMA synchronous"));
    }

    [Fact]
    public void Writes_MovesOnAWriteThroughAnyInstance_AndStaysOnARead()
    {
        var db = new LibraryDatabase(DbPath);
        using (var warm = db.Open()) warm.ExecuteScalar<int>("SELECT COUNT(*) FROM folders");
        var start = db.Writes;

        using (var reader = db.Open()) reader.ExecuteScalar<int>("SELECT COUNT(*) FROM folders");
        Assert.Equal(start, db.Writes);

        using (var writer = db.Open()) writer.ExecuteScalar<long>(InsertFolder);
        var afterOne = db.Writes;
        Assert.True(afterOne > start);

        // Another object for the same file: its writes outdate what was read through this one.
        using (var other = new LibraryDatabase(DbPath).Open()) other.Execute("UPDATE folders SET enabled = 0");
        Assert.True(db.Writes > afterOne);
    }

    [Fact]
    public void Writes_LeavesARolledBackChangeOut()
    {
        var db = new LibraryDatabase(DbPath);
        using var connection = db.Open();
        var start = db.Writes;

        using (var transaction = connection.BeginTransaction())
        {
            connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')", transaction: transaction);
            transaction.Rollback();
        }

        Assert.Equal(start, db.Writes);
    }

    [Fact]
    public void Open_EnablesWalAndForeignKeys()
    {
        using var conn = new LibraryDatabase(DbPath).Open();

        Assert.Equal("wal", conn.ExecuteScalar<string>("PRAGMA journal_mode"));
        Assert.Equal(1, conn.ExecuteScalar<int>("PRAGMA foreign_keys"));
        Assert.Throws<SqliteException>(() => conn.Execute(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (999, 'a.mkv', 1, 1, '2026-01-01', 0, '{}', 'pending')"));
    }

    // Ids go out in the API, in Activity links and to phones that keep downloads. A reused one would name another item there.
    [Theory]
    [InlineData("folders", "INSERT INTO folders(path, enabled, added_at) VALUES (@n, 1, '2026-01-01')")]
    [InlineData("titles", "INSERT INTO titles(kind, name) VALUES ('movie', @n)")]
    [InlineData("files", "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
        "VALUES ((SELECT id FROM folders LIMIT 1), @n, 1, 1, '2026-01-01', 0, '{}', 'pending')")]
    [InlineData("episodes", "INSERT INTO episodes(title_id, season, number) " +
        "VALUES ((SELECT id FROM titles LIMIT 1), 1, CAST(@n AS INTEGER))")]
    public void Ids_AreNeverReused(string table, string insert)
    {
        using var conn = new LibraryDatabase(DbPath).Open();
        // Parents that the child tables need. They stay in place for the whole test.
        if (table == "files") conn.Execute(InsertFolder);
        if (table == "episodes") conn.Execute("INSERT INTO titles(kind, name) VALUES ('show', 'Parent')");

        conn.Execute(insert, new { n = "1" });
        var first = conn.ExecuteScalar<long>($"SELECT MAX(id) FROM {table}");
        conn.Execute($"DELETE FROM {table} WHERE id = @first", new { first });
        conn.Execute(insert, new { n = "2" });
        var second = conn.ExecuteScalar<long>($"SELECT MAX(id) FROM {table}");

        Assert.True(second > first, $"{table}: new id {second} reuses or precedes deleted id {first}");
    }

    [Fact]
    public void Files_RejectsUnknownStatus()
    {
        using var conn = new LibraryDatabase(DbPath).Open();
        var folderId = conn.ExecuteScalar<long>(InsertFolder);

        Assert.Throws<SqliteException>(() => conn.Execute(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (@folderId, 'a.mkv', 1, 1, '2026-01-01', 0, '{}', 'bogus')", new { folderId }));
    }
    // ---- Why a database won't open ----

    private LibraryProblem ProblemOpening(LibraryDatabase db)
    {
        var e = Assert.ThrowsAny<Exception>(() => db.Open().Dispose());
        return db.Describe(e);
    }

    [Fact]
    public void Describe_AFileThatIsNoDatabase_IsDamaged_AndNamesTheNewestBackup()
    {
        File.WriteAllText(DbPath, new string('x', 4096));
        var db = new LibraryDatabase(DbPath);

        Assert.Equal(new LibraryProblem(LibraryProblemKind.Damaged, null), ProblemOpening(db));

        File.WriteAllText(Path.Combine(_dir, "library.v3.bak"), "");
        File.WriteAllText(Path.Combine(_dir, "library.v9.bak"), "");
        File.WriteAllText(Path.Combine(_dir, "library.v10.bak.tmp"), "");

        Assert.Equal(new LibraryProblem(LibraryProblemKind.Damaged, Path.Combine(_dir, "library.v9.bak")), ProblemOpening(db));
    }

    private string Weekly => Path.Combine(_dir, "library.weekly.bak");

    private string WeeklyBefore => Path.Combine(_dir, "library.weekly.old.bak");

    private static int FoldersIn(string file)
    {
        using var copy = new SqliteConnection($"Data Source={file};Pooling=False");
        copy.Open();
        return copy.ExecuteScalar<int>("SELECT COUNT(*) FROM folders");
    }

    [Fact]
    public void BackUpIfDue_CopiesTheLibrary_ThenWaitsAWeek_AndKeepsTheCopyBefore()
    {
        var clock = new FakeClock();
        var db = new LibraryDatabase(DbPath);
        using (var connection = db.Open()) connection.ExecuteScalar<long>(InsertFolder);

        Assert.True(db.BackUpIfDue(clock));
        Assert.Equal(1, FoldersIn(Weekly));

        using (var connection = db.Open()) connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('Y:/Media', 1, '2026-01-02')");
        clock.Advance(TimeSpan.FromDays(6));
        Assert.False(db.BackUpIfDue(clock));
        Assert.Equal(1, FoldersIn(Weekly));
        Assert.False(File.Exists(WeeklyBefore));

        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(db.BackUpIfDue(clock));
        Assert.Equal(2, FoldersIn(Weekly));
        Assert.Equal(1, FoldersIn(WeeklyBefore));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void BackUpIfDue_OfALibraryThatFailsItsCheck_KeepsTheGoodCopy()
    {
        var clock = new FakeClock();
        var db = new LibraryDatabase(DbPath);
        using (var connection = db.Open())
        {
            for (var i = 0; i < 2000; i++)
                connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES (@path, 1, '2026-01-01')", new { path = $"X:/Media {i} {new string('m', 200)}" });
        }

        Assert.True(db.BackUpIfDue(clock));
        var good = File.ReadAllBytes(Weekly);

        // The last pages of the file turn to noise, as a failing disk leaves them.
        SqliteConnection.ClearAllPools();
        using (var file = new FileStream(DbPath, FileMode.Open, FileAccess.Write))
        {
            file.Seek(-64 * 1024, SeekOrigin.End);
            file.Write(Enumerable.Repeat((byte)0xA5, 64 * 1024).ToArray());
        }

        clock.Advance(TimeSpan.FromDays(8));
        var damaged = new LibraryDatabase(DbPath);
        var refused = Assert.Throws<SqliteException>(() => damaged.BackUpIfDue(clock));

        // The same advice as for a library that won't open, with the copy to go back to.
        Assert.Equal(new LibraryProblem(LibraryProblemKind.Damaged, Weekly), damaged.Describe(refused));

        Assert.Equal(good, File.ReadAllBytes(Weekly));
        Assert.False(File.Exists(WeeklyBefore));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void Describe_ADamagedFile_NamesTheWeeklyCopy_WhenItIsTheLatest()
    {
        File.WriteAllText(DbPath, new string('x', 4096));
        var db = new LibraryDatabase(DbPath);
        File.WriteAllText(Path.Combine(_dir, "library.v9.bak"), "");
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "library.v9.bak"), new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(Weekly, "");
        File.SetLastWriteTimeUtc(Weekly, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(new LibraryProblem(LibraryProblemKind.Damaged, Path.Combine(_dir, "library.v9.bak")), ProblemOpening(db));

        File.SetLastWriteTimeUtc(Weekly, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(new LibraryProblem(LibraryProblemKind.Damaged, Weekly), ProblemOpening(db));
    }

    [Fact]
    public void Describe_APathThatCannotBeOpened_IsBusy()
    {
        Directory.CreateDirectory(DbPath);

        Assert.Equal(new LibraryProblem(LibraryProblemKind.Busy, null), ProblemOpening(new LibraryDatabase(DbPath)));
    }

    // A downgraded app must not read or write tables whose meaning it doesn't know.
    [Fact]
    public void Open_ADatabaseFromANewerVersion_IsRefused_AndNamesTheBackupOfThisVersion()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            connection.Execute("PRAGMA user_version = 35");
        }

        SqliteConnection.ClearAllPools();
        var db = new LibraryDatabase(DbPath);

        var e = Assert.Throws<LibraryNewerException>(() => db.Open().Dispose());

        Assert.Equal((35, 34), (e.Found, e.Supported));
        Assert.Equal(new LibraryProblem(LibraryProblemKind.NewerThanApp, null), db.Describe(e));

        File.WriteAllText(Path.Combine(_dir, "library.v34.bak"), "");
        Assert.Equal(new LibraryProblem(LibraryProblemKind.NewerThanApp, Path.Combine(_dir, "library.v34.bak")), db.Describe(e));
    }

    [Fact]
    public void Describe_AnUpgradeStepThatFails_IsUpgradeFailed_NamesItsBackup_AndLeavesTheFileAsItWas()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            // Version 19 with version 20's column already there: the step that adds it fails.
            connection.Execute("PRAGMA user_version = 19");
        }

        SqliteConnection.ClearAllPools();
        var db = new LibraryDatabase(DbPath);

        Assert.Equal(new LibraryProblem(LibraryProblemKind.UpgradeFailed, Path.Combine(_dir, "library.v19.bak")), ProblemOpening(db));

        SqliteConnection.ClearAllPools();
        using var raw = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        raw.Open();
        Assert.Equal(19, raw.ExecuteScalar<int>("PRAGMA user_version"));
    }

    [Fact]
    public void Describe_ABackupThatCannotBeWritten_IsBackupFailed()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            SchemaV21Tests.DowngradeToV20(connection);
        }

        SqliteConnection.ClearAllPools();
        Directory.CreateDirectory(Path.Combine(_dir, "library.v20.bak.tmp")); // where the copy is written first

        Assert.Equal(new LibraryProblem(LibraryProblemKind.BackupFailed, null), ProblemOpening(new LibraryDatabase(DbPath)));
    }
}
