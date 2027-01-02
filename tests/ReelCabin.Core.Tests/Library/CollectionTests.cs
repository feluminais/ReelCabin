using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>Collections, the edits of several titles at once, chosen posters and what a card knows about its title.</summary>
public sealed class CollectionTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-collections-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly CustomPosters _posters;
    private readonly List<string> _recycled = [];
    private readonly LocalLibrary _library;
    private int _changed;

    public CollectionTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
        _posters = new CustomPosters(Path.Combine(_dir, "posters"));
        _library = new LocalLibrary(_db, _tmdb, Recycle, _clock, _ => DriveType.Fixed, posters: _posters);
        _library.Changed += () => _changed++;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private RecycleResult Recycle(string path)
    {
        _recycled.Add(path);
        return RecycleResult.Recycled;
    }

    private async Task<int> Movie(string name, int tmdbId)
    {
        var id = _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Movie, name, 2000, null, "About.", 7.0, $"/p{tmdbId}.jpg", 100, []));
        await Linked($"{name}.mkv", id);
        return id;
    }

    private async Task<int> Show(string name, int tmdbId, int episodes)
    {
        var id = _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Show, name, 2010, null, "About.", 8.0, $"/p{tmdbId}.jpg", 45, [1]));
        _titles.UpsertEpisodes(id, new SeasonDetails(
            1, Enumerable.Range(1, episodes).Select(n => new EpisodeDetails(1, n, $"{name} {n}", 45, null)).ToList()));
        for (var n = 1; n <= episodes; n++) await Linked($@"{name}\{name}.S01E{n:00}.mkv", id, (1, n));
        return id;
    }

    private async Task<int> Linked(string relPath, int titleId, params (int Season, int Number)[] episodes)
    {
        _lib.File(relPath, 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var file = File(relPath);
        Assert.True(_matches.SetMatch(file, titleId, _titles.EpisodeIds(titleId, episodes), 1.0, "auto"));
        return file;
    }

    private int File(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath).Id;

    private T Scalar<T>(string sql, object? args = null)
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<T>(sql, args)!;
    }

    private IReadOnlyList<CollectionView> Collections(bool includeHidden = false) => _library.Collections(includeHidden);

    // A title saved to the watchlist: a titles row with no file.
    private void Save(int tmdbId, TitleKind kind) =>
        new WatchlistStore(_db, _clock).Add(new TitleDetails(tmdbId, kind, $"Saved {tmdbId}", 2020, null, null, null, null, null, []));

    // A library title whose file row is gone, as Remove from library leaves it.
    private async Task<int> Gone(string name, int tmdbId)
    {
        var id = await Movie(name, tmdbId);
        using var connection = _db.Open();
        connection.Execute("DELETE FROM files WHERE id IN (SELECT file_id FROM file_titles WHERE title_id = @id)", new { id });
        return id;
    }

    private TitleCard Card(int titleId) =>
        _library.Titles(TitleKind.Movie, TitleSort.Name, true).Concat(_library.Titles(TitleKind.Show, TitleSort.Name, true))
            .Single(c => c.TitleId == titleId);

    // ---- Collections ----

    [Fact]
    public async Task TitleWhoseFilesNeedReview_IsInItsCollectionAgain_OnceReviewed()
    {
        var lost = await Show("Lost", 4607, 1);
        await Linked("Birthday.mkv", _titles.UpsertProvisional("Birthday", TitleKind.Movie, null));
        var birthday = _library.TitleOfFile(File("Birthday.mkv"))!.Value;
        _library.CreateCollection("Evenings", [lost, birthday]);
        using (var connection = _db.Open()) connection.Execute("UPDATE files SET status = 'review'");
        _library.NotifyChanged();

        // The show is a title without files for now. The other one is only the name of a file.
        var card = Assert.Single(Assert.Single(Collections()).Titles);
        Assert.Equal(("Lost", false), (card.Name, card.State!.OnDisk));
        Assert.Null(_titles.LibraryId(4607, TitleKind.Show));

        _library.LeaveUnmatched(File("Birthday.mkv"));
        _library.LeaveUnmatched(File(@"Lost\Lost.S01E01.mkv"));

        Assert.Equal(["Birthday", "Lost"], Assert.Single(Collections()).Titles.Select(c => c.Name).Order());
        Assert.Equal(lost, _titles.LibraryId(4607, TitleKind.Show));
    }

    [Fact]
    public async Task Create_HoldsMoviesAndShows_InTheOrderGiven()
    {
        var alien = await Movie("Alien", 1);
        var heat = await Movie("Heat", 2);
        var show = await Show("Arcane", 3, 2);

        var id = _library.CreateCollection("  Favourites ", [heat, alien, show]);

        var collection = Assert.Single(Collections());
        Assert.Equal((id, "Favourites"), (collection.Id, collection.Name));
        Assert.Equal(["Heat", "Alien", "Arcane"], collection.Titles.Select(t => t.Name)); // as they were given
        Assert.Empty(collection.Saved);
    }

    [Fact]
    public async Task Collections_AreListedAsMade_AndAReorderIsKept()
    {
        var a = await Movie("A", 1);
        var b = await Movie("B", 2);

        var zulu = _library.CreateCollection("Zulu", [a]);
        var alpha = _library.CreateCollection("The Alpha", [b]);
        Assert.Equal(["Zulu", "The Alpha"], Collections().Select(c => c.Name));

        var changes = 0;
        _library.Changed += () => changes++;
        _library.ReorderCollections([alpha, zulu]);

        Assert.Equal(["The Alpha", "Zulu"], Collections().Select(c => c.Name));
        Assert.Equal(1, changes);
        var third = _library.CreateCollection("Middle", []);
        Assert.Equal(third, Collections()[^1].Id); // a new one goes last
    }

    [Fact]
    public async Task TheTitlesOfACollection_KeepTheOrderGiven_AndWhatIsAddedGoesLast()
    {
        var alien = await Movie("Alien", 1);
        var heat = await Movie("Heat", 2);
        var ronin = await Movie("Ronin", 3);
        var id = _library.CreateCollection("Set", [alien, heat]);
        var other = _library.CreateCollection("Other", [alien, heat, ronin]);

        _library.ReorderCollection(id, [heat, alien]);
        _library.AddToCollection(id, [ronin]);

        Assert.Equal(["Heat", "Alien", "Ronin"], Collections().Single(c => c.Id == id).Titles.Select(t => t.Name));
        Assert.Equal(["Alien", "Heat", "Ronin"], Collections().Single(c => c.Id == other).Titles.Select(t => t.Name)); // its own order
        _library.RemoveFromCollection(id, [heat]);
        _library.AddToCollection(id, [heat]);
        Assert.Equal(["Alien", "Ronin", "Heat"], Collections().Single(c => c.Id == id).Titles.Select(t => t.Name));
    }

    [Fact]
    public async Task TitlesNeverPlacedInACollection_GoNewestFirst()
    {
        var alien = await Movie("Alien", 1);
        _clock.Advance(TimeSpan.FromDays(1));
        var heat = await Movie("Heat", 2);
        var id = _library.CreateCollection("Set", [alien, heat]);
        using (var connection = _db.Open()) connection.Execute("UPDATE collection_titles SET position = 0"); // as a v11 file has them

        Assert.Equal(["Heat", "Alien"], Collections().Single(c => c.Id == id).Titles.Select(t => t.Name));
    }

    // ---- The custom order of Movies and Shows ----

    [Fact]
    public async Task TheCustomOrder_StartsNewestFirst_AndKeepsTheOrderGiven()
    {
        var alien = await Movie("Alien", 1);
        _clock.Advance(TimeSpan.FromDays(1));
        var heat = await Movie("Heat", 2);
        _clock.Advance(TimeSpan.FromDays(1));
        var ronin = await Movie("Ronin", 3);
        string[] Names() => [.. _library.Titles(TitleKind.Movie, TitleSort.Custom, includeHidden: false).Select(c => c.Name)];
        Assert.Equal(["Ronin", "Heat", "Alien"], Names());

        var changes = _changed;
        _library.ReorderTitles([alien, ronin, heat]);

        Assert.Equal(["Alien", "Ronin", "Heat"], Names());
        Assert.Equal(changes + 1, _changed);
        Assert.Equal(["Alien", "Heat", "Ronin"], _library.Titles(TitleKind.Movie, TitleSort.Name, false).Select(c => c.Name)); // other sorts stay
        _clock.Advance(TimeSpan.FromDays(1));
        await Movie("Zodiac", 4);
        Assert.Equal(["Zodiac", "Alien", "Ronin", "Heat"], Names()); // a new title goes first
    }

    [Fact]
    public void TheWatchlistTitlesOfACollection_KeepTheirOrder()
    {
        var id = _library.CreateCollection("Set", []);
        Save(5, TitleKind.Movie);
        Save(3, TitleKind.Show);
        _library.AddSavedToCollection(id, 5, TitleKind.Movie);
        _library.AddSavedToCollection(id, 3, TitleKind.Show);
        Assert.Equal([new SavedRef(5, TitleKind.Movie), new SavedRef(3, TitleKind.Show)], Collections().Single().Saved);

        _library.ReorderSavedInCollection(id, [new SavedRef(3, TitleKind.Show), new SavedRef(5, TitleKind.Movie)]);

        Assert.Equal([new SavedRef(3, TitleKind.Show), new SavedRef(5, TitleKind.Movie)], Collections().Single().Saved);
    }

    [Fact]
    public async Task ATitle_CanBeInSeveralCollections()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        var first = _library.CreateCollection("First", [heat]);
        var second = _library.CreateCollection("Second", [alien]);

        _library.AddToCollection(second, [heat]);
        _library.AddToCollection(second, [heat]); // again changes nothing

        var all = Collections();
        Assert.Equal(["Heat"], all.Single(c => c.Id == first).Titles.Select(t => t.Name));
        Assert.Equal(["Alien", "Heat"], all.Single(c => c.Id == second).Titles.Select(t => t.Name));
    }

    [Fact]
    public async Task Remove_TakesATitleOutOfThatCollectionOnly_AndAnEmptyCollectionStays()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        var both = _library.CreateCollection("Both", [heat, alien]);
        var other = _library.CreateCollection("Other", [heat]);

        _library.RemoveFromCollection(both, [heat]);
        Assert.Equal(["Alien"], Collections().Single(c => c.Id == both).Titles.Select(t => t.Name));
        Assert.Equal(["Heat"], Collections().Single(c => c.Id == other).Titles.Select(t => t.Name));

        _library.RemoveFromCollection(both, [alien]);
        Assert.Empty(Collections().Single(c => c.Id == both).Titles);
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM collections"));
    }

    [Fact]
    public void ACollection_CanBeMadeEmpty()
    {
        var id = _library.CreateCollection("Later", []);

        var collection = Assert.Single(Collections());
        Assert.Equal((id, "Later", 0, 0), (collection.Id, collection.Name, collection.Titles.Count, collection.Saved.Count));
    }

    [Fact]
    public async Task AWatchlistTitle_IsListedApart_UntilItsFilesAreInTheLibrary()
    {
        var id = _library.CreateCollection("Later", []);
        Save(77, TitleKind.Movie);

        _library.AddSavedToCollection(id, 77, TitleKind.Movie);
        _library.AddSavedToCollection(id, 77, TitleKind.Movie); // again changes nothing

        var waiting = Assert.Single(Collections());
        Assert.Empty(waiting.Titles);
        Assert.Equal([new SavedRef(77, TitleKind.Movie)], waiting.Saved);

        var arrived = await Movie("Arrived", 77);

        var here = Assert.Single(Collections());
        Assert.Equal([arrived], here.Titles.Select(t => t.TitleId));
        Assert.Empty(here.Saved);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM collection_titles")); // one title, saved and then in the library

        _library.RemoveFromCollection(id, [arrived]); // out for good, not back to the watchlist's group
        Assert.Equal((0, 0), (Collections()[0].Titles.Count, Collections()[0].Saved.Count));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM collection_titles"));
    }

    [Fact]
    public void RemoveSaved_TakesAWatchlistTitleOut()
    {
        var id = _library.CreateCollection("Later", []);
        Save(77, TitleKind.Movie);
        Save(77, TitleKind.Show);
        _library.AddSavedToCollection(id, 77, TitleKind.Movie);
        _library.AddSavedToCollection(id, 77, TitleKind.Show);

        _library.RemoveSavedFromCollection(id, 77, TitleKind.Movie);

        Assert.Equal([new SavedRef(77, TitleKind.Show)], Assert.Single(Collections()).Saved);
    }

    [Fact]
    public async Task ATitleTakenOffTheWatchlist_LeavesItsCollections_UnlessTheLibraryHasIt()
    {
        var owned = await Movie("Owned", 5);
        var id = _library.CreateCollection("Later", []);
        Save(5, TitleKind.Movie);
        Save(77, TitleKind.Movie);
        _library.AddSavedToCollection(id, 5, TitleKind.Movie);
        _library.AddSavedToCollection(id, 77, TitleKind.Movie);
        var watchlist = new WatchlistStore(_db, _clock);

        watchlist.Remove(5, TitleKind.Movie);
        watchlist.Remove(77, TitleKind.Movie);

        var collection = Assert.Single(Collections());
        Assert.Equal([owned], collection.Titles.Select(t => t.TitleId));
        Assert.Empty(collection.Saved);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM collection_titles"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id = 77")); // nothing keeps it
    }

    [Fact]
    public async Task RenameAndDelete_ChangeOnlyTheDatabase()
    {
        var heat = await Movie("Heat", 1);
        var id = _library.CreateCollection("Crime", [heat]);

        _library.RenameCollection(id, " Heists ");
        Assert.Equal("Heists", Assert.Single(Collections()).Name);

        Save(77, TitleKind.Movie);
        _library.AddSavedToCollection(id, 77, TitleKind.Movie);
        _library.DeleteCollection(id);
        Assert.Empty(Collections());
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM collection_titles"));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id = 77")); // still saved
        Assert.NotNull(_library.Title(heat));
        Assert.True(System.IO.File.Exists(_lib.PathOf("Heat.mkv")));
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task EachCollectionEdit_RaisesChangedOnce()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        var changes = new List<int>();

        void Count(Action edit)
        {
            _changed = 0;
            edit();
            changes.Add(_changed);
        }

        var id = 0;
        Save(77, TitleKind.Movie);
        Count(() => id = _library.CreateCollection("One", [heat]));
        Count(() => _library.AddToCollection(id, [alien]));
        Count(() => _library.RenameCollection(id, "Two"));
        Count(() => _library.RemoveFromCollection(id, [heat, alien]));
        Count(() => _library.AddSavedToCollection(id, 77, TitleKind.Movie));
        Count(() => _library.RemoveSavedFromCollection(id, 77, TitleKind.Movie));
        Count(() => _library.DeleteCollection(id));

        Assert.Equal([1, 1, 1, 1, 1, 1, 1], changes);
    }

    [Fact]
    public void ACollectionName_TakesAHundredCharacters_AndNoMore()
    {
        var id = _library.CreateCollection(new string('a', CollectionStore.MaxNameLength), []);

        Assert.Throws<ArgumentException>(() => _library.CreateCollection(new string('b', CollectionStore.MaxNameLength + 1), []));
        Assert.Throws<ArgumentException>(() => _library.RenameCollection(id, new string('c', CollectionStore.MaxNameLength + 1)));

        Assert.Equal(new string('a', 100), Scalar<string>("SELECT name FROM collections"));
    }

    [Fact]
    public void TheLibrary_TakesAThousandCollections_AndNoMore()
    {
        var store = new CollectionStore(_db);
        for (var i = 0; i < CollectionStore.MaxCollections; i++) store.Create($"Shelf {i}", []);

        var refused = Assert.Throws<InvalidOperationException>(() => _library.CreateCollection("One more", []));

        Assert.Equal("There are 1,000 collections already. Delete one to make another.", refused.Message);
        Assert.Equal(1_000, Scalar<int>("SELECT COUNT(*) FROM collections"));
    }

    [Fact]
    public async Task AFailedEdit_LeavesNothingHalfDone()
    {
        var heat = await Movie("Heat", 1);

        Assert.Throws<ArgumentException>(() => _library.CreateCollection("  ", [heat]));
        Assert.Throws<ArgumentException>(() => _library.AddToCollection(999, [heat]));
        Assert.Throws<ArgumentException>(() => _library.AddSavedToCollection(999, 77, TitleKind.Movie));
        Assert.Throws<ArgumentException>(() => _library.RenameCollection(999, "No"));

        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM collections"));
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void ATitleThatIsNotInTheLibrary_IsSkipped()
    {
        var id = _library.CreateCollection("Empty", [999]);
        _library.AddToCollection(id, [998]);

        Assert.Empty(Assert.Single(Collections()).Titles);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM collection_titles"));
    }

    [Fact]
    public async Task HiddenTitles_AreLeftOutOfACollectionUnlessAskedFor()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        _library.CreateCollection("Both", [heat, alien]);

        _library.SetHidden(TargetKind.Title, heat, true);
        Assert.Single(Assert.Single(Collections()).Titles);
        Assert.Equal(2, Assert.Single(Collections(includeHidden: true)).Titles.Count);

        _library.SetHidden(TargetKind.Title, alien, true);
        Assert.Empty(Assert.Single(Collections()).Titles);
        Assert.Equal(2, Assert.Single(Collections(includeHidden: true)).Titles.Count);
    }

    [Fact]
    public async Task AnAccount_SeesAndChangesItsOwnCollectionsOnly()
    {
        var heat = await Movie("Heat", 1);
        var mine = _library.CreateCollection("Mine", [heat]);
        var sam = _library.ForViewer(new Viewer(Account("Sam"), null, OverNetwork: true));
        var theirs = sam.CreateCollection("Sam's", [heat]);

        Assert.Equal(theirs, Assert.Single(sam.Collections(true)).Id);
        Assert.Equal(mine, Assert.Single(Collections()).Id);
        Assert.Equal(mine, Assert.Single(_library.ForViewer(new Viewer(LibraryDatabase.OwnerId, null, OverNetwork: true)).Collections(true)).Id);

        Assert.Throws<ArgumentException>(() => sam.RenameCollection(mine, "Taken"));
        Assert.Throws<ArgumentException>(() => sam.AddToCollection(mine, [heat]));
        Assert.Throws<ArgumentException>(() => sam.RemoveFromCollection(mine, [heat]));
        Assert.Throws<ArgumentException>(() => sam.ReorderCollection(mine, [heat]));
        Assert.Throws<ArgumentException>(() => sam.SetCollectionLook(mine, new CollectionLook { Blur = 50 }));
        sam.DeleteCollection(mine);
        sam.ReorderCollections([mine, theirs]);

        var kept = Assert.Single(Collections());
        Assert.Equal(("Mine", 1, 1), (kept.Name, kept.Revision, kept.Titles.Count));
        Assert.Equal(new CollectionLook(), kept.Look);
    }

    [Fact]
    public async Task HiddenTitles_AreNeverInACollectionOverTheNetwork()
    {
        var heat = await Movie("Heat", 1);
        _library.CreateCollection("Mine", [heat]);
        _library.SetHidden(TargetKind.Title, heat, true);
        var phone = _library.ForViewer(new Viewer(LibraryDatabase.OwnerId, null, OverNetwork: true));

        Assert.Empty(Assert.Single(phone.Collections(includeHidden: true)).Titles);
    }

    [Fact]
    public void AnAccountThatIsRemoved_TakesItsCollectionsAlong()
    {
        var sam = Account("Sam");
        _library.ForViewer(new Viewer(sam, null, OverNetwork: true)).CreateCollection("Sam's", []);
        _library.CreateCollection("Mine", []);

        using (var connection = _db.Open()) connection.Execute("DELETE FROM users WHERE id = @sam", new { sam });

        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM collections"));
    }

    [Fact]
    public async Task AnAccountsEdit_IsNewsToThatAccountOnly()
    {
        var heat = await Movie("Heat", 1);
        var sam = Account("Sam");
        var told = new List<int>();
        var everyone = 0;
        _library.ProgressChanged += told.Add;
        _library.ContentChanged += () => everyone++;

        _library.ForViewer(new Viewer(sam, null, OverNetwork: true)).CreateCollection("Sam's", [heat]);
        _library.CreateCollection("Mine", [heat]);

        Assert.Equal([sam, LibraryDatabase.OwnerId], told);
        Assert.Equal(0, everyone);
    }

    // ---- Edits made on an older revision ----

    [Fact]
    public async Task TheRevision_CountsChangesOfNameAndTitles_AndNothingElse()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        var id = _library.CreateCollection("One", [heat]);
        Assert.Equal(1, Revision());

        _library.AddToCollection(id, [alien]);
        Assert.Equal(2, Revision());
        _library.RenameCollection(id, "Two");
        Assert.Equal(3, Revision());
        _library.RemoveFromCollection(id, [alien]);
        Assert.Equal(4, Revision());

        // None of these change what the collection is called or holds.
        _library.AddToCollection(id, [heat]);
        _library.RemoveFromCollection(id, [alien]);
        _library.RenameCollection(id, "Two");
        _library.ReorderCollection(id, [heat]);
        Assert.Equal(4, Revision());
    }

    [Fact]
    public async Task TitlesAddedAndTakenOutOnOlderRevisions_AllLand()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        var up = await Movie("Up", 3);
        var id = _library.CreateCollection("One", [heat]);

        _library.AddToCollection(id, [alien], revision: 1);
        _library.AddToCollection(id, [up], revision: 1);
        _library.RemoveFromCollection(id, [heat], revision: 1);

        Assert.Equal([alien, up], Assert.Single(Collections()).Titles.Select(t => t.TitleId));
    }

    [Fact]
    public async Task AfterARename_OlderEditsOfTheNameAndTheTitlesAreRefused()
    {
        var heat = await Movie("Heat", 1);
        var id = _library.CreateCollection("Comedies", [heat]);
        _library.RenameCollection(id, "Crime", revision: 1);

        Assert.Throws<CollectionChangedException>(() => _library.RenameCollection(id, "Funny", revision: 1));
        Assert.Throws<CollectionChangedException>(() => _library.AddToCollection(id, [heat], revision: 1));
        Assert.Throws<CollectionChangedException>(() => _library.RemoveFromCollection(id, [heat], revision: 1));
        _library.RenameCollection(id, "Crime", revision: 1); // what is asked for is so already

        var kept = Assert.Single(Collections());
        Assert.Equal(("Crime", 1), (kept.Name, kept.Titles.Count));

        _library.RenameCollection(id, "Heists", kept.Revision);
        Assert.Equal("Heists", Assert.Single(Collections()).Name);
    }

    [Fact]
    public async Task ADelete_IsRefusedAfterAnyChange()
    {
        var heat = await Movie("Heat", 1);
        var id = _library.CreateCollection("One", []);
        _library.AddToCollection(id, [heat]);

        Assert.Throws<CollectionChangedException>(() => _library.DeleteCollection(id, revision: 1));
        Assert.Single(Collections());

        _library.DeleteCollection(id, Revision());
        _library.DeleteCollection(id, revision: 1); // gone already
        Assert.Empty(Collections());
    }

    private int Revision() => Assert.Single(Collections()).Revision;

    private int Account(string name)
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<int>("INSERT INTO users(name, role, created_at) VALUES (@name, 'viewer', '2026-01-01') RETURNING id", new { name });
    }

    [Fact]
    public async Task SearchLocal_FindsTitlesInsideCollections()
    {
        var heat = await Movie("Heat", 1);
        _library.CreateCollection("Crime", [heat]);

        Assert.Equal(heat, Assert.Single(_library.SearchLocal("heat", 10)).TitleId);
    }

    [Fact]
    public async Task FixMatch_KeepsTheTitleInItsCollection()
    {
        var wrong = await Movie("Wrong", 1);
        var collection = _library.CreateCollection("Crime", [wrong]);
        _tmdb.OnTitle(new TitleDetails(2, TitleKind.Movie, "Right", 1995, null, null, null, "/right.jpg", 100, []));

        await _library.FixMatchAsync(File("Wrong.mkv"), 2, TitleKind.Movie, Ct);

        var inside = Assert.Single(Assert.Single(Collections()).Titles);
        Assert.Equal("Right", inside.Name);
        Assert.Equal(collection, Scalar<int>("SELECT collection_id FROM collection_titles"));
    }

    [Fact]
    public async Task AProvisionalTitle_HandsItsPlaceToTheTitleItsLastFileJoins()
    {
        _lib.File("a.mkv", 4096);
        _lib.File("b.mkv", 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var provisional = _titles.UpsertProvisional("Unknown", TitleKind.Movie, null);
        Assert.True(_matches.SetProvisional(File("a.mkv"), provisional));
        Assert.True(_matches.SetProvisional(File("b.mkv"), provisional));
        var collection = _library.CreateCollection("Later", [provisional]);
        var real = _titles.Upsert(new TitleDetails(5, TitleKind.Movie, "Found", 2001, null, null, null, null, 90, []));

        _matches.SetMatch(File("a.mkv"), real, [], 1.0, "auto");
        Assert.Equal(provisional, Scalar<int>("SELECT title_id FROM collection_titles"));

        _matches.SetMatch(File("b.mkv"), real, [], 1.0, "auto");
        _titles.DeleteUnkeptProvisional();

        Assert.Equal((real, collection), (
            Scalar<int>("SELECT title_id FROM collection_titles"), Scalar<int>("SELECT collection_id FROM collection_titles")));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @provisional", new { provisional }));
    }

    [Fact]
    public async Task AProvisionalTitle_ReplacedByOneAlreadyInTheCollection_LeavesNoRowBehind()
    {
        _lib.File("a.mkv", 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var provisional = _titles.UpsertProvisional("Unknown", TitleKind.Movie, null);
        Assert.True(_matches.SetProvisional(File("a.mkv"), provisional));
        var real = await Movie("Found", 5);
        var collection = _library.CreateCollection("Later", [provisional, real]);

        _matches.SetMatch(File("a.mkv"), real, [], 1.0, "auto");
        _titles.DeleteUnkeptProvisional();

        Assert.Equal(real, Scalar<int>("SELECT title_id FROM collection_titles WHERE collection_id = @collection", new { collection }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @provisional", new { provisional }));
    }

    [Fact]
    public async Task ATitleWithNoFile_StaysWhileACollectionHoldsIt()
    {
        var gone = await Gone("Gone", 8);
        var first = _library.CreateCollection("First", [gone]);
        var second = _library.CreateCollection("Second", [gone]);

        _library.RemoveFromCollection(first, [gone]);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @gone", new { gone }));

        _library.RemoveFromCollection(second, [gone]);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @gone", new { gone }));
    }

    [Fact]
    public async Task DeletingACollection_DeletesATitleNothingElseKeeps_AndKeepsOneWithWatchHistory()
    {
        var gone = await Gone("Gone", 8);
        var watched = await Gone("Watched", 9);
        using (var connection = _db.Open())
        {
            connection.Execute(
                "INSERT INTO title_watched(user_id, title_id, watched_at) VALUES (1, @watched, '2026-01-01T00:00:00.0000000Z')", new { watched });
        }

        _library.DeleteCollection(_library.CreateCollection("Old", [gone, watched]));

        Assert.Equal([watched], new[] { gone, watched }.Where(id => Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @id", new { id }) == 1));
    }

    [Fact]
    public async Task AViewer_SeesNoKeyOfALibraryTitleTheyCannotReach()
    {
        var heat = await Movie("Heat", 1);
        var viewer = _library.ForViewer(new Viewer(Account("Pat"), new HashSet<int>(), OverNetwork: true)); // no folder
        var collection = viewer.CreateCollection("Mine", []);
        using (var connection = _db.Open())
        {
            connection.Execute("INSERT INTO collection_titles(collection_id, title_id, position) VALUES (@collection, @heat, 1)", new { collection, heat });
        }

        var seen = Assert.Single(viewer.Collections(includeHidden: false));
        Assert.Empty(seen.Titles);
        Assert.Empty(seen.Saved);
    }

    // ---- Several titles at once ----

    [Fact]
    public async Task MarkWatched_TakesWholeTitlesAndSingleFiles_AsOneChange()
    {
        var movie = await Movie("Heat", 1);
        var show = await Show("Arcane", 2, 3);
        var other = await Show("Severance", 3, 2);
        var one = File(@"Severance\Severance.S01E02.mkv");
        _changed = 0;

        _library.MarkWatched([movie, show], [one, 9999], watched: true);

        // The movie's file and the one named: the show gets its own mark and its three episodes stay as they were.
        Assert.Equal(1, _changed);
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM progress WHERE watched = 1"));
        Assert.True(Card(movie).State!.AllWatched);
        Assert.Equal((true, true, false), (Card(show).Watched, Card(show).State!.ShowMarkedWatched, Card(show).State!.AnyWatched));
        Assert.Equal((true, false), (Card(other).State!.AnyWatched, Card(other).State!.AllWatched));
        Assert.Equal((false, false), (Card(other).Watched, Card(other).State!.ShowMarkedWatched));

        _changed = 0;
        _library.MarkWatched([show], [], watched: false);
        Assert.Equal(1, _changed);
        Assert.Equal((false, false), (Card(show).Watched, Card(show).State!.ShowMarkedWatched));

        _changed = 0;
        _library.MarkWatched([show], [], watched: false); // nothing to change
        Assert.Equal(0, _changed);

        _library.MarkWatched([movie], [], watched: false);
        Assert.False(Card(movie).State!.AnyWatched);
    }

    [Fact]
    public async Task SetTitlesHidden_IsOneChange()
    {
        var heat = await Movie("Heat", 1);
        var alien = await Movie("Alien", 2);
        _changed = 0;

        _library.SetTitlesHidden([heat, alien], true);

        Assert.Equal(1, _changed);
        Assert.Empty(_library.Titles(TitleKind.Movie, TitleSort.Name, false));
        Assert.True(Card(heat).State!.HiddenByEdit);

        _library.SetTitlesHidden([heat, alien], false);
        Assert.Equal(2, _library.Titles(TitleKind.Movie, TitleSort.Name, false).Count);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_overrides"));
    }

    [Fact]
    public async Task PreviewDelete_OfSeveralTitles_ListsEveryFile_AndOneDeleteRaisesChangedOnce()
    {
        var heat = await Movie("Heat", 1);
        var show = await Show("Arcane", 2, 2);
        var gone = await Movie("Gone", 3);
        System.IO.File.Delete(_lib.PathOf("Gone.mkv"));
        await _scanner.ScanAsync(_folder, Ct); // its file is missing now

        var preview = _library.PreviewDelete([heat, show, gone, 999]);

        Assert.Equal((0, "2 titles", 3), (preview.TitleId, preview.TitleName, preview.Files.Count));
        Assert.Equal(3 * 4096, preview.TotalSize);

        _changed = 0;
        var result = await _library.DeleteFromDiskAsync(preview);

        Assert.Equal(3, result.Deleted.Count);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public async Task PreviewDelete_WhenOnlyOneTitleHasFiles_IsThatTitlesOwn()
    {
        var heat = await Movie("Heat", 1);

        var preview = _library.PreviewDelete([heat, heat]);

        Assert.Equal((heat, "Heat", 1), (preview.TitleId, preview.TitleName, preview.Files.Count));
    }

    // ---- What a card knows ----

    [Fact]
    public async Task CardState_SaysWhatPlayWouldDo()
    {
        var show = await Show("Arcane", 1, 2);
        var first = File(@"Arcane\Arcane.S01E01.mkv");
        Assert.Equal((true, false, true), (Card(show).State!.CanPlay, Card(show).State!.Resumes, Card(show).State!.OnDisk));

        new ProgressStore(_db, _clock).Save(LibraryDatabase.OwnerId, first, 600, 2700);

        Assert.True(Card(show).State!.Resumes);
        var resume = Assert.Single(_library.ContinueWatching(10));
        Assert.Equal((true, true), (resume.State!.CanPlay, resume.State.Resumes));

        _library.MarkWatched([], [first], true);
        var next = Assert.Single(_library.ContinueWatching(10));
        Assert.Equal((true, false), (next.State!.CanPlay, next.State.Resumes));
    }

    [Fact]
    public async Task CardState_OfATitleWithNoFileOnDisk_OffersNeitherPlayNorDelete()
    {
        var heat = await Movie("Heat", 1);
        System.IO.File.Delete(_lib.PathOf("Heat.mkv"));
        await _scanner.ScanAsync(_folder, Ct);

        Assert.Equal((false, false), (Card(heat).State!.CanPlay, Card(heat).State!.OnDisk));
    }

    // ---- Posters ----

    [Fact]
    public async Task AChosenPoster_ShowsEverywhereTheTitleDoes_UntilReset()
    {
        var heat = await Movie("Heat", 1);
        var file = File("Heat.mkv");
        new ProgressStore(_db, _clock).Save(LibraryDatabase.OwnerId, file, 600, 6000);
        _library.CreateCollection("Crime", [heat]);
        _changed = 0;

        _library.SetPoster(heat, "/other.jpg");

        Assert.Equal(1, _changed);
        Assert.Equal("/other.jpg", Card(heat).PosterPath);
        Assert.Equal("/other.jpg", _library.Title(heat)!.PosterPath);
        Assert.Equal("/other.jpg", Assert.Single(_library.ContinueWatching(5)).PosterPath);
        Assert.Equal("/other.jpg", Assert.Single(_library.SearchLocal("heat", 5)).PosterPath);
        Assert.Equal("/other.jpg", Assert.Single(Assert.Single(Collections()).Titles).PosterPath);
        var viewer = _library.ForViewer(new Viewer(LibraryDatabase.OwnerId, null, OverNetwork: true));
        Assert.Equal("/other.jpg", Assert.Single(viewer.Titles(TitleKind.Movie, TitleSort.Name, false)).PosterPath);
        var state = _library.Poster(heat)!;
        Assert.Equal(("/other.jpg", "/p1.jpg", true, 1), (state.Path, state.DefaultPath, state.IsChosen, state.TmdbId));

        _library.SetPoster(heat, null);

        Assert.Equal("/p1.jpg", Card(heat).PosterPath);
        Assert.False(_library.Poster(heat)!.IsChosen);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_overrides"));
    }

    [Fact]
    public async Task ChoosingTmdbsOwnPoster_StoresNoOverride()
    {
        var heat = await Movie("Heat", 1);

        _library.SetPoster(heat, "/p1.jpg");

        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_overrides"));
    }

    [Fact]
    public async Task AFilePoster_ShowsOnlyWhenTheTitleHasNoOtherPoster_AsItsDefault()
    {
        var heat = await Movie("Heat", 1);
        Execute("UPDATE titles SET poster_path = NULL, file_poster = '/fileposter1.png' WHERE id = @heat", new { heat });

        Assert.Equal("/fileposter1.png", Card(heat).PosterPath);
        var state = _library.Poster(heat)!;
        Assert.Equal(("/fileposter1.png", "/fileposter1.png", false), (state.Path, state.DefaultPath, state.IsChosen));

        _library.SetPoster(heat, "/other.jpg");
        Assert.Equal("/other.jpg", Card(heat).PosterPath);

        _library.SetPoster(heat, "/fileposter1.png");
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_overrides"));

        Execute("UPDATE titles SET poster_path = '/p1.jpg' WHERE id = @heat", new { heat });
        Assert.Equal("/p1.jpg", Card(heat).PosterPath);
    }

    private void Execute(string sql, object args)
    {
        using (var connection = _db.Open()) connection.Execute(sql, args);
        _library.NotifyChanged();
    }

    [Fact]
    public async Task APosterOverride_LivesBesideTheNameAndTheHide()
    {
        var heat = await Movie("Heat", 1);
        _library.Rename(TargetKind.Title, heat, "Mine");
        _library.SetPoster(heat, "/other.jpg");
        _library.SetHidden(TargetKind.Title, heat, true);

        _library.Rename(TargetKind.Title, heat, null);
        _library.SetHidden(TargetKind.Title, heat, false);

        Assert.Equal("/other.jpg", Card(heat).PosterPath);
        Assert.Equal("Heat", Card(heat).Name);
    }

    [Fact]
    public async Task APicture_IsCopied_AndTheCopyGoesWhenThePosterMovesOn()
    {
        var heat = await Movie("Heat", 1);

        _library.SetPosterImage(heat, [1, 2, 3]);

        var path = Card(heat).PosterPath!;
        Assert.True(CustomPosters.IsCustom(path));
        Assert.True(TmdbImageName.IsValid(path[1..])); // the server and a viewer's PC take it like any poster
        var first = _posters.PathOf(path)!;
        Assert.Equal([1, 2, 3], await System.IO.File.ReadAllBytesAsync(first, Ct));

        _library.SetPosterImage(heat, [4]);
        var second = _posters.PathOf(Card(heat).PosterPath!)!;
        Assert.False(System.IO.File.Exists(first));
        Assert.True(System.IO.File.Exists(second));

        _library.SetPoster(heat, null);
        Assert.False(System.IO.File.Exists(second));
        Assert.Equal("/p1.jpg", Card(heat).PosterPath);
    }

    [Theory]
    [InlineData("poster.jpg")]
    [InlineData("/../library.db")]
    [InlineData("/customposter0123456789abcdef0123456789abcdef.png")]
    [InlineData("/a.gif")]
    public async Task SetPoster_TakesOnlyATmdbName(string posterPath)
    {
        var heat = await Movie("Heat", 1);

        Assert.Throws<ArgumentException>(() => _library.SetPoster(heat, posterPath));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_overrides"));
    }

    [Fact]
    public void APosterForAnUnknownTitle_IsRefused_AndKeepsNoCopy()
    {
        Assert.Throws<ArgumentException>(() => _library.SetPosterImage(999, [1]));
        Assert.Null(_library.Poster(999));
        Assert.False(Directory.Exists(Path.Combine(_dir, "posters")));
    }

    [Fact]
    public async Task ACollectionsPhoto_IsKept_ReplacedAndRemoved_WithItsFile()
    {
        var heat = await Movie("Heat", 1);
        var id = _library.CreateCollection("Crime", [heat]);
        Assert.Null(_library.Collections(includeHidden: false).Single().PosterPath);

        _library.SetCollectionImage(id, [1, 2, 3]);

        var path = _library.Collections(includeHidden: false).Single().PosterPath!;
        Assert.True(CustomPosters.IsCustom(path));
        var first = _posters.PathOf(path)!;
        Assert.Equal([1, 2, 3], await System.IO.File.ReadAllBytesAsync(first, Ct));
        Assert.NotEqual(path, Card(heat).PosterPath); // the title keeps its own poster

        _library.SetCollectionImage(id, [4]);
        var second = _posters.PathOf(_library.Collections(includeHidden: false).Single().PosterPath!)!;
        Assert.False(System.IO.File.Exists(first));

        _library.SetCollectionImage(id, null);
        Assert.Null(_library.Collections(includeHidden: false).Single().PosterPath);
        Assert.False(System.IO.File.Exists(second));
    }

    [Fact]
    public void ACollectionsLook_IsKept_PartByPart_AndTheRestFollowsTheApp()
    {
        var id = _library.CreateCollection("Crime", []);
        var app = new CollectionLook { Color = "#3B7F86", Blur = 30 };
        CollectionLook Look() => _library.Collections(includeHidden: false).Single().Look;
        Assert.Equal(app, Look().Over(app));

        _library.SetCollectionLook(id, new CollectionLook { Blur = 0 });
        Assert.Equal(app with { Blur = 0 }, Look().Over(app));

        _library.SetCollectionLook(id, new CollectionLook { Color = CollectionLook.ThemeColor });
        Assert.Equal(app with { Color = CollectionLook.ThemeColor }, Look().Over(app));

        _library.SetCollectionLook(id, new CollectionLook());
        Assert.Equal(new CollectionLook(), Look());
    }

    [Theory]
    [InlineData("red", null)]
    [InlineData("#12345", null)]
    [InlineData("", null)]
    [InlineData(null, 101)]
    [InlineData(null, -1)]
    public void ALookATileCantHave_IsRefused(string? color, int? blur)
    {
        var id = _library.CreateCollection("Crime", []);

        Assert.Throws<ArgumentException>(() => _library.SetCollectionLook(id, new CollectionLook { Color = color, Blur = blur }));
        Assert.Throws<ArgumentException>(() => _library.SetCollectionLook(999, new CollectionLook()));
        Assert.Equal(new CollectionLook(), _library.Collections(includeHidden: false).Single().Look);
    }

    [Fact]
    public async Task DeletingACollection_RemovesItsPhoto()
    {
        var id = _library.CreateCollection("Crime", [await Movie("Heat", 1)]);
        _library.SetCollectionImage(id, [1]);
        var file = _posters.PathOf(_library.Collections(includeHidden: false).Single().PosterPath!)!;

        _library.DeleteCollection(id);

        Assert.False(System.IO.File.Exists(file));
    }

    [Fact]
    public void APhotoForAnUnknownCollection_IsRefused_AndKeepsNoCopy()
    {
        Assert.Throws<ArgumentException>(() => _library.SetCollectionImage(999, [1]));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, "posters")));
    }
}
