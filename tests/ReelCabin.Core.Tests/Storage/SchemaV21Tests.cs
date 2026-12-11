using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV21Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v20 file looked like: no title_tracks table.</summary>
    internal static void DowngradeToV20(SqliteConnection connection)
    {
        SchemaV22Tests.DowngradeToV21(connection);
        connection.Execute(
            """
            DROP TABLE title_tracks;
            PRAGMA user_version = 20;
            """);
    }

    private void MakeV20File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV20(connection);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void SchemaV21_Upgrade_AddsTitleTracks_AndLeavesABackup()
    {
        MakeV20File();

        using var connection = new LibraryDatabase(DbPath).Open();
        Assert.Equal(23, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM title_tracks"));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v20.bak")));
    }

    [Fact]
    public void Upgrade_DeletesTheCopiesFromEarlierUpgrades_ButKeepsALibrarySetAside()
    {
        MakeV20File();
        foreach (var version in new[] { 3, 9, 19 }) File.WriteAllText(Path.Combine(_dir, $"library.v{version}.bak"), "");

        using (new LibraryDatabase(DbPath).Open())
        {
        }

        Assert.True(File.Exists(Path.Combine(_dir, "library.v20.bak")));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v3.bak")));
        Assert.True(File.Exists(Path.Combine(_dir, "library.v9.bak")));
        Assert.False(File.Exists(Path.Combine(_dir, "library.v19.bak")));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV20File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
