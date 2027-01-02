using Avalonia.Headless.XUnit;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>"Not a movie or show" for one video, many, or the whole folder they are in.</summary>
public class SetAsideTests
{
    private readonly CardWorld _world = new();

    private TitleServices Services => field ??= _world.Services();

    private static FolderAround Folder(string name, int files, params string[] titles) => new(1, name, $@"D:\Videos\{name}", files, titles);

    [Fact]
    public void TheVideosThemselvesAreChosen_AndTheFoldersAroundThemAreOffered()
    {
        var question = new SetAsideViewModel("clip.mp4", 1, [Folder("2026", 1), Folder("Home", 40)], hasOtherMedia: true);
        Assert.Equal(["clip.mp4", "Home"], question.Choices.Select(c => c.Name)); // the folder with nothing else in it is the same choice
        Assert.Equal("Move 1 video", question.GoText);
        Assert.Equal("Files stay on disk.", question.Note);

        question.Choices[1].IsChosen = true;
        Assert.False(question.Choices[0].IsChosen);
        Assert.Equal("Move 40 videos", question.GoText);
        Assert.Equal("Files stay on disk. Videos added to this folder later are included.", question.Note);
        question.ToIgnored = true;
        Assert.Equal("Ignore 40 videos", question.GoText);
        Assert.Equal(new SetAsideAnswer(question.Choices[1].Folder, false), question.Answer());
    }

    [Theory]
    [InlineData(1, "Heat leaves the library.")]
    [InlineData(3, "Heat, Alien and Dune leave the library.")]
    [InlineData(5, "Heat, Alien, Dune and 2 more leave the library.")]
    public void AFolderWithMatchedTitles_NamesThem_AndIsNotChosenUnasked(int count, string text)
    {
        var folder = Folder("Mixed", 9, [.. new[] { "Heat", "Alien", "Dune", "Dark", "Ronin" }.Take(count)]);
        var question = new SetAsideViewModel("3 videos", 3, [folder], hasOtherMedia: true, wholeFolder: true);
        Assert.Null(question.Chosen.Folder);
        Assert.Null(question.Leaving);

        question.Choices[1].IsChosen = true;
        Assert.Equal(text, question.Leaving);
    }

    [Fact]
    public void AskedAboutAFolder_TheFolderIsChosen()
    {
        var question = new SetAsideViewModel("3 videos", 3, [Folder("Home", 3)], hasOtherMedia: false, wholeFolder: true);
        Assert.Equal("Home", question.Chosen.Name);
        Assert.Equal(["", "3 videos"], question.Choices.Select(c => c.CountText)); // the first is called that
        Assert.Equal("Ignore 3 videos", question.GoText); // with no page to put them on
    }

    [AvaloniaFact]
    public async Task OneAnswer_TakesAllTheVideosOut_AndUndoBringsThemBack()
    {
        Assert.Equal(AsideOutcome.Done, await AsideActions.AskAsync(Services, "3 videos", [1, 2, 3]));
        Assert.Contains("aside:1,2,3:ignored", _world.Library.Edits);
        Assert.Equal("3 videos ignored", Services.Notice.Text);

        await Services.Notice.UndoCommand.ExecuteAsync(null);
        Assert.Contains("undo:3", _world.Library.Edits);
    }

    [AvaloniaFact]
    public async Task AWholeFolder_IsMarkedOnce()
    {
        _world.Library.Around.Add(Folder("Home", 120));
        await AsideActions.AskAsync(Services, "Home", [1, 2], wholeFolder: true);
        Assert.Equal(["folder:1:Home:Ignored"], _world.Library.Edits);
        Assert.Equal("120 videos ignored", Services.Notice.Text);
    }

    [AvaloniaFact]
    public async Task ACancelledQuestion_ChangesNothing()
    {
        _world.Titles.AsideAnswer = _ => null;
        Assert.Equal(AsideOutcome.Cancelled, await AsideActions.AskAsync(Services, "clip.mp4", [1]));
        Assert.Empty(_world.Library.Edits);
    }
}
