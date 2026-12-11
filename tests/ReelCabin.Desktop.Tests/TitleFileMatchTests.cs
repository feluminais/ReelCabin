using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>A file's own match, from its row's menu: "Set episode" and "Fix match for this file".</summary>
public class TitleFileMatchTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public TitleFileMatchTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub);
    }

    private static FileView Part(int number, int fileId) =>
        new(fileId, $"Big Score. Part {number}", $"Big Score. Part {number}.mkv", false, false, 0, 0, false, false, number);

    // Show 2. Specials: E01 in two parts (files 31, 32). Season 1: E01 (file 11), E02 with no file. Other files: 21.
    private async Task<TitleViewModel> Loaded()
    {
        FileView[] parts = [Part(1, 31), Part(2, 32)];
        var film = new EpisodeRow(301, 0, 1, "Bender's Big Score", null, 88, false, 31, false, 0, 0, false, false, parts);
        _library.Details[2] = FakeLibrary.Show(
            2, "Futurama",
            FakeLibrary.Season(2, 0, film),
            FakeLibrary.Season(2, 1, FakeLibrary.Episode(101, 1, 1, "Space Pilot 3000", 11), FakeLibrary.Episode(102, 1, 2, "The Series Has Landed", null)))
            with { Files = [new FileView(21, "Loose film", "Futurama/Loose film.mkv", false, false, 0, 0, false)] };
        var page = _t.Page(2);
        await page.RefreshAsync();
        return page;
    }

    private static EpisodeItem Row(TitleViewModel page, int id) =>
        page.Seasons.SelectMany(s => s.Episodes).SelectMany(e => e.Parts.Prepend(e)).Concat(page.Rows.OfType<EpisodeItem>()).First(r => r.Id == id);

    private static Task Choose(EpisodeItem row, string entry) => row.MatchMenu().Single(e => e.Header == entry).Run!();

    [AvaloniaFact]
    public async Task ARowWithOneFile_OffersSetEpisodeAndFixMatch()
    {
        var page = await Loaded();

        string[] both = ["Set episode", "Fix match for this file"];
        Assert.Equal(both, Row(page, 21).MatchMenu().Select(e => e.Header)); // a file with no episode
        Assert.Equal(both, Row(page, 101).MatchMenu().Select(e => e.Header)); // an episode in one file
        Assert.Equal(both, Row(page, 32).MatchMenu().Select(e => e.Header)); // one part of an episode
        Assert.Empty(Row(page, 301).MatchMenu()); // the episode in parts: its parts' rows offer them
        Assert.Empty(Row(page, 102).MatchMenu()); // no file
    }

    [AvaloniaFact]
    public async Task SetEpisode_LinksTheFileToTheEpisodeAndPartPicked()
    {
        var page = await Loaded();
        EpisodePickerViewModel? shown = null;
        _t.Dialogs = CardDialogs.None with
        {
            ChooseEpisode = picker =>
            {
                shown = picker;
                picker.SelectedSeason = picker.Seasons.Single(s => s.Name == "Specials");
                picker.PartIndex = 3;
                return Task.FromResult(picker.Answer);
            },
        };
        page = _t.Page(2);
        await page.RefreshAsync();

        await Choose(Row(page, 21), "Set episode");

        Assert.Equal("Loose film", shown!.FileName);
        Assert.Equal(["Specials", "Season 1"], shown.Seasons.Select(s => s.Name));
        Assert.Contains("episode:21:301:3", _library.Edits);
    }

    [AvaloniaTheory]
    [InlineData(true, new[] { "episode:21:301:1", "episode:22:301:2", "episode:23:301:3" })]
    [InlineData(false, new[] { "episode:21:301:1" })]
    public async Task SetEpisode_OnAFileNamedAsAPart_TakesTheOtherPartsAlong_UnlessUnticked(bool include, string[] expected)
    {
        await Loaded();
        _library.NamedParts = new NamedParts(1, [new PartFile(22, 2), new PartFile(23, 3)]);
        EpisodePickerViewModel? shown = null;
        _t.Dialogs = CardDialogs.None with
        {
            ChooseEpisode = picker =>
            {
                shown = picker;
                picker.SelectedSeason = picker.Seasons.Single(s => s.Name == "Specials");
                picker.IncludeOthers = include;
                return Task.FromResult(picker.Answer);
            },
        };
        var page = _t.Page(2);
        await page.RefreshAsync();

        await Choose(Row(page, 21), "Set episode");

        Assert.Equal(1, shown!.PartIndex); // the part number in the file's name
        Assert.True(shown.HasOthers);
        Assert.Equal("Also set the other 2 parts", shown.OthersText);
        Assert.Equal(expected, _library.Edits.Where(e => e.StartsWith("episode:", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task ThePicker_OffersTheOtherParts_OnlyWhileTheFileIsSetAsAPart()
    {
        await Loaded();
        var picker = new EpisodePickerViewModel("Loose film", _library.Details[2], 21, 1, new NamedParts(2, [new PartFile(22, 1)]));

        Assert.Equal("Also set the other part", picker.OthersText);
        Assert.Equal([new PartFile(22, 1)], picker.OthersToSet);

        picker.PartIndex = 0; // the whole episode
        Assert.False(picker.HasOthers);
        Assert.Empty(picker.OthersToSet);

        var alone = new EpisodePickerViewModel("Loose film", _library.Details[2], 21, 1, new NamedParts(2, []));
        Assert.False(alone.HasOthers);
        Assert.Equal(2, alone.PartIndex);

        // The story's other parts are on the film already: the picker opens there, not on the season listed.
        var joining = new EpisodePickerViewModel("Loose film", _library.Details[2], 21, 1, new NamedParts(3, [], EpisodeId: 301));
        Assert.Equal(new EpisodeAnswer(301, 3), joining.Answer);
    }

    [AvaloniaFact]
    public async Task SetEpisode_Cancelled_ChangesNothing()
    {
        var page = await Loaded();

        await Choose(Row(page, 21), "Set episode");

        Assert.DoesNotContain(_library.Edits, e => e.StartsWith("episode:", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task ThePicker_OpensOnTheEpisodeAndPartTheFileHasNow()
    {
        await Loaded();

        var part = new EpisodePickerViewModel("Big Score. Part 2", _library.Details[2], 32, listedSeason: 1);
        var whole = new EpisodePickerViewModel("Space Pilot", _library.Details[2], 11, listedSeason: 0);
        var loose = new EpisodePickerViewModel("Loose film", _library.Details[2], 21, listedSeason: 1);

        Assert.Equal(new EpisodeAnswer(301, 2), part.Answer);
        Assert.Equal(new EpisodeAnswer(101, null), whole.Answer);
        Assert.Equal("Season 1", loose.SelectedSeason!.Name); // the season the page lists
        Assert.Equal(new EpisodeAnswer(101, null), loose.Answer);
        Assert.Equal(["E01 Space Pilot 3000", "E02 The Series Has Landed"], loose.Episodes.Select(e => e.Label));
    }

    [AvaloniaFact]
    public async Task ThePicker_ChangingTheSeason_PicksItsFirstEpisode()
    {
        await Loaded();
        var picker = new EpisodePickerViewModel("Loose film", _library.Details[2], 21, listedSeason: 1);

        picker.SelectedSeason = picker.Seasons[0];

        Assert.Equal(new EpisodeAnswer(301, null), picker.Answer);
        Assert.True(picker.CanSave);
    }

    [AvaloniaTheory]
    [InlineData("Save", true)]
    [InlineData("Cancel", false)]
    public async Task TheDialog_ClosesWithThePick_OrNothing(string button, bool answered)
    {
        await Loaded();
        var owner = new Window();
        owner.Show();
        var picker = new EpisodePickerViewModel("Loose film", _library.Details[2], 21, listedSeason: 1);

        var asked = new Dialogs { Owner = owner }.ChooseEpisodeAsync(picker);
        Ui.Flush();
        var dialog = Assert.IsType<EpisodeDialog>(Assert.Single(owner.OwnedWindows));
        dialog.UpdateLayout();
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == button)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(answered ? new EpisodeAnswer(101, null) : null, await asked);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task FixMatchForAFile_MovesThatFileAlone_AndThePageStays()
    {
        await Loaded();
        var asked = new List<string>();
        _t.Dialogs = CardDialogs.None with
        {
            ChooseMatch = question =>
            {
                asked.Add(question.Name);
                return Task.FromResult<MatchAnswer?>(new MatchAnswer(new SearchCandidate(500, TitleKind.Movie, "Loose Film", null, 2007, 1, 7, null, null)));
            },
        };
        var page = _t.Page(2);
        await page.RefreshAsync();

        await Choose(Row(page, 21), "Fix match for this file");

        Assert.Equal(["Loose film"], asked);
        Assert.Contains("fixfile:21:500:Movie", _library.Edits);
        Assert.DoesNotContain(_library.Edits, e => e.StartsWith("fix:", StringComparison.Ordinal));
        Assert.Equal(0, _t.WentBack);
        Assert.Empty(_t.Replaced);
        Assert.False(page.ShowFiles); // the file left the show
    }

    [AvaloniaFact]
    public async Task FixMatchForAFile_Offline_SaysSoAndAsksNothing()
    {
        var page = await Loaded();
        _hub.SetOnline(false);

        await Choose(Row(page, 21), "Fix match for this file");

        Assert.NotNull(page.Notice);
        Assert.DoesNotContain(_library.Edits, e => e.StartsWith("fixfile:", StringComparison.Ordinal));
    }
}
