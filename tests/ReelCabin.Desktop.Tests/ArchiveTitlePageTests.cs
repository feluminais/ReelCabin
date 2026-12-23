using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The title page of an archived title.</summary>
public class ArchiveTitlePageTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public ArchiveTitlePageTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub);
    }

    private static ArchiveState State(bool canReturn) => new(new DateTime(2026, 5, 1), canReturn);

    private async Task<TitleViewModel> Page(TitleDetailsView details)
    {
        _library.Details[details.TitleId] = details;
        var page = _t.Page(details.TitleId);
        await page.RefreshAsync();
        return page;
    }

    private static string[] Shown(TitleViewModel page, Func<TitleView, IEnumerable<string>> read)
    {
        var view = new TitleView { DataContext = page };
        var window = new Window { Content = view, Width = 1100, Height = 800 };
        window.Show();
        try
        {
            Ui.Flush();
            return read(view).ToArray();
        }
        finally
        {
            window.Close();
        }
    }

    // The words of the "⋯" menu.
    private static IEnumerable<string> Menu(TitleView view) =>
        MoreMenu.Open(view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MoreButton")).Select(i => (string)i.Header!);

    private static IEnumerable<string> Buttons(TitleView view) => view.GetVisualDescendants().OfType<Button>()
        .Where(b => b.Name is "PlayButton" or "BackToLibraryButton" && b.IsEffectivelyVisible).Select(b => b.Name!);

    private static IEnumerable<string> Tags(TitleView view) => view.GetVisualDescendants().OfType<Border>()
        .Where(b => b.Classes.Contains("tag") && b.IsEffectivelyVisible).Select(b => ((TextBlock)b.Child!).Text!);

    [AvaloniaFact]
    public async Task ATitleInTheLibrary_OffersMoveToArchive_WhichThePageThenShows()
    {
        var page = await Page(FakeLibrary.Movie(1, "Heat"));
        Assert.Empty(Shown(page, Tags));
        Assert.Contains("Move to Archive", Shown(page, Menu));

        await page.MoveToArchiveCommand.ExecuteAsync(null);
        Assert.Equal(["archive:1"], _library.Edits);
        _library.Details[1] = _library.Details[1] with { Archive = State(canReturn: true) };
        await page.RefreshAsync();

        Assert.Equal(["Archived"], Shown(page, Tags));
        Assert.Equal(["PlayButton", "BackToLibraryButton"], Shown(page, Buttons));
        var menu = Shown(page, Menu);
        Assert.DoesNotContain("Move to Archive", menu);
        Assert.DoesNotContain("Remove from Archive", menu);
        Assert.Contains("Delete from disk", menu);

        await page.BackToLibraryCommand.ExecuteAsync(null);
        Assert.Equal(["archive:1", "unarchive:1"], _library.Edits);
    }

    [AvaloniaFact]
    public async Task AnArchivedTitleWithNoFile_OffersNothingThatNeedsOne()
    {
        var page = await Page(FakeLibrary.Movie(1, "Heat") with { Files = [], Watched = true, Archive = State(canReturn: false) });

        Assert.Equal(["Archived"], Shown(page, Tags));
        Assert.Empty(Shown(page, Buttons));
        Assert.False(page.HasPlayReason);
        Assert.Equal(["Reset progress", "Rename", "Hide", "Remove from Archive"], Shown(page, Menu));

        Assert.Equal((true, true), (page.CanMarkWatched, page.IsWatched)); // the mark is the movie's, not a file's
        await page.ToggleWatchedCommand.ExecuteAsync(null);
        Assert.Equal(["titlewatched:1:False"], _library.Edits);
    }

    [AvaloniaFact]
    public async Task AnArchivedShowWithNoFile_ListsItsWatchedEpisodes_AndCanBeMarked()
    {
        var page = await Page(FakeLibrary.Show(2, "Dark", FakeLibrary.Season(2, 1,
            FakeLibrary.Episode(204, 1, 4, "Alone", null, watched: true),
            FakeLibrary.Episode(205, 1, 5, "Dark Matter", null))) with { Archive = State(canReturn: false) });

        Assert.Equal([true, false], page.Seasons.Single().Episodes.Select(e => e.IsWatched));
        Assert.True(page.CanMarkWatched);
        Assert.Empty(Shown(page, Buttons));
    }

    [AvaloniaFact]
    public async Task RemoveFromArchive_AsksFirst_ThenLeavesThePage()
    {
        _library.After = new AfterFiles(0, Forgotten: 1);
        _library.ArchivedTitles.Add(new ArchivedTitle(FakeLibrary.Card(1, "Heat") with { Archive = State(false) }, 0, 0));
        var page = await Page(FakeLibrary.Movie(1, "Heat") with { Files = [], Archive = State(canReturn: false) });

        _t.ConfirmAnswer = false;
        await page.RemoveFromArchiveCommand.ExecuteAsync(null);
        Assert.Empty(_library.Edits);
        Assert.Equal(0, _t.WentBack);

        _t.ConfirmAnswer = true;
        await page.RemoveFromArchiveCommand.ExecuteAsync(null);

        Assert.Equal(["forget:1"], _library.Edits);
        Assert.Equal("Its watch history is deleted too.", _t.Confirmations[^1].Detail);
        Assert.Equal(1, _t.WentBack);
    }

    [AvaloniaFact]
    public async Task ATitleOnlyACollectionKeeps_IsNotInTheLibrary()
    {
        var page = await Page(FakeLibrary.Movie(1, "Heat") with { Files = [] });

        Assert.Equal([TitleViewModel.NotInLibraryTag], Shown(page, Tags));
        Assert.Empty(Shown(page, Buttons));
        Assert.DoesNotContain("Move to Archive", Shown(page, Menu));
    }

    [AvaloniaFact]
    public async Task AnOnlinePage_GivesWayToTheArchivedTitle()
    {
        _library.ArchivedTitles.Add(new ArchivedTitle(
            FakeLibrary.Card(7, "Heat") with { TmdbId = 949, Archive = State(false) }, 0, 0));

        await _t.OnlinePage(949, TitleKind.Movie).OpenAsync();
        await _t.OnlinePage(949, TitleKind.Show).OpenAsync(); // another title with the same number

        Assert.Equal([7], _t.Replaced);
    }

    [AvaloniaFact]
    public async Task AViewer_SeesNothingOfTheArchive()
    {
        _library.Details[1] = FakeLibrary.Movie(1, "Heat") with { Archive = State(canReturn: true) };
        var page = new TitleViewModel(1, _t.Services() with { Owner = null }, _t.Navigation());
        await page.RefreshAsync();

        Assert.Empty(Shown(page, Tags));
        Assert.Equal(["PlayButton"], Shown(page, Buttons));
    }
}
