using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV4Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    private string BackupPath => Path.Combine(_dir, "library.v19.bak");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private void MakeV19File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:/Media', 1, '2026-01-01')");
            for (var i = 1; i <= 3; i++)
            {
                connection.Execute(
                    "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
                    "VALUES (1, @name, 1, 1, '2026-01-01', 0, '{}', 'matched')", new { name = $"{i}.mkv" });
            }

            connection.Execute("INSERT INTO progress(user_id, file_id, position_s) VALUES (1, 1, 10.5), (1, 2, 0), (1, 3, 55)");
            SchemaV20Tests.DowngradeToV19(connection);
        }

        SqliteConnection.ClearAllPools();
    }

    // Tables, columns, keys and indexes, whichever way the text was laid out.
    internal static List<string> ShapeOf(string path)
    {
        using var connection = new LibraryDatabase(path).Open();
        return connection
            .Query<(string Type, string Name, string? Sql)>("SELECT type, name, sql FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'")
            .Select(row => $"{row.Type} {row.Name}: {Normalised(row.Sql)}")
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string Normalised(string? sql)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(sql ?? "", "--[^\n]*", "");
        text = text.Replace("IF NOT EXISTS", "", StringComparison.OrdinalIgnoreCase).Replace("\"", "", StringComparison.Ordinal);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s*([(),])\s*", "$1").Trim().ToUpperInvariant();
    }

    [Fact]
    public void NewDatabase_HasOwnerRow()
    {
        using var connection = new LibraryDatabase(DbPath).Open();

        var owner = connection.QuerySingle<(long Id, string Role, string? PasswordHash, long AllFolders, long Disabled)>(
            "SELECT id, role, password_hash, all_folders, disabled FROM users");

        Assert.Equal(1, LibraryDatabase.OwnerId);
        Assert.Equal((LibraryDatabase.OwnerId, "owner", null, 1L, 0L), owner);
        Assert.Equal(34, connection.ExecuteScalar<int>("PRAGMA user_version"));
    }

    [Fact]
    public void V19Database_LeavesBackup()
    {
        MakeV19File();

        new LibraryDatabase(DbPath).Open().Dispose();

        Assert.True(File.Exists(BackupPath));
        Assert.False(File.Exists(BackupPath + ".tmp"));
        using (var backup = new SqliteConnection($"Data Source={BackupPath};Pooling=False"))
        {
            backup.Open();
            Assert.Equal(19, backup.ExecuteScalar<int>("PRAGMA user_version"));
            Assert.Equal(3, backup.ExecuteScalar<int>("SELECT COUNT(*) FROM progress"));
        }

        // A later open must keep the first backup, not copy the migrated file over it.
        var first = File.ReadAllBytes(BackupPath);
        SqliteConnection.ClearAllPools();
        new LibraryDatabase(DbPath).Open().Dispose();
        Assert.Equal(first, File.ReadAllBytes(BackupPath));
    }

    [Fact]
    public void V19Database_BackupHoldsWalOnlyCommit()
    {
        MakeV19File();
        // Pooling off, so closing it does not leave the WAL folded in. This connection stays open through the migration.
        using var writer = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        writer.Open();
        writer.Execute("PRAGMA journal_mode = WAL");
        writer.Execute("UPDATE progress SET position_s = 99 WHERE file_id = 3");
        Assert.True(new FileInfo(DbPath + "-wal").Length > 0, "the commit should still be in the WAL");

        new LibraryDatabase(DbPath).Open().Dispose();

        using var backup = new SqliteConnection($"Data Source={BackupPath};Pooling=False");
        backup.Open();
        Assert.Equal(19, backup.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(99.0, backup.ExecuteScalar<double>("SELECT position_s FROM progress WHERE file_id = 3"));
    }

    [Fact]
    public void V19Database_LeftoverTmp_StillBacksUp()
    {
        MakeV19File();
        File.WriteAllText(BackupPath + ".tmp", "half a copy");

        new LibraryDatabase(DbPath).Open().Dispose();

        Assert.False(File.Exists(BackupPath + ".tmp"));
        using var backup = new SqliteConnection($"Data Source={BackupPath};Pooling=False");
        backup.Open();
        Assert.Equal(19, backup.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(3, backup.ExecuteScalar<int>("SELECT COUNT(*) FROM progress"));
    }

    [Theory]
    [InlineData(7)] // the 0.2 test release
    [InlineData(18)] // the last build before 0.3
    public void AFileOlderThanTheFirstRelease_IsSetAside_AndANewLibraryStarts(int version)
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:/Media', 1, '2026-01-01')");
            connection.Execute($"PRAGMA user_version = {version}");
        }

        SqliteConnection.ClearAllPools();
        var db = new LibraryDatabase(DbPath);
        using (var connection = db.Open())
        {
            Assert.Equal(34, connection.ExecuteScalar<int>("PRAGMA user_version"));
            Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM folders"));
        }

        var kept = Path.Combine(_dir, $"library.v{version}.bak");
        Assert.Equal(kept, db.SetAside);
        using var old = new SqliteConnection($"Data Source={kept};Pooling=False");
        old.Open();
        Assert.Equal(version, old.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(1, old.ExecuteScalar<int>("SELECT COUNT(*) FROM folders"));
    }

    [Fact]
    public void NewDatabase_LeavesNoBackup()
    {
        new LibraryDatabase(DbPath).Open().Dispose();

        Assert.False(File.Exists(BackupPath));
    }

    [Fact]
    public void V4_RemovingUserCascades()
    {
        using var connection = new LibraryDatabase(DbPath).Open();
        connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        connection.Execute(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (1, 'a.mkv', 1, 1, '2026-01-01', 0, '{}', 'matched')");
        connection.Execute("INSERT INTO titles(kind, name) VALUES ('show', 'Show')");
        connection.Execute("INSERT INTO users(name, role, created_at) VALUES ('Sam', 'viewer', '2026-01-01')");
        var viewer = connection.ExecuteScalar<long>("SELECT id FROM users WHERE name = 'sam'");
        connection.Execute(
            """
            INSERT INTO progress(user_id, file_id, position_s) VALUES (@viewer, 1, 5), (1, 1, 7);
            INSERT INTO recent_dismissed(user_id, title_id, added_at) VALUES (@viewer, 1, '2026-01-01'), (1, 1, '2026-01-01');
            INSERT INTO continue_dismissed(user_id, title_id, played_at) VALUES (@viewer, 1, '2026-01-01'), (1, 1, '2026-01-01');
            INSERT INTO user_folders(user_id, folder_id) VALUES (@viewer, 1);
            INSERT INTO devices(user_id, name, token_hash, created_at) VALUES (@viewer, 'PC', 'h', '2026-01-01');
            INSERT INTO invites(user_id, code_hash, created_at, expires_at) VALUES (@viewer, 'c', '2026-01-01', '2026-01-08');
            INSERT INTO sharing_log(at, user_id, kind, detail) VALUES ('2026-01-01', @viewer, 'sign-in', '');
            """, new { viewer });

        connection.Execute("DELETE FROM users WHERE id = @viewer", new { viewer });

        foreach (var table in new[] { "progress", "recent_dismissed", "continue_dismissed" })
        {
            Assert.Equal(1, connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table}"));
            Assert.Equal(1, connection.ExecuteScalar<int>($"SELECT user_id FROM {table}"));
        }

        foreach (var table in new[] { "user_folders", "devices", "invites" })
            Assert.Equal(0, connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table}"));

        // The log outlives the account it names.
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM sharing_log WHERE user_id IS NULL"));
    }

    [Fact]
    public void V4_ProgressKeyIsPerUser()
    {
        using var connection = new LibraryDatabase(DbPath).Open();
        connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        connection.Execute(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
            "VALUES (1, 'a.mkv', 1, 1, '2026-01-01', 0, '{}', 'matched')");
        connection.Execute("INSERT INTO users(name, role, created_at) VALUES ('Sam', 'viewer', '2026-01-01')");

        connection.Execute("INSERT INTO progress(user_id, file_id) VALUES (1, 1), (2, 1)");

        Assert.Throws<SqliteException>(() => connection.Execute("INSERT INTO progress(user_id, file_id) VALUES (1, 1)"));
    }

}
