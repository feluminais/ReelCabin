using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Library;

/// <summary>The repair scan of a show's matched files and the confirmed write (<see cref="LocalLibrary.ProposeEpisodeRepairsAsync"/>).</summary>
public sealed class EpisodeRepairTests : IDisposable
{
    private const int ShowTmdb = 900;
    private const string Wrong = @"Show\Season 1\Show.S01E02.mkv";
    private const string Fine = @"Show\Season 1\Show.S01E01.mkv";
    private const string Gone = @"Show\Season 1\Show.S01E09.mkv";
    private const string Also = @"Show\Season 1\Show.S01E03.mkv";

    private readonly TempLibrary _lib = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-repair-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LocalLibrary _library;
    private readonly int _show;

    public EpisodeRepairTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
        _library = new LocalLibrary(_db, _tmdb, _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);

        var details = new TitleDetails(ShowTmdb, TitleKind.Show, "Show", 2010, null, "About.", 8.0, "/show.jpg", 30, [1]);
        var season = new SeasonDetails(1, [.. Enumerable.Range(1, 4).Select(n => new EpisodeDetails(1, n, $"Episode {n}", 30, null))]);
        _tmdb.OnTitle(details).OnSeason(ShowTmdb, season)
            .OnSeason(ShowTmdb, new SeasonDetails(0, [new EpisodeDetails(0, 1, "The Big Special", 90, new DateOnly(2012, 5, 1))]));
        _show = _titles.Upsert(details);
        _titles.UpsertEpisodes(_show, season);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<int> Linked(string relPath, int titleId, string source, params int[] numbers)
    {
        _lib.File(relPath, 4096);
        await _scanner.ScanAsync(_folder, Ct);
        var id = _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath).Id;
        var ids = _titles.EpisodeIds(titleId, numbers.Select(n => (1, n)));
        if (source == "user") _matches.SetUserMatch(id, titleId, ids, rule: null, part: null);
        else Assert.True(_matches.SetMatch(id, titleId, ids, 1.0, source));
        return id;
    }

    private List<int> NumbersOf(int fileId)
    {
        using var connection = _db.Open();
        return [.. connection.Query<int>(
            "SELECT e.number FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @fileId ORDER BY e.number",
            new { fileId })];
    }

    private string Dump()
    {
        using var connection = _db.Open();
        var links = connection.Query<string>("SELECT file_id || ':' || title_id || ':' || source FROM file_titles ORDER BY file_id");
        var episodes = connection.Query<string>("SELECT file_id || ':' || episode_id FROM file_episodes ORDER BY file_id, episode_id");
        var marks = connection.Query<string>("SELECT episode_id || ':' || IFNULL(via_file_id, 0) FROM episode_watched ORDER BY episode_id");
        return string.Join("|", links.Concat(episodes).Concat(marks));
    }

    [Fact]
    public async Task Scan_ListsWhatDiffers_KeepsWhatItCannotRead_AndStoresNothing()
    {
        var wrong = await Linked(Wrong, _show, "auto", 3);
        var picked = await Linked(Also, _show, "user", 4);
        await Linked(Fine, _show, "auto", 1);
        var gone = await Linked(Gone, _show, "auto", 2);
        var before = Dump();

        var proposal = await _library.ProposeEpisodeRepairsAsync(_show, Ct);

        Assert.Equal(before, Dump());
        Assert.Equal(1, proposal.Unchanged);
        var correction = Assert.Single(proposal.Changes, c => c.FileId == wrong);
        Assert.Equal((RepairKind.Correction, "S01E03 \u00b7 Episode 3", "S01E02 \u00b7 Episode 2"),
            (correction.Kind, correction.CurrentLabel, correction.ProposedLabel));
        Assert.Equal(RepairKind.Override, Assert.Single(proposal.Changes, c => c.FileId == picked).Kind);
        var skipped = Assert.Single(proposal.Skipped);
        Assert.Equal((gone, "TMDB has no S01E09"), (skipped.FileId, skipped.Reason));
    }

    [Fact]
    public async Task Apply_WritesTheChosenRows_MovesTheirWatchMarks_AndKeepsTheSourceAndProgress()
    {
        var wrong = await Linked(Wrong, _show, "auto", 3);
        var other = await Linked(Also, _show, "auto", 4);
        var episode3 = _titles.EpisodeIds(_show, [(1, 3)]).Single();
        var episode2 = _titles.EpisodeIds(_show, [(1, 2)]).Single();
        using (var connection = _db.Open())
        {
            connection.Execute(
                "INSERT INTO episode_watched(user_id, episode_id, watched_at, via_file_id) VALUES (1, @episode3, '2026-12-01T10:00:00Z', @wrong)",
                new { episode3, wrong });
            connection.Execute(
                "INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at) " +
                "VALUES (1, @wrong, 1750, 1800, 1, '2026-12-01T10:00:00Z', '2026-12-01T10:00:00Z')", new { wrong });
        }

        var proposal = await _library.ProposeEpisodeRepairsAsync(_show, Ct);
        var outcome = await _library.ApplyEpisodeRepairsAsync(proposal, [wrong], Ct);

        Assert.Equal([wrong], outcome.Applied);
        Assert.Empty(outcome.Skipped);
        Assert.Equal([2], NumbersOf(wrong));
        Assert.Equal([4], NumbersOf(other));
        using var check = _db.Open();
        Assert.Equal("auto", check.ExecuteScalar<string>("SELECT source FROM file_titles WHERE file_id = @wrong", new { wrong }));
        Assert.Equal(1750, check.ExecuteScalar<double>("SELECT position_s FROM progress WHERE file_id = @wrong", new { wrong }));
        Assert.Equal(1, check.ExecuteScalar<int>("SELECT COUNT(*) FROM episode_watched WHERE episode_id = @episode2", new { episode2 }));
        Assert.Equal(0, check.ExecuteScalar<int>("SELECT COUNT(*) FROM episode_watched WHERE episode_id = @episode3", new { episode3 }));

        // A second scan lists only the row left out, and the old proposal no longer writes the applied file.
        var again = await _library.ProposeEpisodeRepairsAsync(_show, Ct);
        Assert.Equal([other], again.Changes.Select(c => c.FileId));
        var repeat = await _library.ApplyEpisodeRepairsAsync(proposal, [wrong], Ct);
        Assert.Empty(repeat.Applied);
        Assert.Equal("Changed since the preview", Assert.Single(repeat.Skipped).Reason);
    }

    [Fact]
    public async Task Apply_LeavesAFileChangedSinceThePreview()
    {
        var wrong = await Linked(Wrong, _show, "auto", 3);
        var proposal = await _library.ProposeEpisodeRepairsAsync(_show, Ct);
        _matches.SetUserMatch(wrong, _show, _titles.EpisodeIds(_show, [(1, 4)]), rule: null, part: null);

        var outcome = await _library.ApplyEpisodeRepairsAsync(proposal, [wrong], Ct);

        Assert.Empty(outcome.Applied);
        Assert.Equal("Changed since the preview", Assert.Single(outcome.Skipped).Reason);
        Assert.Equal([4], NumbersOf(wrong));
    }

    [Fact]
    public async Task Apply_StoresNothing_WhenTmdbFails()
    {
        var wrong = await Linked(Wrong, _show, "auto", 3);
        var proposal = await _library.ProposeEpisodeRepairsAsync(_show, Ct);
        var before = Dump();
        _tmdb.Unavailable = UnavailableReason.Offline;

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => _library.ApplyEpisodeRepairsAsync(proposal, [wrong], Ct));

        Assert.Equal(before, Dump());
    }

    [Fact]
    public async Task Scan_OffersToMoveAFilmOfTheShowFolder_ThatIsOneOfItsSpecials()
    {
        var film = _titles.Upsert(new TitleDetails(5555, TitleKind.Movie, "The Big Special", 2012, null, "Film.", 7.0, "/f.jpg", 90, []));
        await Linked(Fine, _show, "auto", 1);
        var special = await Linked(@"Show\The Big Special (2012).mkv", film, "user");

        var proposal = await _library.ProposeEpisodeRepairsAsync(_show, Ct);

        var move = Assert.Single(proposal.Changes);
        Assert.Equal((special, RepairKind.Move, "The Big Special (2012)"), (move.FileId, move.Kind, move.CurrentLabel));
        Assert.Equal([new EpisodeNumber(0, 1)], move.Proposed);

        var outcome = await _library.ApplyEpisodeRepairsAsync(proposal, [special], Ct);
        Assert.Equal([special], outcome.Applied);
        Assert.Equal(_show, _library.TitleOfFile(special));
    }
}
