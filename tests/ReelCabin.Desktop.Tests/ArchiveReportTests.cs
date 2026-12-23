using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Activity lines for titles that moved to the Archive or back on their own.</summary>
public class ArchiveReportTests
{
    private readonly ActivityHub _hub = new();

    private string[] Lines(ArchiveReason reason, params MovedTitle[] titles)
    {
        new ArchiveReport(_hub).Add(new ArchiveMove(reason, titles));
        return [.. _hub.Recent.Select(e => e.Message)];
    }

    private static MovedTitle[] Titles(int count) => [.. Enumerable.Range(1, count).Select(n => new MovedTitle(n, $"Title {n}", false))];

    [Theory]
    [InlineData(ArchiveReason.FilesDeleted, "Moved to Archive: Dune. Its files were deleted.")]
    [InlineData(ArchiveReason.FolderRemoved, "Moved to Archive: Dune. Its folder was removed.")]
    [InlineData(ArchiveReason.FileFound, "Back in the library: Dune. A file for it was found.")]
    public void OneTitle_IsNamed_WithALinkToIt(ArchiveReason reason, string expected)
    {
        Assert.Equal([expected], Lines(reason, new MovedTitle(7, "Dune", Hidden: false)));

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(ActivityLevel.Info, entry.Level);
        Assert.Equal(new ActivityLink("Go to title", "title:7"), Assert.Single(entry.Links!));
    }

    [Fact]
    public void ThreeTitles_HaveALineEach() => Assert.Equal(3, Lines(ArchiveReason.FilesDeleted, Titles(3)).Length);

    [Theory]
    [InlineData(ArchiveReason.FilesDeleted, "5 titles moved to Archive. Their files were deleted.")]
    [InlineData(ArchiveReason.FolderRemoved, "5 titles moved to Archive. Their folder was removed.")]
    [InlineData(ArchiveReason.FileFound, "5 titles are back in the library. Files for them were found.")]
    public void MoreTitles_ShareOneLine_WithALinkToTheArchiveTheyAreIn(ArchiveReason reason, string expected)
    {
        Assert.Equal([expected], Lines(reason, Titles(5)));

        var links = Assert.Single(_hub.Recent).Links ?? [];
        Assert.Equal(reason == ArchiveReason.FileFound ? [] : [new ActivityLink("Open Archive", "archive")], links);
    }

    [Fact]
    public void AHiddenTitle_IsCountedAndNotNamed() => Assert.Equal(
        ["Moved to Archive: Dune. Its files were deleted.", "1 hidden title moved to Archive. Its files were deleted."],
        Lines(ArchiveReason.FilesDeleted, new MovedTitle(7, "Dune", Hidden: false), new MovedTitle(8, "Secret", Hidden: true)));
}
