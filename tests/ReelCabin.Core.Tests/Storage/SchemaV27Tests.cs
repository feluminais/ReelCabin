using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class SchemaV27Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Takes the tables of a new library back to what version 26 had.</summary>
    internal static void DowngradeToV26(SqliteConnection connection)
    {
        SchemaV28Tests.DowngradeToV27(connection);
        connection.Execute(
        """
        DROP TABLE numbering_cache;
        PRAGMA user_version = 26;
        """);
    }

    [Fact]
    public void SchemaV27_Upgrade_AddsAnEmptyNumberingCache_ThatKeepsAShowsNumbering()
    {
        using (var connection = new LibraryDatabase(DbPath).Open()) DowngradeToV26(connection);
        SqliteConnection.ClearAllPools();

        var upgraded = new LibraryDatabase(DbPath);
        using (var connection = upgraded.Open()) Assert.Equal(28, connection.ExecuteScalar<int>("PRAGMA user_version"));
        var store = new MetadataCacheStore(upgraded);
        Assert.Null(store.GetNumbering(30984));

        var numbering = new ShowNumbering(
            [new SeasonNames(2, ["Thousand-Year Blood War"])],
            [new EpisodeOrder("Split", 4, [new EpisodeOrderPart("Part 1", 1, [new EpisodeKey(2, 1)])])]);
        var at = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
        store.PutNumbering(30984, numbering, at);

        var stored = store.GetNumbering(30984)!.Value;
        Assert.Equal(at, stored.FetchedAt);
        Assert.Equal("Thousand-Year Blood War", stored.Numbering.Seasons.Single().Names.Single());
        Assert.Equal(new EpisodeKey(2, 1), stored.Numbering.Orders.Single().Parts.Single().Episodes.Single());
        Assert.Equal(SchemaV4Tests.ShapeOf(Path.Combine(_dir, "fresh.db")), SchemaV4Tests.ShapeOf(DbPath));
    }
}
