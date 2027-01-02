using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Addons;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Other media page over the test module, which calls a file "Video 7" until it is renamed and starts with no groups.</summary>
public sealed class OtherMediaPageTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("reelcabin-other-page-").FullName;
    private readonly CardWorld _world = new();
    private readonly AddonManager _addons;
    private readonly OtherMediaService _media;
    private readonly List<(string Path, double? Seconds)> _frames = [];
    private int _foldersAdded;

    public OtherMediaPageTests()
    {
        _addons = new AddonManager(Path.Combine(_root, "addons"), new SettingsStore(Path.Combine(_root, "settings.json")), "1.0.0", _world.Hub);
        _media = new OtherMediaService(_addons, _world.Library, _world.Hub);
    }

    public async ValueTask DisposeAsync()
    {
        await _addons.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OwnVideo File(int id, string name, int day, double? length = 60, double position = 0, bool watched = false) => new(
        id, 1, name, $@"D:\Home\{name}", null, 1000, new DateTime(2026, 7, day, 12, 0, 0, DateTimeKind.Utc), length, position, watched, null);

    private TitleServices Services => field ??= _world.Services() with
    {
        OtherMedia = _media,
        ReadLength = (_, _) => Task.FromResult<double?>(90),
        TakeFrame = (path, _) => Frame(path, null),
        TakeFrameAt = (path, seconds, _, _) => Frame(path, seconds),
    };

    private Task<string?> Frame(string path, double? seconds)
    {
        lock (_frames) _frames.Add((path, seconds));
        return Task.FromResult<string?>(null);
    }

    private async Task<OtherMediaViewModel> Page(params OwnVideo[] files)
    {
        await _addons.AddAsync(await _addons.ReadAsync(AddonPackages.Pack(_root, "ok"), Ct), Ct);
        await Ui.WaitUntil(() => _media.IsOn, TimeSpan.FromSeconds(10));
        _world.Library.Others.AddRange(files);
        var page = new OtherMediaViewModel(Services, _media, () => _foldersAdded++);
        await page.RefreshAsync();
        return page;
    }

    private static string[] Names(IEnumerable<PosterItemViewModel> tiles) => tiles.Select(t => t.Name).ToArray();

    private static VideoTileViewModel Video(OtherMediaViewModel page, int id) => page.Videos.OfType<VideoTileViewModel>().Single(v => v.FileId == id);

    private static GroupTileViewModel Group(OtherMediaViewModel page, string name) => page.Groups.OfType<GroupTileViewModel>().Single(g => g.Name == name);

    [AvaloniaFact]
    public async Task VideosInNoGroup_ComeAfterTheGroups_AndAGroupOpensInPlace()
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2, 125), File(3, "c.mp4", 3));
        Assert.Equal(["Video 3", "Video 2", "Video 1"], Names(page.Videos)); // newest first
        Assert.False(page.HasBoth);

        await _media.AddGroupAsync("Portugal", [1, 2]);
        await page.RefreshAsync();
        Assert.Equal(["Video 3"], Names(page.Videos));
        Assert.Equal("2 videos · 3 min", Group(page, "Portugal").Subtitle);
        Assert.True(page.HasBoth);

        Group(page, "Portugal").OpenCommand.Execute(null);
        Assert.Equal("Portugal", page.Heading);
        Assert.Empty(page.Groups);
        Assert.Equal(["Video 2", "Video 1"], Names(page.Videos));
        Assert.Equal("2:05", Video(page, 2).Badge);

        Assert.True(page.GoBack());
        Assert.Equal("Other media", page.Heading);
        Assert.False(page.GoBack());
    }

    [AvaloniaFact]
    public async Task Searching_ListsTheVideosOfEveryGroup_ByTheirNameOrTheGroups()
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2), File(3, "c.mp4", 3));
        await _media.AddGroupAsync("Portugal", [1]);
        await page.RefreshAsync();

        page.SearchText = "portu";
        Assert.Equal(["Video 1"], Names(page.Videos));
        Assert.Empty(page.Groups);
        Assert.Equal("1 Jul 2026 · Portugal", Video(page, 1).Subtitle);

        page.SearchText = "video 2";
        Assert.Equal(["Video 2"], Names(page.Videos));
        page.SearchText = "nothing like it";
        Assert.Equal("No videos found", page.Note);
        page.SearchText = "";
        Assert.Null(page.Note);
        Assert.Single(page.Groups);
    }

    [AvaloniaFact]
    public async Task Sorting_PutsClip10AfterClip2_AndTheLongestFirst()
    {
        var page = await Page(File(2, "a.mp4", 1, 10), File(10, "b.mp4", 2, 300), File(3, "c.mp4", 3, 20));
        page.SelectedSort = page.SortOptions.Single(o => o.Sort == VideoSort.Name);
        Assert.Equal(["Video 2", "Video 3", "Video 10"], Names(page.Videos));
        page.SelectedSort = page.SortOptions.Single(o => o.Sort == VideoSort.Length);
        Assert.Equal(["Video 10", "Video 3", "Video 2"], Names(page.Videos));
    }

    [AvaloniaFact]
    public async Task AClickPlays_AndTheMenuOffersWhatApplies()
    {
        var page = await Page(File(1, "a.mp4", 1, 100, position: 40), File(2, "b.mp4", 2, watched: true));
        Video(page, 1).OpenCommand.Execute(null);
        await Ui.WaitUntil(() => _world.Titles.Playback.Played.Count == 1);
        Assert.Equal(0.4, Video(page, 1).Progress, 3);

        Assert.Equal(
            ["Resume", "Play from start", "-", "Mark watched", "Mark unwatched", "-", "Add to group", "-", "Rename", "Change picture", "-",
                "Media info", "Open in File Explorer", "-", "Move to Movies and shows", "Delete from disk"],
            Video(page, 1).MenuEntries().Headers());
        Assert.Equal(["Play", "-", "Mark unwatched"], Video(page, 2).MenuEntries().Headers().Take(3));
        Assert.Equal("2 Jul 2026 · Watched", Video(page, 2).Subtitle);

        await Video(page, 2).MenuEntries().Choose("Mark unwatched");
        Assert.Equal("2 Jul 2026", Video(page, 2).Subtitle);
    }

    [AvaloniaFact]
    public async Task ManyVideos_GoIntoANewGroupAtOnce_AndUndoPutsThemBack()
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2), File(3, "c.mp4", 3));
        page.Selection.Toggle(Video(page, 1));
        page.Selection.Toggle(Video(page, 3));
        _world.NameAnswer = "Portugal";
        await page.Selection.Actions.Entry("Add to group").Submenu!().Choose("New group");

        Assert.Equal("2 videos · 2 min", Group(page, "Portugal").Subtitle);
        Assert.Equal(["Video 2"], Names(page.Videos));
        Assert.Equal("2 videos added to Portugal", Services.Notice.Text);

        await Services.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Empty(page.Groups);
        Assert.Equal(3, page.Videos.Count);
    }

    [AvaloniaFact]
    public async Task AGroup_IsRenamedAndDeleted_AndItsVideosStay()
    {
        var page = await Page(File(1, "a.mp4", 1));
        await _media.AddGroupAsync("Portugal", [1]);
        await page.RefreshAsync();
        page.OpenGroup(Group(page, "Portugal").Id);

        _world.NameAnswer = "Lisbon";
        await page.OpenGroupEntries().Choose("Rename");
        Assert.Equal("Lisbon", page.Heading);

        await page.OpenGroupEntries().Choose("Delete group");
        Assert.Equal("Delete group \"Lisbon\"? Videos stay in Other media.", Assert.Single(_world.Confirmations));
        Assert.False(page.IsOpen);
        Assert.Equal(["Video 1"], Names(page.Videos));
    }

    [AvaloniaFact]
    public async Task AVideo_IsRenamed_AndAnEmptyNameGivesTheFilesBack()
    {
        var page = await Page(File(1, "IMG_0001.mp4", 1));
        _world.NameAnswer = "Beach day";
        await Video(page, 1).MenuEntries().Choose("Rename");
        Assert.Equal(["Beach day"], Names(page.Videos));
        Assert.Equal("IMG_0001", _world.NamesAsked[0].Placeholder);

        _world.NameAnswer = "";
        await Video(page, 1).MenuEntries().Choose("Rename");
        Assert.Equal(["Video 1"], Names(page.Videos));
    }

    [AvaloniaFact]
    public async Task APicture_IsAMomentOfTheVideo_OrADrawing()
    {
        var page = await Page(File(1, "a.mp4", 1, 60));
        _world.OnChooseDrawing = async picker =>
        {
            Assert.Equal("Change picture", picker.Title);
            await picker.OpenedAsync();
            Assert.Equal([5, 15, 25, 35, 45, 55], _frames.Select(f => f.Seconds!.Value));
            picker.Closed();
            await _media.SetPictureAsync(1, new VideoPicture(PictureKind.Frame, "25"));
        };
        await Video(page, 1).MenuEntries().Choose("Change picture");
        await page.RefreshAsync();

        _frames.Clear();
        Video(page, 1).RequestPoster();
        Assert.Equal((@"D:\Home\a.mp4", 25d), Assert.Single(_frames));

        await _media.SetPictureAsync(1, new VideoPicture(PictureKind.Drawing, Drawings.All[0].Key));
        await page.RefreshAsync();
        Assert.Same(Drawings.All[0], Video(page, 1).First.Drawing);
    }

    [AvaloniaFact]
    public async Task AGroupOfThreeOrMore_ShowsThreePictures()
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2), File(3, "c.mp4", 3), File(4, "d.mp4", 4));
        await _media.AddGroupAsync("Two", [1, 2]);
        await page.RefreshAsync();
        Assert.False(Group(page, "Two").IsMosaic);
        await _media.MoveAsync([3, 4], Group(page, "Two").Id);
        await page.RefreshAsync();

        var tile = Group(page, "Two");
        Assert.True(tile.IsMosaic);
        tile.RequestPoster();
        Assert.Equal([@"D:\Home\d.mp4", @"D:\Home\c.mp4", @"D:\Home\b.mp4"], _frames.Select(f => f.Path));
    }

    [AvaloniaFact]
    public async Task VideosThatWereMoviesAfterAll_GoBack_WithAnUndo()
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2));
        await Video(page, 1).MenuEntries().Choose("Move to Movies and shows");
        Assert.Contains("addback:1", _world.Library.Edits);
        Assert.Equal(["Video 2"], Names(page.Videos));
        Assert.Equal("1 video moved to Movies and shows", Services.Notice.Text);
    }

    [AvaloniaFact]
    public async Task LengthsNothingHasRead_AreReadWhileThePageIsOpen_AndKept()
    {
        var page = await Page(File(1, "a.mp4", 1, null));
        Assert.False(Video(page, 1).HasBadge);

        page.Opened();
        await Ui.WaitUntil(() => Video(page, 1).HasBadge);
        Assert.Equal("1:30", Video(page, 1).Badge);
        Assert.Contains("length:1:90", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task WithNoVideos_ThePageOffersAFolder()
    {
        var page = await Page();
        Assert.True(page.ShowEmpty);
        Assert.False(page.ShowTools);
        page.AddFolderCommand.Execute(null);
        Assert.Equal(1, _foldersAdded);
    }

    [AvaloniaFact]
    public async Task TheSearch_FindsVideosAndGroups()
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2));
        await _media.AddGroupAsync("Video night", [1]);
        await page.RefreshAsync();
        var opened = new List<int>();
        var hits = page.Find("video", opened.Add);
        Assert.Equal([("Video night", "1 video"), ("Video 2", null), ("Video 1", "Video night")], hits.Select(h => (h.Name, h.Detail)));
        hits[0].Open();
        Assert.Single(opened);
    }

    [AvaloniaTheory]
    [InlineData(1100)]
    [InlineData(560)]
    public async Task ThePage_ShowsTilesAsWideAsVideos_AndTakesAClickAndTheMenuKey(int width)
    {
        var page = await Page(File(1, "a.mp4", 1), File(2, "b.mp4", 2));
        await _media.AddGroupAsync("Portugal", [1]);
        await page.RefreshAsync();
        var view = new OtherMediaView { DataContext = page };
        var window = new Window { Content = view, Width = width, Height = 700 };
        window.Show();
        try
        {
            Ui.Flush();
            var tiles = view.GetVisualDescendants().OfType<WideTile>().Where(t => t.IsEffectivelyVisible).ToList();
            Assert.Equal(["Portugal", "Video 2"], tiles.Select(t => ((WideTileViewModel)t.DataContext!).Name));
            var picture = tiles[1].GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("card"));
            Assert.Equal(16.0 / 9, picture.Bounds.Width / picture.Bounds.Height, 2);

            string[] Circles() => [.. tiles.Where(t => t.GetVisualDescendants().OfType<Border>().Any(b => b.Classes.Contains("pick") && b.IsEffectivelyVisible))
                .Select(t => ((WideTileViewModel)t.DataContext!).Name)];
            Assert.Empty(Circles());
            page.Selection.Toggle(Video(page, 2));
            Ui.Flush();
            Assert.Equal(["Video 2"], Circles()); // a group can't be picked
            page.Selection.Clear();

            picture.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Ui.WaitUntil(() => _world.Titles.Playback.Played.Count == 1);

            page.OpenGroup(Group(page, "Portugal").Id);
            Ui.Flush();
            Assert.True(view.FindControl<Button>("BackButton")!.IsEffectivelyVisible);
            Assert.True(view.FindControl<Button>("MoreButton")!.IsEffectivelyVisible);
            Assert.False(view.FindControl<Button>("NewGroupButton")!.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
