using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV25Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData("Owner", null, "Admin")]
    [InlineData("Anna", null, "Anna")]
    [InlineData("Owner", "admin", "Owner")]
    public void SchemaV25_Upgrade_RenamesOnlyTheDefaultName_WhenItIsFree(string name, string? viewer, string expected)
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            connection.Execute("UPDATE users SET name = @name WHERE id = 1", new { name });
            if (viewer is not null)
                connection.Execute("INSERT INTO users(name, role, created_at) VALUES (@viewer, 'viewer', '2026-01-01')", new { viewer });
            SchemaV26Tests.DowngradeToV25(connection);
            connection.Execute("PRAGMA user_version = 24");
        }

        SqliteConnection.ClearAllPools();

        using var upgraded = new LibraryDatabase(DbPath).Open();
        Assert.Equal(26, upgraded.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(expected, upgraded.ExecuteScalar<string>("SELECT name FROM users WHERE id = 1"));
    }
}
