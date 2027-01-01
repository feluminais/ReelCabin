using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>The rows of a show's episode list: the picture, the line of facts, the description and the row's menu.</summary>
public sealed class EpisodeRowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-rows-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;
    private readonly List<string> _stills = [];

    public EpisodeRowTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub)
        {
            Posters = new PosterLoader((path, _, _) =>
            {
                lock (_stills) _stills.Add(path);
                return Task.FromResult<string?>("cache" + path);
            }),
        };
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Season(int number, params EpisodeDetails[] episodes) => _t.Search.Seasons[(2, number)] = new SeasonDetails(number, episodes);

    private static EpisodeDetails Online(int season, int number, string? overview = null, string? still = null) =>
        new(season, number, $"Episode {number}", 45, null, overview, 7.5, 10, still);

    private void Show(params SeasonView[] seasons)
    {
        _library.Details[2] = FakeLibrary.Show(2, "Dark", seasons) with { TmdbId = 2 };
        _library.Next[2] = seasons.SelectMany(s => s.Episodes).FirstOrDefault(e => e.FileId is not null)?.FileId;
    }

    private async Task<(TitleViewModel Page, TitleView View, Window Window)> Shown(TitleServices? services = null)
    {
        var page = services is null ? _t.Page(2) : new TitleViewModel(2, services, _t.Navigation());
        await page.RefreshAsync();
        await Ui.WaitUntil(() => page.Graph?.IsLoading != true);
        var view = new TitleView { DataContext = page };
        var window = new Window { Width = 1000, Height = 900, Content = view };
        window.Show();
        Settle(window);
        view.FindControl<ScrollViewer>("PageScroller")!.Offset = new Vector(0, 480);
        Settle(window);
        return (page, view, window);
    }

    private static void Settle(Window window)
    {
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
    }

    private static List<EpisodeItem> Rows(TitleViewModel page) => page.Rows.OfType<EpisodeItem>().ToList();

    [AvaloniaFact]
    public async Task ARow_ShowsTheStillAndDescription_OfItsEpisode()
    {
        Show(FakeLibrary.Season(2, 1, FakeLibrary.Episode(201, 1, 1, "Secrets", 21, watched: true), FakeLibrary.Episode(202, 1, 2, "Lies", 22)));
        Season(1, Online(1, 1, "A child goes missing.", "/one.jpg"), Online(1, 2, "The police search.", "/two.jpg"));

        var (page, _, window) = await Shown();

        var rows = Rows(page);
        await Ui.WaitUntil(() => rows.All(r => r.HasFrame));
        Assert.Equal(["cache/one.jpg", "cache/two.jpg"], rows.Select(r => r.FramePath));
        Assert.Equal(["A child goes missing.", "The police search."], rows.Select(r => r.Overview));
        window.Close();
    }

    [AvaloniaFact]
    public async Task APictureThatComesLater_IsDrawnInTheRowAlreadyOnScreen()
    {
        Show(FakeLibrary.Season(2, 1, FakeLibrary.Episode(201, 1, 1, "Secrets", 21)));
        Season(1, Online(1, 1, still: "/one.jpg"));
        var file = Path.Combine(_dir, "one.png");
        using (var bitmap = new SKBitmap(32, 18))
        {
            bitmap.Erase(SKColors.Teal);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
            await File.WriteAllBytesAsync(file, data.ToArray(), TestContext.Current.CancellationToken);
        }

        var still = new TaskCompletionSource<string?>();
        var (page, view, window) = await Shown(_t.Services() with { Posters = new PosterLoader((_, _, _) => still.Task) });
        var picture = view.FindControl<ItemsControl>("List")!.GetVisualDescendants().OfType<PosterImage>().Single();
        Assert.False(Rows(page)[0].HasFrame);

        still.SetResult(file);
        await Ui.WaitUntil(() => picture.Image is not null);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OnlyRowsInView_AskForTheirPicture()
    {
        Show(FakeLibrary.Season(2, 1, Enumerable.Range(1, 400).Select(i => FakeLibrary.Episode(i, 1, i, $"Episode {i}", 1000 + i)).ToArray()));
        Season(1, Enumerable.Range(1, 400).Select(i => Online(1, i, "About it.", $"/s{i}.jpg")).ToArray());

        var (page, view, window) = await Shown();
        await Ui.WaitUntil(() => Rows(page)[0].HasFrame);
        Assert.InRange(_stills.Count, 1, 60);
        Assert.False(Rows(page)[300].HasFrame);

        view.FindControl<ItemsControl>("List")!.ScrollIntoView(300);
        Settle(window);
        await Ui.WaitUntil(() => Rows(page)[300].HasFrame);
        Assert.InRange(_stills.Count, 1, 120);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AnEpisodeWithNoStill_GetsAFrameOfItsFile_OnceTheSourceHasAnswered()
    {
        _library.FilePathsById[21] = @"D:\Dark\1.mkv";
        _library.FilePathsById[22] = @"D:\Dark\2.mkv";
        Show(FakeLibrary.Season(2, 1,
            FakeLibrary.Episode(201, 1, 1, "Secrets", 21), FakeLibrary.Episode(202, 1, 2, "Lies", 22),
            FakeLibrary.Episode(203, 1, 3, "Nobody has this", null), FakeLibrary.Episode(204, 1, 4, "Gone", 24, missing: true)));
        Season(1, Online(1, 1, still: "/one.jpg"), Online(1, 2), Online(1, 3), Online(1, 4));
        var taken = new List<string>();
        var services = _t.Services() with
        {
            TakeFrame = (path, _) =>
            {
                lock (taken) taken.Add(path);
                return Task.FromResult<string?>(path + ".jpg");
            },
        };

        var (page, _, window) = await Shown(services);

        var rows = Rows(page);
        await Ui.WaitUntil(() => rows[0].HasFrame && rows[1].HasFrame);
        Assert.Equal(["cache/one.jpg", @"D:\Dark\2.mkv.jpg", null, null], rows.Select(r => r.FramePath));
        Assert.Equal([@"D:\Dark\2.mkv"], taken);
        window.Close();
    }

    [AvaloniaFact]
    public async Task WithFramesOff_NoPictureIsAskedFor_AndTheDescriptionStays()
    {
        Show(FakeLibrary.Season(2, 1, FakeLibrary.Episode(201, 1, 1, "Secrets", 21)));
        Season(1, Online(1, 1, "A child goes missing.", "/one.jpg"));
        var on = false;

        var (page, view, window) = await Shown(_t.Services() with { ShowEpisodeFrames = () => on });

        var row = Rows(page).Single();
        Assert.False(row.ShowsFrame);
        Assert.Equal("A child goes missing.", row.Overview);
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("frame") && b.IsEffectivelyVisible);
        Assert.DoesNotContain("/one.jpg", _stills);

        on = true; // switched on in Settings, and back to the page
        page.Opened();
        await Ui.WaitUntil(() => row.HasFrame);
        Assert.True(row.ShowsFrame);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheSpecials_AskTheSourceOnce_ForTheirOwnDetails()
    {
        Show(FakeLibrary.Season(2, 0, FakeLibrary.Episode(200, 0, 1, "Making of", 20)), FakeLibrary.Season(2, 1, FakeLibrary.Episode(201, 1, 1, "Secrets", 21)));
        Season(0, Online(0, 1, "Behind the scenes.", "/special.jpg"));
        Season(1, Online(1, 1));

        var (page, _, window) = await Shown();
        await Ui.WaitUntil(() => Rows(page).Single().HasFrame);
        Assert.Equal("Behind the scenes.", Rows(page).Single().Overview);

        await page.RefreshAsync();
        Assert.Single(_t.Search.SeasonRequests, r => r.Season == 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheFacts_SayWhereTheViewerIs_AndWhenAnEpisodeAirs()
    {
        var later = DateOnly.FromDateTime(_t.Clock.GetUtcNow().UtcDateTime).AddDays(30);
        Show(FakeLibrary.Season(2, 1,
            FakeLibrary.Episode(201, 1, 1, "Seen", 21, watched: true) with { AirDate = "2017-12-01", RuntimeMin = 45 },
            FakeLibrary.Episode(202, 1, 2, "Started", 22, position: 1390) with { AirDate = "2017-12-08" },
            FakeLibrary.Episode(203, 1, 3, "New", 23) with { RuntimeMin = 50 },
            FakeLibrary.Episode(204, 1, 4, "Absent", null) with { AirDate = "2017-12-15" },
            FakeLibrary.Episode(205, 1, 5, "Coming", null) with { AirDate = later.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }));

        var page = _t.Page(2);
        await page.RefreshAsync();

        Assert.Equal(
            [
                "Watched, 1 Dec 2017, 45 min", "Stopped at 23:10, 8 Dec 2017, 45 min", "50 min", "No file, 15 Dec 2017, 45 min",
                "Airs " + later.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
            ],
            Rows(page).Select(r => r.Facts));
        Assert.Equal(["Play", "Resume", "Play", "Play", "Play"], Rows(page).Select(r => r.PlayText));
        Assert.Equal([false, true, false, false, false], Rows(page).Select(r => r.Resumes)); // the Resume ring beside it
    }

    [AvaloniaFact]
    public async Task TheRowsMoreButton_OffersWhatARightClickDoes()
    {
        Show(FakeLibrary.Season(2, 1, FakeLibrary.Episode(201, 1, 1, "Secrets", 21)));
        var (page, view, window) = await Shown();
        var row = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("episodeRow"));
        var more = row.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("more"));

        var headers = MoreMenu.Open(more).Select(i => i.Header as string).ToList();

        Assert.Contains("Mark watched", headers);
        Assert.Contains("Rename", headers);
        Assert.Contains("Hide", headers);
        FlyoutBase.GetAttachedFlyout(more)!.Hide();

        MoreMenu.Choose(window, more, "Rename");
        Assert.True(Rows(page).Single().IsEditing);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AMoviesFiles_AreLowRows_WithNoPicture()
    {
        _library.Details[2] = FakeLibrary.Movie(2, "Klaus") with
        {
            Files = [new FileView(31, "Klaus.1080p", "Klaus.1080p.mkv", false, false, 0, 0, false), new FileView(32, "Klaus.2160p", "Klaus.2160p.mkv", false, false, 0, 0, false)],
        };
        _library.Next[2] = 31;

        var page = _t.Page(2);
        await page.RefreshAsync();

        Assert.Equal(TitleViewModel.FilesHeaderHeight + 2 * TitleViewModel.FileRowHeight, page.ListHeight);
        Assert.All(Rows(page), r => Assert.False(r.ShowsFrame));
    }

    [AvaloniaFact]
    public async Task Extras_AreListedLast_PlayWithoutProgress_AndHaveTheFilesMenu()
    {
        _library.Details[2] = FakeLibrary.Movie(2, "Klaus") with
        {
            Files = [new FileView(31, "Klaus", "Klaus.mkv", false, false, 0, 0, false)],
            Extras = [new ExtraVideo(41, "Klaus-trailer", @"Klaus\Klaus-trailer.mkv"), new ExtraVideo(42, "Making of", @"Klaus\Extras\Making of.mkv")],
        };
        _library.Next[2] = 31;
        var (page, view, window) = await Shown();

        // The movie's only file is the movie itself, so the page lists the extras alone.
        Assert.Equal([FilesHeader.Extras, .. page.Rows.OfType<ExtraItem>()], page.Rows);
        Assert.Equal(["Klaus-trailer", "Making of"], page.Rows.OfType<ExtraItem>().Select(e => e.Name));
        Assert.Equal(TitleViewModel.FilesHeaderHeight + 2 * TitleViewModel.FileRowHeight, page.ListHeight);

        var rows = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("episodeRow")).ToList();
        Assert.All(rows, r => Assert.Equal(TitleViewModel.FileRowHeight, r.Bounds.Height));
        rows[1].GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("play")).Command!.Execute(null);
        await Ui.WaitUntil(() => _t.Playback.Previewed.Count > 0);
        Assert.Equal([42], _t.Playback.Previewed);
        Assert.Empty(_t.Playback.Played);

        var more = rows[0].GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("more"));
        Assert.Equal(["Play", "-", "Media info", "Open in File Explorer"], MoreMenu.Lines(more));
        FlyoutBase.GetAttachedFlyout(more)!.Hide();

        // A refresh that changes nothing keeps the rows, and with them the button the viewer has focused.
        var before = page.Rows.ToList();
        await page.RefreshAsync();
        Assert.Equal(before, page.Rows);
        window.Close();
    }

    // ---- The frame of a file ----

    private static byte[] Picture(SKColor colour)
    {
        using var bitmap = new SKBitmap(64, 36);
        bitmap.Erase(colour);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    private string Video(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "video");
        return path;
    }

    [AvaloniaFact]
    public async Task AFrame_IsTakenOnce_AndKept()
    {
        var places = new List<double>();
        var frames = new EpisodeFrames(Path.Combine(_dir, "frames"), (_, place, _) =>
        {
            places.Add(place);
            return Task.FromResult<byte[]?>(Picture(SKColors.Teal));
        });
        var video = Video("a.mkv");

        var first = await frames.GetAsync(video, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(first));
        File.Delete(video); // an unplugged drive: the kept picture still shows
        Assert.Equal(first, await frames.GetAsync(video, TestContext.Current.CancellationToken));
        Assert.Equal([0.1], places);
    }

    [AvaloniaFact]
    public async Task FramesUsedLongestAgo_AreDeleted_OnceThereAreTooMany()
    {
        var frames = new EpisodeFrames(Path.Combine(_dir, "frames"), (_, _, _) => Task.FromResult<byte[]?>(Picture(SKColors.Teal)), most: 2);
        var first = await frames.GetAsync(Video("a.mkv"), TestContext.Current.CancellationToken);
        var second = await frames.GetAsync(Video("b.mkv"), TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(first!, DateTime.UtcNow.AddDays(-60));
        File.SetLastWriteTimeUtc(second!, DateTime.UtcNow.AddDays(-30));

        await frames.GetAsync(Video("a.mkv"), TestContext.Current.CancellationToken); // shown again
        var third = await frames.GetAsync(Video("c.mkv"), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.True(File.Exists(third));
    }

    [AvaloniaFact]
    public async Task ABlackFrame_IsTakenFurtherIn()
    {
        var places = new List<double>();
        var frames = new EpisodeFrames(Path.Combine(_dir, "frames"), (_, place, _) =>
        {
            places.Add(place);
            return Task.FromResult<byte[]?>(Picture(place < 0.2 ? SKColors.Black : SKColors.Teal));
        });

        Assert.NotNull(await frames.GetAsync(Video("a.mkv"), TestContext.Current.CancellationToken));
        Assert.Equal([0.1, 0.3], places);
    }

    [AvaloniaFact]
    public async Task AVideoThatGivesNone_OrIsNotThere_IsNotReadAgain()
    {
        var reads = 0;
        var frames = new EpisodeFrames(Path.Combine(_dir, "frames"), (_, _, _) =>
        {
            reads++;
            return Task.FromResult<byte[]?>(null);
        });

        Assert.Null(await frames.GetAsync(Path.Combine(_dir, "gone.mkv"), TestContext.Current.CancellationToken));
        Assert.Equal(0, reads);

        var video = Video("odd.mkv");
        Assert.Null(await frames.GetAsync(video, TestContext.Current.CancellationToken));
        Assert.Null(await frames.GetAsync(video, TestContext.Current.CancellationToken));
        Assert.Equal(1, reads);
    }

    [AvaloniaFact]
    public async Task VideosAreRead_OneAtATime()
    {
        var running = 0;
        var most = 0;
        var frames = new EpisodeFrames(Path.Combine(_dir, "frames"), async (_, _, ct) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            await Task.Delay(5, ct);
            Interlocked.Decrement(ref running);
            return Picture(SKColors.Teal);
        });

        var all = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => frames.GetAsync(Video($"{i}.mkv"), TestContext.Current.CancellationToken)));

        Assert.Equal(8, all.Distinct().Count());
        Assert.Equal(1, most);
    }
}
