using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Accounts;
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

    // Sam's list, beside the owner's.
    private WatchlistStore Sams()
    {
        Execute("INSERT INTO users(id, name, role, created_at) VALUES (2, 'Sam', 'viewer', '2026-01-01')");
        return new WatchlistStore(_db, userId: 2);
    }

    [Fact]
    public void ATitleTwoAccountsSaved_StaysOnEachList_UntilThatAccountRemovesIt()
    {
        var id = Saved();
        var sams = Sams();
        Assert.False(sams.Contains(Dune.TmdbId, TitleKind.Movie));
        Assert.Null(sams.Remove(Dune.TmdbId, TitleKind.Movie));
        Assert.True(_watchlist.Contains(Dune.TmdbId, TitleKind.Movie));

        sams.Add(Dune);
        _watchlist.Remove(Dune.TmdbId, TitleKind.Movie);
        Assert.True(Stored(id));
        Assert.Empty(_watchlist.All());
        Assert.Single(sams.All());

        sams.Remove(Dune.TmdbId, TitleKind.Movie);
        Assert.False(Stored(id));
    }

    [Fact]
    public void AnotherAccountsRemoval_LeavesTheOwnersCollections_AndItsRestoreCannotAddToThem()
    {
        var id = Saved();
        Execute("INSERT INTO collections(id, name, user_id) VALUES (1, 'Picks', 1)");
        Execute("INSERT INTO collection_titles(collection_id, title_id, position) VALUES (1, @id, 0)", new { id });
        var sams = Sams();
        sams.Add(Dune);

        Assert.Empty(sams.Remove(Dune.TmdbId, TitleKind.Movie)!.Collections);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM collection_titles"));

        Execute("DELETE FROM collection_titles");
        sams.Restore(Dune, new RemovedPlaces(DateTime.UtcNow, [(1, 0)]));
        Assert.Single(sams.All());
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM collection_titles"));
    }

    [Fact]
    public void AnotherAccountsSave_WritesNothingToATitleThatIsHere()
    {
        var id = _titles.Upsert(Dune);
        Link(AddFile(), id);

        Sams().Add(Dune with { Name = "Dune: Part One", PosterPath = null });

        Assert.Equal(("Dune", "/dune.jpg"), (_titles.Get(id)!.Name, _titles.Get(id)!.PosterPath));
    }

    [Fact]
    public void RemovingAnAccount_ForgetsTheTitlesOnlyItSaved()
    {
        var shared = Saved();
        var sams = Sams();
        sams.Add(Dune);
        sams.Add(Dune with { TmdbId = 1, Name = "Only Sam's" });
        var own = _titles.ByTmdb(1, TitleKind.Movie)!.Id;

        new AccountStore(_db).Remove(2);

        Assert.False(Stored(own));
        Assert.True(Stored(shared));
        Assert.Single(_watchlist.All());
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
