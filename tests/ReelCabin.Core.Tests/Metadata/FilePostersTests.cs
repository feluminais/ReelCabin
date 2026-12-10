using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class FilePostersTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-fileposters-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly CustomPosters _kept;
    private readonly CoverProbe _probe = new();
    private readonly FilePosters _posters;

    public FilePostersTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
        _kept = new CustomPosters(Path.Combine(_dir, "posters"));
        _posters = new FilePosters(new FilePosterStore(_db), _files, _probe, _kept, ToPoster);
    }

    public void Dispose()
    {
        _posters.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A "picture" is any text that starts with PIC. The poster made of it is the same text.
    private static byte[]? ToPoster(byte[] picture) =>
        Encoding.UTF8.GetString(picture).StartsWith("PIC", StringComparison.Ordinal) ? picture : null;

    private void Picture(string relPath, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_lib.PathOf(relPath))!);
        File.WriteAllText(_lib.PathOf(relPath), text);
    }

    private async Task<int> Placeholder(string name, TitleKind kind, params string[] relPaths)
    {
        var id = _titles.UpsertProvisional(name, kind, null);
        foreach (var relPath in relPaths) await Linked(relPath, id);
        return id;
    }

    private async Task Linked(string relPath, int titleId)
    {
        _lib.File(relPath, 4096);
        await _scanner.ScanAsync(_folder, Ct);
        Assert.True(_matches.SetMatch(FileId(relPath), titleId, [], 1.0, "auto"));
    }

    private int FileId(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath).Id;

    private string? Shown(int titleId)
    {
        using var connection = _db.Open();
        var path = connection.ExecuteScalar<string?>("SELECT file_poster FROM titles WHERE id = @titleId", new { titleId });
        return path is null ? null : File.ReadAllText(_kept.PathOf(path)!);
    }

    private void Execute(string sql, object? args = null)
    {
        using var connection = _db.Open();
        connection.Execute(sql, args);
    }

    [Fact]
    public async Task APictureInTheMoviesOwnFolder_BecomesItsPoster()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        Picture(@"Heat (1995)\poster.jpg", "PIC folder");

        Assert.Equal(1, await _posters.RunAsync(Ct));

        Assert.Equal("PIC folder", Shown(heat));
    }

    [Fact]
    public async Task TheFilesOwnPicture_ComesBeforeTheFolders()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        Picture(@"Heat (1995)\folder.jpg", "PIC folder");
        Picture(@"Heat (1995)\Heat.png", "PIC plex");
        Picture(@"Heat (1995)\Heat-poster.jpg", "PIC kodi");

        await _posters.RunAsync(Ct);

        Assert.Equal("PIC kodi", Shown(heat));
    }

    [Fact]
    public async Task AFolderPicture_IsNotTaken_WhenTheFolderHoldsOtherTitles()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Movies\Heat.mkv");
        await Placeholder("Alien", TitleKind.Movie, @"Movies\Alien.mkv");
        Picture(@"Movies\folder.jpg", "PIC movies folder");

        Assert.Equal(0, await _posters.RunAsync(Ct));
        Assert.Null(Shown(heat));

        Picture(@"Movies\Heat.jpg", "PIC heat");
        await _posters.RunAsync(Ct);
        Assert.Equal("PIC heat", Shown(heat));
    }

    [Fact]
    public async Task AFolderPicture_IsNotTaken_WhenItsSubfoldersHoldOtherTitles()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Movies\Heat.mkv");
        await Placeholder("Alien", TitleKind.Movie, @"Movies\Alien (1979)\Alien.mkv");
        Picture(@"Movies\folder.jpg", "PIC movies folder");

        await _posters.RunAsync(Ct);

        Assert.Null(Shown(heat));
    }

    [Fact]
    public async Task AFileOfNoTitle_DoesNotMakeTheFolderShared()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        _lib.File(@"Heat (1995)\Making of.mkv", 4096);
        await _scanner.ScanAsync(_folder, Ct);
        Execute("UPDATE files SET status = 'not_media' WHERE rel_path LIKE '%Making of.mkv'");
        Picture(@"Heat (1995)\cover.jpg", "PIC cover");

        await _posters.RunAsync(Ct);

        Assert.Equal("PIC cover", Shown(heat));
    }

    [Fact]
    public async Task AShowsPicture_IsInItsShowFolder()
    {
        var mystery = await Placeholder("Mystery", TitleKind.Show, @"Mystery\Season 1\Mystery.S01E01.mkv", @"Mystery\Season 1\Mystery.S01E02.mkv");
        Picture(@"Mystery\Season 1\Mystery.S01E01.jpg", "PIC episode still");
        Picture(@"Mystery\show.png", "PIC show");

        await _posters.RunAsync(Ct);

        Assert.Equal("PIC show", Shown(mystery));
    }

    [Fact]
    public async Task AShowFolderWithAnotherShow_IsNotTaken()
    {
        var lost = await Placeholder("Lost", TitleKind.Show, @"TV\Lost.S01E01.mkv");
        await Placeholder("Fringe", TitleKind.Show, @"TV\Fringe.S01E01.mkv");
        Picture(@"TV\poster.jpg", "PIC tv");

        await _posters.RunAsync(Ct);

        Assert.Null(Shown(lost));
    }

    [Fact]
    public async Task ACoverInsideTheFile_IsUsed_WhenNoPictureIsBeside_AndItsTagsAreKept()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat.mkv");
        _probe.Tags = new FileTags(CoverStream: 3);
        _probe.Cover = "PIC inside";

        await _posters.RunAsync(Ct);

        Assert.Equal("PIC inside", Shown(heat));
        Assert.Equal(3, _files.Get(FileId("Heat.mkv"))!.Tags!.CoverStream);
        Assert.Equal((_lib.PathOf("Heat.mkv"), 3), Assert.Single(_probe.CoversRead));
    }

    [Fact]
    public async Task AFileWhoseTagsSayNoCover_IsNotOpenedForOne()
    {
        await Placeholder("Heat", TitleKind.Movie, @"Heat.mkv");
        _files.SetTags(FileId("Heat.mkv"), FileTags.None);

        await _posters.RunAsync(Ct);

        Assert.Empty(_probe.Probed);
        Assert.Empty(_probe.CoversRead);
    }

    [Fact]
    public async Task OnlyTheFirstFilesOfAShow_AreOpenedForACover()
    {
        var episodes = Enumerable.Range(1, 6).Select(n => $@"Mystery\Mystery.S01E0{n}.mkv").ToArray();
        await Placeholder("Mystery", TitleKind.Show, episodes);

        await _posters.RunAsync(Ct);

        Assert.Equal(FilePosters.FilesOpened, _probe.Probed.Count);
    }

    [Fact]
    public async Task APictureThatIsNoPicture_IsPassedOver()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        Picture(@"Heat (1995)\Heat-poster.jpg", "not a picture");
        Picture(@"Heat (1995)\poster.jpg", "PIC folder");

        await _posters.RunAsync(Ct);

        Assert.Equal("PIC folder", Shown(heat));
    }

    [Fact]
    public async Task ATitleWithATmdbPoster_IsLeftAlone()
    {
        var heat = _titles.Upsert(new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 8.0, "/heat.jpg", 170, []));
        await Linked(@"Heat (1995)\Heat.mkv", heat);
        Picture(@"Heat (1995)\poster.jpg", "PIC folder");

        Assert.Equal(0, await _posters.RunAsync(Ct));

        Assert.Null(Shown(heat));
        Assert.Empty(_probe.Probed);
    }

    [Fact]
    public async Task AFoundPoster_IsLetGo_WhenTmdbGivesTheTitleOne()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        Picture(@"Heat (1995)\poster.jpg", "PIC folder");
        await _posters.RunAsync(Ct);
        var copy = Assert.Single(_kept.AllFound());

        Execute("UPDATE titles SET poster_path = '/heat.jpg' WHERE id = @heat", new { heat });

        Assert.Equal(1, await _posters.RunAsync(Ct));
        Assert.Null(Shown(heat));
        Assert.Null(_kept.PathOf(copy));
    }

    [Fact]
    public async Task ATitleWithAChosenPoster_StillGetsTheFoundOne_AsTheDefaultToGoBackTo()
    {
        var heat = await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        new OverrideStore(_db).SetPoster(heat, "/chosen.jpg");
        Picture(@"Heat (1995)\poster.jpg", "PIC folder");

        await _posters.RunAsync(Ct);
        await _posters.RunAsync(Ct);

        Assert.Equal("PIC folder", Shown(heat));
    }

    [Fact]
    public async Task CopiesNoTitleKeeps_AreDeleted_AndChosenPicturesStay()
    {
        var gone = _kept.SaveFound("PIC old"u8);
        var chosen = _kept.Save("PIC chosen"u8);

        await _posters.RunAsync(Ct);

        Assert.Null(_kept.PathOf(gone));
        Assert.NotNull(_kept.PathOf(chosen));
    }

    [Fact]
    public async Task AFoundPoster_IsServedLikeAChosenPicture()
    {
        await Placeholder("Heat", TitleKind.Movie, @"Heat (1995)\Heat.mkv");
        Picture(@"Heat (1995)\poster.jpg", "PIC folder");

        await _posters.RunAsync(Ct);

        var path = Assert.Single(_kept.AllFound());
        Assert.True(CustomPosters.IsCustom(path) && CustomPosters.IsFound(path));
        Assert.True(TmdbImageName.IsValid(path[1..])); // the server and a viewer's PC take it like any poster
    }

    private sealed class CoverProbe : IFileProbe
    {
        public FileTags? Tags { get; set; } = FileTags.None;

        public string? Cover { get; set; }

        public List<string> Probed { get; } = [];

        public List<(string Path, int Stream)> CoversRead { get; } = [];

        public Task<FileProbe?> ProbeAsync(string path, CancellationToken ct)
        {
            Probed.Add(path);
            return Task.FromResult(Tags is null ? null : new FileProbe(100, Tags));
        }

        public Task<byte[]?> ReadCoverAsync(string path, int stream, CancellationToken ct)
        {
            CoversRead.Add((path, stream));
            return Task.FromResult(Cover is null ? null : Encoding.UTF8.GetBytes(Cover));
        }
    }
}
