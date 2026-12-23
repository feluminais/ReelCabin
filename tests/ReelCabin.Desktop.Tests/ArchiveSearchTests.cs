using Avalonia.Headless.XUnit;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Archive group of the Ctrl+F palette.</summary>
public class ArchiveSearchTests
{
    private static readonly SearchCandidate Matrix = new(603, TitleKind.Movie, "The Matrix", null, 1999, 50, 8.2, null, null);

    private readonly FakeLibrary _library = new();
    private readonly FakeSearch _search = new();
    private readonly ManualClock _clock = new();
    private readonly List<string> _calls = [];

    private SearchPaletteViewModel Palette(bool owner = true) => new(
        _search, _library, Posters.None(),
        new PaletteActions(
            id => _calls.Add($"title:{id}"), (id, kind) => _calls.Add($"online:{id}:{kind}"), () => { }, () => Task.CompletedTask, () => { }),
        new ActivityHub(), _clock, () => { }, owner: owner ? _library : null);

    private void Archive(int id, string name, int? tmdbId = null, TitleKind kind = TitleKind.Movie) =>
        _library.ArchivedTitles.Add(new ArchivedTitle(
            FakeLibrary.Card(id, name, kind) with { TmdbId = tmdbId, Archive = new ArchiveState(new DateTime(2026, 5, 1), false) }, 0, 0));

    private static async Task TypeAsync(SearchPaletteViewModel palette, string text)
    {
        palette.Query = text;
        await Ui.WaitUntil(() => palette.LibraryTask.IsCompleted);
    }

    private async Task PauseAsync(SearchPaletteViewModel palette)
    {
        _clock.Advance(SearchPaletteViewModel.OnlineDelay);
        await Ui.WaitUntil(() => palette.Settled.IsCompleted);
    }

    [AvaloniaFact]
    public async Task ArchivedTitles_ShowPerKeystroke_InAGroupAfterTheLibrary()
    {
        _library.LocalSearch = _ => [FakeLibrary.Card(1, "The Matrix Reloaded")];
        Archive(2, "The Matrix");
        var palette = Palette();

        await TypeAsync(palette, "matr");

        Assert.Equal(["Movies", "The Matrix Reloaded", "Archive", "The Matrix"], palette.Rows.Select(r => r.Text));
        Assert.Empty(_search.Queries); // nothing was asked online
        Assert.Equal("2000", palette.Rows[^1].Detail); // no "Library" on it
        palette.Rows[^1].OpenCommand.Execute(null);
        Assert.Equal(["title:2"], _calls);
    }

    [AvaloniaFact]
    public async Task AnOnlineResultForAnArchivedTitle_IsListedOnce_AndOpensItsPage()
    {
        Archive(2, "Matrix (1999)", tmdbId: 603); // renamed, so the text below doesn't find it
        _search.Candidates.Add(Matrix);
        var palette = Palette();

        await TypeAsync(palette, "the ma");
        Assert.DoesNotContain(palette.Rows, r => r.Text == "Archive");
        await PauseAsync(palette);

        Assert.Equal(["Archive", "The Matrix"], palette.Rows.Select(r => r.Text));
        palette.Rows[^1].OpenCommand.Execute(null);
        Assert.Equal(["title:2"], _calls);
    }

    [AvaloniaFact]
    public async Task ALongGroup_IsCutShort_AndASectionSearchKeepsToItsKind()
    {
        for (var i = 1; i <= 8; i++) Archive(i, $"Film {i}");
        Archive(9, "Film noir", kind: TitleKind.Show);
        var palette = Palette();

        await TypeAsync(palette, "film");
        Assert.Equal(6, palette.Rows.Count); // the heading, four titles and "Show 5 more"
        palette.Rows[^1].OpenCommand.Execute(null);
        Assert.Equal(10, palette.Rows.Count);

        await TypeAsync(palette, "> search shows");
        palette.Rows.Single(r => r.Text == "Search shows").OpenCommand.Execute(null);
        await TypeAsync(palette, "film");
        Assert.Equal(["Archive", "Film noir"], palette.Rows.Select(r => r.Text));
    }

    [AvaloniaFact]
    public async Task AViewer_HasNoArchiveGroup()
    {
        Archive(2, "The Matrix");
        var palette = Palette(owner: false);

        await TypeAsync(palette, "matr");

        Assert.DoesNotContain(palette.Rows, r => r.Text == "Archive");
    }
}
