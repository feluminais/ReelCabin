using Avalonia.Headless.XUnit;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Archive page, and moving titles into and out of it from cards.</summary>
public class ArchiveViewModelTests
{
    private readonly CardWorld _world = new();

    /// <summary>An archived title. One with no files has nothing to go back to.</summary>
    private static ArchivedTitle Archived(
        int id, string name, bool onDisk = false, bool watched = false, TitleKind kind = TitleKind.Movie, int watchedEpisodes = 0,
        int aired = 0, int year = 2000, bool hidden = false) =>
        new(FakeLibrary.Card(id, name, kind, year, hidden: hidden) with
        {
            Watched = watched,
            Archive = new ArchiveState(new DateTime(2026, 5, 1).AddDays(-id), CanReturn: onDisk),
            NoFile = !onDisk,
            State = new CardState(onDisk, false, watched, watched, onDisk, hidden),
        }, watchedEpisodes, aired);

    private async Task<ArchiveViewModel> Page(params ArchivedTitle[] titles)
    {
        _world.Library.ArchivedTitles.AddRange(titles);
        await _world.Menu.RefreshCollectionsAsync();
        var page = new ArchiveViewModel(_world.Library, _world.Hub, Posters.None(), _world.Opened.Add, _world.Menu);
        await page.RefreshAsync();
        return page;
    }

    private static PosterCardViewModel Card(CardPageViewModel page, string name) =>
        page.Items.OfType<PosterCardViewModel>().Single(c => c.Name == name);

    private static string[] Names(CardPageViewModel page) => page.Items.Select(i => i.Name).ToArray();

    [AvaloniaFact]
    public async Task ACard_SaysWhatWasWatched_AndWhetherFilesAreStillThere()
    {
        var page = await Page(
            Archived(1, "Dune", watched: true),
            Archived(2, "Lost", kind: TitleKind.Show, watchedEpisodes: 41, aired: 121),
            Archived(3, "Heat"),
            Archived(4, "Severance", onDisk: true, watched: true, kind: TitleKind.Show, watchedEpisodes: 19, aired: 19),
            Archived(5, "Dark", kind: TitleKind.Show, aired: 26));

        var cards = page.Items.Cast<PosterCardViewModel>().ToList();
        Assert.Equal(["Watched", "41 of 121", "Not watched", "Watched · On disk", "Not watched"], cards.Select(c => c.Subtitle));
        // The setting that adds a show's episode count has nothing to add to this line.
        Assert.Equal(cards.Select(c => c.Subtitle), cards.Select(c => c.TileSubtitleWithEpisodeCount));

        cards[0].OpenCommand.Execute(null);
        Assert.Equal([1], _world.Opened);
    }

    [AvaloniaFact]
    public async Task ItSortsByWhenArchived_NameOrYear_AndShowsOneKind()
    {
        var page = await Page(
            Archived(1, "Severance", kind: TitleKind.Show, year: 2022), Archived(2, "Dune", year: 2021), Archived(3, "Heat", year: 1995));
        Assert.Equal(["Severance", "Dune", "Heat"], Names(page));

        page.SortIndex = 1;
        await Ui.WaitUntil(() => Names(page).SequenceEqual(["Dune", "Heat", "Severance"]));
        page.SortIndex = 2;
        await Ui.WaitUntil(() => Names(page).SequenceEqual(["Severance", "Dune", "Heat"]));

        page.Kinds.PickCommand.Execute(page.Kinds.Options.Single(o => o.Label == "Movies"));
        Assert.Equal(["Dune", "Heat"], Names(page));
        Assert.Equal(["Movies"], page.Kinds.Options.Where(o => o.IsSelected).Select(o => o.Label));

        page.Filter.Text = "du";
        Assert.Equal(["Dune"], Names(page));
        page.Kinds.PickCommand.Execute(page.Kinds.Options.Single(o => o.Label == "Shows"));
        Assert.Empty(Names(page));
        Assert.Equal("Nothing matches", page.EmptyTitle);

        page.Filter.Text = "";
        page.Kinds.PickCommand.Execute(page.Kinds.Options.Single(o => o.Label == "All"));
        Assert.Equal(3, page.Items.Count);
    }

    [AvaloniaFact]
    public async Task AHiddenTitle_ShowsWithShowHidden()
    {
        var page = await Page(Archived(1, "Dune", hidden: true));
        Assert.True(page.ShowEmpty);

        page.Filter.ShowHidden = true;
        await Ui.WaitUntil(() => page.Items.Count == 1);

        Assert.True(Card(page, "Dune").IsDimmed);
        Assert.Contains("Show", Card(page, "Dune").MenuEntries().Headers());
    }

    [AvaloniaFact]
    public async Task AnEmptyArchive_SaysHowTitlesGetThere()
    {
        var page = await Page();
        Assert.Equal("Nothing archived yet", page.EmptyTitle);
        Assert.StartsWith("Titles move here when their files are deleted.", page.EmptyHint, StringComparison.Ordinal);

        _world.Library.ArchivesDeleted = false; // then they are not archived
        await page.RefreshAsync();

        Assert.DoesNotContain("deleted", page.EmptyHint, StringComparison.Ordinal);
    }

    // ---- The menus ----

