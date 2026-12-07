using Dapper;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV18Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v17 file looked like: no download switch.</summary>
    internal static void DowngradeToV17(SqliteConnection connection)
    {
        SchemaV19Tests.DowngradeToV18(connection);
        connection.Execute(
            """
            ALTER TABLE users DROP COLUMN can_download;
            PRAGMA user_version = 17;
            """);
    }

    private void MakeV17File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV17(connection);
            connection.Execute(
                """
                INSERT INTO users(name, role, disabled, all_folders, created_at)
                VALUES ('Anna', 'viewer', 0, 1, '2026-01-01T00:00:00.000Z'), ('Sam', 'viewer', 1, 0, '2026-01-02T00:00:00.000Z');
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void SchemaV18_UpgradeKeepsAccounts_WithDownloadsOn()
    {
        MakeV17File();

        var accounts = new AccountStore(new LibraryDatabase(DbPath)).All();

        Assert.Equal(["Owner", "Anna", "Sam"], accounts.Select(a => a.Name));
        Assert.All(accounts, account => Assert.True(account.CanDownload));
        Assert.True(accounts.Single(a => a.Name == "Sam").Disabled);
        using var connection = new LibraryDatabase(DbPath).Open();
        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v17.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV17File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
