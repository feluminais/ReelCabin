using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

/// <summary>Which titles the database keeps: saved, archived, in the library, or with watch history.</summary>
public sealed class TitleKeepTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly WatchlistStore _watchlist;

    public TitleKeepTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db);
        _watchlist = new WatchlistStore(_db);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static TitleDetails Dune => new(438631, TitleKind.Movie, "Dune", 2021, null, "Spice.", 7.8, "/dune.jpg", 155, []);

    private void Execute(string sql, object? args = null)
    {
        using var connection = _db.Open();
        connection.Execute(sql, args);
    }

    private T Scalar<T>(string sql, object? args = null)
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<T>(sql, args)!;
    }

    private bool Stored(int titleId) => Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @titleId", new { titleId }) == 1;

    private int AddFile(string name = "a.mkv")
    {
        Execute("INSERT OR IGNORE INTO folders(id, path, added_at) VALUES (1, 'X:\\Media', '2026-01-01')");
        return Scalar<int>(
            "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, parsed_json) VALUES (1, @name, 1, 1, '2026-01-01', '{}') RETURNING id",
            new { name });
    }

    private void Link(int fileId, int titleId) =>
        Execute("INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@fileId, @titleId, 1, 'auto')", new { fileId, titleId });

    private int Saved()
    {
        _watchlist.Add(Dune);
        return _titles.ByTmdb(Dune.TmdbId, TitleKind.Movie)!.Id;
    }

    [Fact]
    public void Saving_WritesTheTitleRow_FromItsDetails()
    {
        _watchlist.Add(Dune);

        var row = _titles.ByTmdb(Dune.TmdbId, TitleKind.Movie);
        Assert.Equal(("Dune", 2021, "/dune.jpg"), (row!.Name, row.Year, row.PosterPath));
        Assert.True(_watchlist.Contains(Dune.TmdbId, TitleKind.Movie));
        Assert.Null(_titles.LibraryId(Dune.TmdbId, TitleKind.Movie)); // saved, not in the library
    }

    [Fact]
    public void RemovingASavedTitle_DeletesItsRow()
    {
        var id = Saved();

        _watchlist.Remove(Dune.TmdbId, TitleKind.Movie);

        Assert.False(Stored(id));
        Assert.False(_watchlist.Contains(Dune.TmdbId, TitleKind.Movie));
    }

    [Fact]
    public void RemovingASavedTitle_KeepsItsRow_WhenItHasAFile()
    {
        var id = Saved();
        Link(AddFile(), id);

        _watchlist.Remove(Dune.TmdbId, TitleKind.Movie);

        Assert.True(Stored(id));
        Assert.Equal(id, _titles.LibraryId(Dune.TmdbId, TitleKind.Movie));
    }

    [Fact]
    public void RemovingASavedTitle_KeepsItsRow_WhenItHasWatchHistory()
    {
        var id = Saved();
        Execute("INSERT INTO title_watched(user_id, title_id, watched_at) VALUES (1, @id, '2026-01-01T00:00:00.0000000Z')", new { id });

        _watchlist.Remove(Dune.TmdbId, TitleKind.Movie);

        Assert.True(Stored(id));
    }

    [Fact]
    public void RemovingASavedShow_KeepsItsRow_WhenAnEpisodeWasWatched()
    {
        _watchlist.Add(new TitleDetails(1399, TitleKind.Show, "Thrones", 2011, 2019, null, null, null, 60, [1]));
        var id = _titles.ByTmdb(1399, TitleKind.Show)!.Id;
        Execute(
            """
            INSERT INTO episodes(id, title_id, season, number) VALUES (5, @id, 1, 1);
            INSERT INTO episode_watched(user_id, episode_id, watched_at) VALUES (1, 5, '2026-01-01T00:00:00.0000000Z');
            """, new { id });

        _watchlist.Remove(1399, TitleKind.Show);

        Assert.True(Stored(id));
    }

    [Fact]
    public void RemovingASavedTitle_KeepsItsRow_WhenArchived()
    {
        var id = Saved();
        Execute("UPDATE titles SET archived_at = '2026-01-01T00:00:00.0000000Z' WHERE id = @id", new { id });

        _watchlist.Remove(Dune.TmdbId, TitleKind.Movie);

        Assert.True(Stored(id));
    }

    [Fact]
    public void AFileMatchedToAnArchivedTitle_BringsItBack()
    {
        var id = Saved();
        Execute("UPDATE titles SET archived_at = '2026-01-01T00:00:00.0000000Z' WHERE id = @id", new { id });
        Assert.Null(_titles.LibraryId(Dune.TmdbId, TitleKind.Movie));

        Assert.True(new MatchStore(_db).SetMatch(AddFile(), id, [], 1.0, "auto"));

        Assert.Null(Scalar<string?>("SELECT archived_at FROM titles WHERE id = @id", new { id }));
        Assert.Equal(id, _titles.LibraryId(Dune.TmdbId, TitleKind.Movie));
    }

    [Fact]
    public void TheProvisionalSweep_KeepsAProvisionalTitleWithWatchHistory()
    {
        var watched = _titles.UpsertProvisional("Home video", TitleKind.Movie, null);
        var plain = _titles.UpsertProvisional("Clip", TitleKind.Movie, null);
        Execute("INSERT INTO title_watched(user_id, title_id, watched_at) VALUES (1, @watched, '2026-01-01T00:00:00.0000000Z')", new { watched });

        _titles.DeleteUnkeptProvisional();

        Assert.Equal((true, false), (Stored(watched), Stored(plain)));
    }
}