    [AvaloniaFact]
    public async Task ATitleWithFiles_OffersTheWayBack_AndNoRemoval()
    {
        var page = await Page(Archived(1, "Dune", onDisk: true));

        Assert.Equal(
            ["Open", "Play", "-", "Mark watched", "-", "Add to collection", "-", "Rename", "Change poster", "Fix match", "Not a movie or show", "-",
             "Media info", "Open in File Explorer", "-", "Hide", "Back to library", "Delete from disk"],
            Card(page, "Dune").MenuEntries().Headers());
    }

    [AvaloniaFact]
    public async Task ATitleWithNoFile_OffersOnlyWhatNeedsNone()
    {
        var page = await Page(Archived(1, "Dune", watched: true), Archived(2, "Dark", kind: TitleKind.Show, aired: 26));

        Assert.Equal(
            ["Open", "-", "Mark unwatched", "Reset progress", "-", "Add to collection", "-", "Rename", "Change poster", "-", "Hide", "Remove from Archive"],
            Card(page, "Dune").MenuEntries().Headers());
        Assert.True(Card(page, "Dune").MenuEntries().Entry("Remove from Archive").IsDanger);
        Assert.Contains("Mark watched", Card(page, "Dark").MenuEntries().Headers());
    }

    [AvaloniaFact]
    public async Task BackToLibrary_TakesTheCardOffThePage_WithAnUndo()
    {
        var page = await Page(Archived(1, "Dune", onDisk: true));

        await Card(page, "Dune").MenuEntries().Choose("Back to library");

        Assert.Equal(["unarchive:1"], _world.Library.Edits);
        Assert.Empty(page.Items);
        Assert.Equal("Dune moved to the library", _world.Menu.Notice.Text);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Equal(["unarchive:1", "archive:1"], _world.Library.Edits);
        Assert.Equal(["Dune"], Names(page));
    }

    [AvaloniaFact]
    public async Task RemoveFromArchive_AsksFirst_AndSaysWhatGoes()
    {
        _world.Library.After = new AfterFiles(0, Forgotten: 1);
        var page = await Page(Archived(1, "Dune"));

        _world.Titles.ConfirmAnswer = false;
        await Card(page, "Dune").MenuEntries().Choose("Remove from Archive");
        Assert.Empty(_world.Library.Edits);

        _world.Titles.ConfirmAnswer = true;
        await Card(page, "Dune").MenuEntries().Choose("Remove from Archive");

        Assert.Equal(["forget:1"], _world.Library.Edits);
        Assert.Empty(page.Items);
        var asked = _world.Titles.Confirmations[^1];
        Assert.Equal(("Remove \"Dune\" from the Archive?", "Its watch history is deleted too.", "Remove"), (asked.Question, asked.Detail, asked.Yes));
        Assert.Empty(_world.Messages);
    }

    [AvaloniaFact]
    public async Task ASelectionOfBothKinds_ActsOnTheTitlesEachEntryAppliesTo()
    {
        var page = await Page(Archived(1, "Dune", onDisk: true), Archived(2, "Heat"), Archived(3, "Lost"));
        foreach (var card in page.Items.Cast<PosterCardViewModel>()) page.Selection.Toggle(card);

        var entries = page.Selection.Actions;
        Assert.Equal(["Back to library", "Delete from disk", "Remove from Archive"], entries.Headers()[^3..]);

        await entries.Choose("Remove from Archive");
        Assert.Equal(["forget:2,3"], _world.Library.Edits);
        Assert.Equal("Remove 2 titles from the Archive?", _world.Titles.Confirmations[^1].Question);
        Assert.Equal(["Dune"], Names(page));
        Assert.False(page.Selection.IsActive);
    }

    // ---- From the library's pages ----

    [AvaloniaFact]
    public async Task MoveToArchive_TakesTheTitlesOffMovies_WithoutAQuestion()
    {
        _world.AddFilms(3);
        var grid = await _world.Grid();
        grid.Selection.Toggle(grid.Card("Film 001"));
        grid.Selection.Toggle(grid.Card("Film 003"));

        await grid.Selection.Actions.Choose("Move to Archive");

        Assert.Equal(["archive:1,3"], _world.Library.Edits);
        Assert.Equal(["Film 002"], grid.Names());
        Assert.Empty(_world.Titles.Confirmations);
        Assert.Equal("2 titles moved to the Archive", _world.Menu.Notice.Text);

        await _world.Menu.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Equal(3, grid.Items.Count);
    }

    [AvaloniaFact]
    public async Task AViewer_IsNotOfferedTheArchive()
    {
        _world.Capabilities = AppCapabilities.Local with { CanEditLibrary = false };
        _world.AddFilms(1);
        var grid = await _world.Grid();

        Assert.DoesNotContain("Move to Archive", grid.Card("Film 001").MenuEntries().Headers());
    }

    // ---- In a collection ----

    [AvaloniaFact]
    public async Task ACollection_KeepsItsArchivedTitles_AndSaysSo()
    {
        _world.Library.TitleCards.Add(FakeLibrary.Card(1, "Alien", year: 1979));
        _world.Library.ArchivedTitles.Add(Archived(2, "Aliens", year: 1986));
        _world.AddCollection(1, "Alien saga", 1, 2);
        var page = await _world.Collections();

        page.OpenCollection(1);

        Assert.Equal(["1979", "1986 · Archived"], page.Items.Cast<PosterCardViewModel>().Select(c => c.Subtitle));
        page.Card("Aliens").OpenCommand.Execute(null);
        Assert.Equal([2], _world.Opened);
        Assert.Contains("Remove from Archive", page.Card("Aliens").MenuEntries().Headers());
    }
}
