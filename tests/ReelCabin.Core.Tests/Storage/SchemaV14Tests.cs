using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV14Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private void MakeV13File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            SchemaV17Tests.DowngradeToV16(connection);
            connection.Execute(
                """
                ALTER TABLE collections DROP COLUMN poster_path;
                DROP TABLE title_ids;
                DROP TABLE source_answers;
                ALTER TABLE file_episodes DROP COLUMN part; PRAGMA user_version = 13;
                """);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV13Database_Migrates_WithBothTablesEmpty_AndLeavesABackup()
    {
        MakeV13File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM title_ids"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM source_answers"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v13.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV13File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
