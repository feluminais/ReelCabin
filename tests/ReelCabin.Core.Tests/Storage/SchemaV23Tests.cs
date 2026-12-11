using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV23Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SchemaV23_Upgrade_ForgetsTagsWithNamesOutsideAscii_AndKeepsTheRest()
    {
        var plain = FileTagsJson.Serialize(new() { Title = "Heat" });
        // "Клаус" as the app read it: UTF-8 in the Windows code page.
        var garbled = FileTagsJson.Serialize(new() { Title = "ÐšÐ»Ð°ÑƒÑ" });
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
            foreach (var (name, tags) in new[] { ("plain.mkv", plain), ("garbled.mkv", garbled) })
            {
                connection.Execute(
                    "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status, tags) " +
                    "VALUES (1, @name, 1, 1, '2026-01-01', 0, '{}', 'matched', @tags)", new { name, tags });
            }

            SchemaV24Tests.DowngradeToV23(connection);
            connection.Execute("PRAGMA user_version = 22");
        }

        SqliteConnection.ClearAllPools();

        using var upgraded = new LibraryDatabase(DbPath).Open();
        Assert.Equal(25, upgraded.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(plain, upgraded.ExecuteScalar<string?>("SELECT tags FROM files WHERE rel_path = 'plain.mkv'"));
        Assert.Null(upgraded.ExecuteScalar<string?>("SELECT tags FROM files WHERE rel_path = 'garbled.mkv'"));
    }
}
