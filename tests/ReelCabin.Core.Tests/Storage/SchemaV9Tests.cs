using Dapper;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV9Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    private string BackupPath => Path.Combine(_dir, "library.v8.bak");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Turns an open current-schema database into what a v8 file looked like: no episode ratings typed by the user.</summary>
    internal static void DowngradeToV8(SqliteConnection connection)
    {
        SchemaV10Tests.DowngradeToV9(connection);
        connection.Execute(
            """
            DROP TABLE IF EXISTS episode_ratings;
            PRAGMA user_version = 8;
            """);
    }

    private void MakeV8File()
    {
        using (var connection = new LibraryDatabase(DbPath).Open())
        {
            DowngradeToV8(connection);
            connection.Execute("INSERT INTO titles(tmdb_id, kind, name, rating, tmdb_rating) VALUES (1399, 'show', 'Dark', 8.4, 8.4)");
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void AV8Database_MigratesKeepingItsRows_AndLeavesABackup()
    {
        MakeV8File();

        using var connection = new LibraryDatabase(DbPath).Open();

        Assert.Equal(21, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(("Dark", 8.4), connection.QuerySingle<(string, double)>("SELECT name, tmdb_rating FROM titles"));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM episode_ratings"));
        Assert.True(File.Exists(BackupPath));
    }

    [Fact]
    public void AMigratedFile_StoresOneRatingPerEpisodeAndSource_BetweenZeroAndTen()
    {
        MakeV8File();
        var db = new LibraryDatabase(DbPath);
        using var connection = db.Open();

        connection.Execute("INSERT INTO episode_ratings(show_id, season, episode, source, rating) VALUES (1399, 1, 1, 0, 9.5), (1399, 1, 1, 1, 8)");

        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM episode_ratings"));
        Assert.Throws<SqliteException>(() => connection.Execute(
            "INSERT INTO episode_ratings(show_id, season, episode, source, rating) VALUES (1399, 1, 1, 0, 7)"));
        Assert.Throws<SqliteException>(() => connection.Execute(
            "INSERT INTO episode_ratings(show_id, season, episode, source, rating) VALUES (1399, 1, 2, 0, 10.5)"));
    }

    [Fact]
    public void MigratedFile_HasTheSameSchema_AsANewDatabase()
    {
        MakeV8File();

        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
