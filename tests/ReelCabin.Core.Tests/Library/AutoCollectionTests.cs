using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Library;

/// <summary>Collections that keep a filter: what matches it is in them, and what was added or taken out by hand stays that way.</summary>
public sealed class AutoCollectionTests : IDisposable
{
    private static readonly TitleFilter Comedies = new(Genre: "Comedy");

    private readonly TempLibrary _lib = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-auto-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;

    public AutoCollectionTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
        _library = new LocalLibrary(_db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each movie is added a minute after the one before it, so the last one is the newest.
    private async Task<int> Movie(string name, int tmdbId, string genre = "Comedy", int imdbVotes = 0)
    {
        var details = new TitleDetails(
            tmdbId, TitleKind.Movie, name, 2000, null, "About.", 7.0, $"/p{tmdbId}.jpg", 100, [], ImdbVotes: imdbVotes,
            Facts: new TitleFacts([genre], [], []));
        var id = _titles.Upsert(details);
        new MetadataCacheStore(_db).PutTitle(CacheScope.Library, details, _clock.GetUtcNow(), null); // where the votes are read from
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Link($"{name}.mkv", id);
        return id;
    }

    private async Task<int> Link(string relPath, int titleId)
    {
        _lib.File(relPath, 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var file = _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath).Id;
        Assert.True(_matches.SetMatch(file, titleId, [], 1.0, "auto"));
        return file;
    }

    private int Auto(TitleFilter? filter = null, params int[] byHand) => _library.CreateCollection("Auto", byHand, filter ?? Comedies);

    private CollectionView Only(bool includeHidden = false) => Assert.Single(_library.Collections(includeHidden));

    private string[] Names() => Only().Titles.Select(t => t.Name).ToArray();

    private LocalLibrary Network(int userId, params int[] folders) =>
        _library.ForViewer(new Viewer(userId, folders.Length == 0 ? null : folders.ToHashSet(), OverNetwork: true));

    [Fact]
    public async Task HoldsWhatMatches_NewestFirst_AndWhatArrivesLater()
    {
        await Movie("Airplane", 1);
        await Movie("Heat", 2, "Crime");
        await Movie("Clue", 3);
        Auto();

        Assert.Equal(["Clue", "Airplane"], Names());
        Assert.Equal(Comedies.ToJson(), Only().Filter!.ToJson());

        await Movie("Hot Fuzz", 4);
        Assert.Equal(["Hot Fuzz", "Clue", "Airplane"], Names());
    }

    [Fact]
    public async Task WatchedState_TakesATitleOutAndPutsItBack()
    {
        var airplane = await Movie("Airplane", 1);
        Auto(Comedies with { Seen = WatchState.Unwatched });

        _library.MarkWatched([airplane], [], true);
        Assert.Empty(Names());

        _library.MarkWatched([airplane], [], false);
        Assert.Equal(["Airplane"], Names());
    }

    [Fact]
    public async Task Votes_ArePartOfTheFilter()
    {
        await Movie("Airplane", 1, imdbVotes: 5_000);
        await Movie("Clue", 2, imdbVotes: 50);

        Auto(Comedies with { Votes = new VoteRange(1_000, null, RatingSource.Imdb) });

        Assert.Equal(["Airplane"], Names());
    }

    [Fact]
    public async Task SavedArchivedAndHiddenTitles_DoNotMatch()
    {
        var airplane = await Movie("Airplane", 1);
        var clue = await Movie("Clue", 2);
        new WatchlistStore(_db, _clock).Add(new TitleDetails(9, TitleKind.Movie, "Saved", 2020, null, null, null, null, null, [], Facts: new TitleFacts(["Comedy"], [], [])));
        Auto();

        _library.MoveToArchive([airplane]);
        Assert.Equal(["Clue"], Names());
        Assert.Empty(Only().Saved);

        _library.SetTitlesHidden([clue], true);
        Assert.Empty(Names());
        Assert.True(Assert.Single(Only(includeHidden: true).Titles).Hidden);
    }

    [Fact]
    public async Task ATitleAddedByHand_Stays_WhateverTheFilterSays()
    {
        await Movie("Airplane", 1);
        var heat = await Movie("Heat", 2, "Crime");
        var id = Auto();

        _library.AddToCollection(id, [heat]);
        Assert.Equal(["Heat", "Airplane"], Names()); // it has a place, and nobody moved the other

        _library.SetCollectionFilter(id, new TitleFilter(Genre: "Horror"));
        Assert.Equal(["Heat"], Names());
    }

    [Fact]
    public async Task ATitleTakenOut_StaysOut_UntilItIsAddedAgain()
    {
        var airplane = await Movie("Airplane", 1);
        await Movie("Clue", 2);
        var id = Auto();

        _library.RemoveFromCollection(id, [airplane]);
        Assert.Equal(["Clue"], Names());

        _library.SetCollectionFilter(id, Comedies with { Kind = TitleKind.Movie });
        _library.SetCollectionFilter(id, null);
        _library.SetCollectionFilter(id, Comedies);
        Assert.Equal(["Clue"], Names());

        _library.AddToCollection(id, [airplane]);
        Assert.Equal(["Clue", "Airplane"], Names());

        // It is back as a match, not as a title added by hand.
        _library.SetCollectionFilter(id, null);
        Assert.Empty(Names());
    }

    [Fact]
    public async Task UndoOfAnAddedTitle_LeavesNoMark()
    {
        var heat = await Movie("Heat", 1, "Crime");
        var id = Auto();

        _library.AddToCollection(id, [heat]);
        _library.RemoveFromCollection(id, [heat]);
        _library.SetCollectionFilter(id, new TitleFilter(Genre: "Crime"));

        Assert.Equal(["Heat"], Names());
    }

    [Fact]
    public async Task ADraggedOrder_IsKept_WithNewMatchesAtTheEnd_AndUndoPutsATitleBackInItsPlace()
    {
        var airplane = await Movie("Airplane", 1);
        var clue = await Movie("Clue", 2);
        var heat = await Movie("Heat", 3, "Crime");
        var id = Auto(byHand: heat);

        _library.ReorderCollection(id, [airplane, heat, clue]);
        await Movie("Hot Fuzz", 4);
        Assert.Equal(["Airplane", "Heat", "Clue", "Hot Fuzz"], Names());

        _library.RemoveFromCollection(id, [airplane]);
        _library.AddToCollection(id, [airplane]);
        Assert.Equal(["Airplane", "Heat", "Clue", "Hot Fuzz"], Names());

        // A title added by hand goes after everything that has a place.
        var ronin = await Movie("Ronin", 5, "Crime");
        _library.AddToCollection(id, [ronin]);
        Assert.Equal(["Airplane", "Heat", "Clue", "Ronin", "Hot Fuzz"], Names());
    }

    [Fact]
    public async Task ClearingTheFilter_KeepsTheTitlesAddedByHand()
    {
        await Movie("Airplane", 1);
        var heat = await Movie("Heat", 2, "Crime");
        var id = Auto(byHand: heat);

        _library.SetCollectionFilter(id, new TitleFilter(Text: " "));

        Assert.Equal(["Heat"], Names());
        Assert.Null(Only().Filter);
    }

    [Fact]
    public async Task AFilterChange_CountsAsAChange_AndTheSameFilterDoesNot()
    {
        await Movie("Airplane", 1);
        var id = _library.CreateCollection("Funny", []);
        var before = Only().Revision;

        _library.SetCollectionFilter(id, Comedies);
        var after = Only().Revision;
        _library.SetCollectionFilter(id, new TitleFilter(Genre: "Comedy"));

        Assert.Equal((before + 1, before + 1), (after, Only().Revision));
        Assert.Throws<CollectionChangedException>(() => _library.DeleteCollection(id, before));
        Assert.Throws<ArgumentException>(() => _library.SetCollectionFilter(99, Comedies));
    }

    [Fact]
    public async Task TakingOutWhatIsOutAlready_ChangesNothing()
    {
        var airplane = await Movie("Airplane", 1);
        var id = Auto();
        _library.RemoveFromCollection(id, [airplane]);
        var revision = Only().Revision;

        _library.RemoveFromCollection(id, [airplane]);

        Assert.Equal(revision, Only().Revision);
    }

    [Fact]
    public async Task AMatch_DoesNotKeepATitleWithoutFiles()
    {
        var airplane = await Movie("Airplane", 1);
        var clue = await Movie("Clue", 2);
        var id = Auto();
        _library.ReorderCollection(id, [airplane, clue]);

        using (var connection = _db.Open())
        {
            connection.Execute("DELETE FROM files WHERE id IN (SELECT file_id FROM file_titles WHERE title_id = @airplane)", new { airplane });
            using var transaction = connection.BeginTransaction();
            TitleStore.DeleteUnkept(connection, transaction, [airplane]);
            transaction.Commit();
            Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM titles WHERE id = @airplane", new { airplane }));
        }

        Assert.Equal(["Clue"], Names());
    }

    [Fact]
    public async Task AFileIdentifiedAsAnotherTitle_StaysOut()
    {
        var before = _titles.Upsert(new TitleDetails(1, TitleKind.Movie, "Airplane", 2000, null, null, null, null, null, [], Facts: new TitleFacts(["Comedy"], [], [])));
        var file = await Link("Airplane.mkv", before);
        var id = Auto();
        _library.RemoveFromCollection(id, [before]);

        var after = _titles.Upsert(new TitleDetails(2, TitleKind.Movie, "Airplane II", 2000, null, null, null, null, null, [], Facts: new TitleFacts(["Comedy"], [], [])));
        Assert.True(_matches.SetMatch(file, after, [], 1.0, "user"));

        Assert.Empty(Names());
    }

    [Fact]
    public async Task AFilterThatCannotBeRead_IsOff_AndIsKept()
    {
        await Movie("Airplane", 1);
        Auto();
        using var connection = _db.Open();
        connection.Execute("""UPDATE collections SET filter = '{"runtime":"UpTo45"}'""");

        Assert.Null(Only().Filter);
        Assert.Empty(Names());
        Assert.Contains("UpTo45", connection.ExecuteScalar<string>("SELECT filter FROM collections"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachAccount_MatchesWhatItCanReach_ByItsOwnWatchedState()
    {
        var airplane = await Movie("Airplane", 1);
        int sam;
        using (var connection = _db.Open())
            sam = connection.ExecuteScalar<int>("INSERT INTO users(name, role, created_at) VALUES ('Sam', 'viewer', '2026-01-01') RETURNING id");
        _library.MarkWatched([airplane], [], true);

        var sams = Network(sam, _folder.Id);
        sams.CreateCollection("To watch", [], new TitleFilter(Seen: WatchState.Unwatched));
        Assert.Equal("Airplane", Assert.Single(Assert.Single(sams.Collections(false)).Titles).Name);

        Assert.Empty(Assert.Single(Network(sam, _folder.Id + 1).Collections(false)).Titles);
    }
}
