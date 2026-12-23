using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Storage;

public sealed class OverrideStoreTests : IDisposable
{
    private const int FolderId = 1;
    private const int FileId = 5;
    private const int TitleId = 12;
    private const int EpisodeId = 21;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly OverrideStore _overrides;

    public OverrideStoreTests()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _overrides = new OverrideStore(_db);
        Execute(
            """
            INSERT INTO folders(id, path, added_at) VALUES (1, 'D:\Shows', '2026-01-01T00:00:00.0000000Z');
            INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json)
            VALUES (5, 1, 'Lost S01E01.mkv', 1, 1, '2026-01-01T00:00:00.0000000Z', '{}');
            INSERT INTO titles(id, tmdb_id, kind, name) VALUES (12, 20, 'show', 'Lost');
            INSERT INTO episodes(id, title_id, season, number) VALUES (21, 12, 1, 1);
            INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (5, 12, 1, 'auto');
            INSERT INTO file_episodes(file_id, episode_id) VALUES (5, 21);
            """);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private void Execute(string sql)
    {
        using var connection = _db.Open();
        connection.Execute(sql);
    }

    private static int IdOf(TargetKind kind) => kind switch
    {
        TargetKind.Title => TitleId,
        TargetKind.Season => LibraryIds.Season(TitleId, 0),
        TargetKind.Episode => EpisodeId,
        TargetKind.File => FileId,
        _ => FolderId,
    };

    public static TheoryData<TargetKind> Kinds => [.. Enum.GetValues<TargetKind>()];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryKind_ReadsBackWhatWasSet_AndIsGoneOnceItSaysNothing(TargetKind kind)
    {
        var id = IdOf(kind);

        _overrides.SetDisplayName(kind, id, " Mine ");
        _overrides.SetHidden(kind, id, true);
        Assert.Equal(new OverrideRow(kind, id, "Mine", true), Assert.Single(_overrides.All()));

        _overrides.SetDisplayName(kind, id, null);
        Assert.Equal(new OverrideRow(kind, id, null, true), Assert.Single(_overrides.All()));

        _overrides.SetHidden(kind, id, false);
        Assert.Empty(_overrides.All());
    }

    // An override of one kind must not answer for another with the same number.
    [Fact]
    public void TheSameId_InTwoKinds_IsTwoOverrides()
    {
        Execute("INSERT INTO titles(id, kind, name) VALUES (5, 'movie', 'Up')");

        _overrides.SetDisplayName(TargetKind.Title, 5, "A title");
        _overrides.SetDisplayName(TargetKind.File, 5, "A file");
        _overrides.SetDisplayName(TargetKind.Title, 5, null);

        Assert.Equal(new OverrideRow(TargetKind.File, 5, "A file", false), Assert.Single(_overrides.All()));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void AnUnknownId_IsLeftAlone(TargetKind kind)
    {
        _overrides.SetDisplayName(kind, 99_001, "Nobody");
        _overrides.SetHidden(kind, [99_001, IdOf(kind)], true);
        Assert.Null(_overrides.SetPoster(99, "/nobody.png"));

        Assert.Equal(new OverrideRow(kind, IdOf(kind), null, true), Assert.Single(_overrides.All()));
    }

    [Theory]
    [InlineData(TargetKind.Title, "DELETE FROM titles")]
    [InlineData(TargetKind.Season, "DELETE FROM titles")]
    [InlineData(TargetKind.Episode, "DELETE FROM episodes")]
    [InlineData(TargetKind.File, "DELETE FROM files")]
    [InlineData(TargetKind.Folder, "DELETE FROM folders")]
    public void AnOverride_GoesWithItsRow(TargetKind kind, string delete)
    {
        _overrides.SetDisplayName(kind, IdOf(kind), "Mine");

        Execute(delete);

        Assert.Empty(_overrides.All());
    }

    [Fact]
    public void ARemovedFile_TakesItsNameAndHideAlong()
    {
        _overrides.SetHidden(TargetKind.File, FileId, true);

        new FileStore(_db).Remove([FileId]);

        Assert.Empty(_overrides.All());
    }

    [Fact]
    public void SetPoster_ReturnsTheOneBefore_AndLeavesNameAndHide()
    {
        _overrides.SetDisplayName(TargetKind.Title, TitleId, "Mine");

        Assert.Null(_overrides.SetPoster(TitleId, "/one.png"));
        Assert.Equal("/one.png", _overrides.SetPoster(TitleId, "/two.png"));
        Assert.Equal(new OverrideRow(TargetKind.Title, TitleId, "Mine", false, "/two.png"), Assert.Single(_overrides.All()));

        Assert.Equal("/two.png", _overrides.SetPoster(TitleId, null));
        Assert.Equal(new OverrideRow(TargetKind.Title, TitleId, "Mine", false), Assert.Single(_overrides.All()));
    }

    [Theory]
    [InlineData(TargetKind.Title)]
    [InlineData(TargetKind.Season)]
    [InlineData(TargetKind.Episode)]
    public void ShowingAnItem_ShowsTheHiddenFilesBelowIt_AndKeepsTheirNames(TargetKind kind)
    {
        _overrides.SetHidden(TargetKind.File, FileId, true);
        _overrides.SetDisplayName(TargetKind.File, FileId, "First one");

        _overrides.SetHidden(kind, kind == TargetKind.Season ? LibraryIds.Season(TitleId, 1) : IdOf(kind), false);

        Assert.Equal(new OverrideRow(TargetKind.File, FileId, "First one", false), Assert.Single(_overrides.All()));
    }
}
