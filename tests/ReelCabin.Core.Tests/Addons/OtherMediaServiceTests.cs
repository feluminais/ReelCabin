using Microsoft.Data.Sqlite;
using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Addons;

public sealed class OtherMediaServiceTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("reelcabin-other-").FullName;
    private readonly TempLibrary _lib = new();
    private readonly ActivityHub _hub = new(TimeProvider.System);
    private readonly AddonManager _addons;
    private readonly LocalLibrary _library;
    private readonly OtherMediaService _service;
    private int _changes;

    public OtherMediaServiceTests()
    {
        _addons = new AddonManager(Path.Combine(_root, "addons"), new SettingsStore(Path.Combine(_root, "settings.json")), "1.0.0", _hub);
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        _library = new LocalLibrary(db, new FakeMetadataProvider(), _ => RecycleResult.Recycled, TimeProvider.System, _ => DriveType.Fixed);
        var folder = new FolderStore(db, TimeProvider.System).Add(_lib.Root);
        _lib.File("Beach.mp4", 4096);
        _lib.File("Tram.mp4", 4097);
        _library.SetFolderContents(folder.Id, "", FolderContents.Other);
        new LibraryScanner(db, _hub, TimeProvider.System).ScanAsync(folder, Ct).GetAwaiter().GetResult();
        _service = new OtherMediaService(_addons, _library, _hub);
        _service.Changed += () => Interlocked.Increment(ref _changes);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _addons.DisposeAsync();
        SqliteConnection.ClearAllPools();
        _lib.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private async Task AddAsync(string behaviour) =>
        await _addons.AddAsync(await _addons.ReadAsync(AddonPackages.Pack(_root, behaviour), Ct), Ct);

    private async Task<string[]> NamesAsync() => [.. (await _service.LoadAsync(Ct))!.Videos.Select(v => $"{v.Name} {v.GroupId}".TrimEnd())];

    [Fact]
    public async Task WithoutTheModule_ThereIsNoPage()
    {
        Assert.False(_service.IsOn);
        Assert.Empty((await _service.LoadAsync(Ct))!.Videos);
        Assert.False(await _service.RenameAsync(1, "Beach day"));
        Assert.Null(await _service.AddGroupAsync("Portugal", []));
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task TheVideosOfTheLibrary_TakeTheNamesAndGroupsOfTheModule()
    {
        await AddAsync("ok");
        Assert.True(_service.IsOn);
        Assert.Equal(1, _changes); // the module came

        var first = (await _service.LoadAsync(Ct))!;
        Assert.Equal(["Beach.mp4", "Tram.mp4"], first.Videos.Select(v => v.File.RelPath));
        var ids = first.Videos.Select(v => v.File.FileId).ToList();
        Assert.Equal([$"Video {ids[0]}", $"Video {ids[1]}"], await NamesAsync());

        Assert.True(await _service.RenameAsync(ids[0], "Beach day"));
        var group = await _service.AddGroupAsync("Portugal", ids);
        Assert.True(await _service.MoveAsync([ids[1]], null));
        Assert.True(await _service.SetPictureAsync(ids[1], new VideoPicture(PictureKind.Frame, "12")));
        Assert.Equal([$"Beach day {group}", $"Video {ids[1]}"], await NamesAsync());
        Assert.Equal("12", (await _service.LoadAsync(Ct))!.Videos[1].Picture!.Value);

        Assert.True(await _service.RenameGroupAsync(group!.Value, "Lisbon"));
        Assert.Equal("Lisbon", Assert.Single((await _service.LoadAsync(Ct))!.Groups).Name);
        Assert.True(await _service.RemoveGroupAsync(group.Value));
        Assert.Empty((await _service.LoadAsync(Ct))!.Groups);
        Assert.Equal(7, _changes);
    }

    [Fact]
    public async Task AnEditTheModuleRefuses_IsLoggedAndTheModuleStays()
    {
        await AddAsync("ok");

        Assert.False(await _service.RenameAsync(999, "Nothing"));

        Assert.True(_service.IsOn);
        Assert.Contains(_hub.Recent, e => e.Message == "Couldn't rename the video");
    }

    [Fact]
    public async Task AModuleThatBreaks_TakesThePageAway()
    {
        await AddAsync("throw-arrange");

        Assert.Null(await _service.LoadAsync(Ct));

        Assert.False(_service.IsOn);
        Assert.Equal(2, _changes);
    }
}
