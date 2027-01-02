using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Folders page where folders hold something else than movies and shows, over the real library.</summary>
public sealed class FoldersTypeTests : IDisposable
{
    private readonly ShellStack _stack = new();

    public void Dispose() => _stack.Dispose();

    private IOwnerLibrary Library => _stack.Services.GetRequiredService<IOwnerLibrary>();

    private async Task<FoldersViewModel> Open(params string[] files)
    {
        var root = _stack.MakeLibrary("Videos", files);
        var page = new FoldersViewModel(
            _stack.Library, _stack.Actions, _stack.Hub, () => Task.FromResult<string?>(root), _ => Task.FromResult(true),
            titles: () => _stack.Services.GetRequiredService<TitleServices>());
        await page.AddFolderCommand.ExecuteAsync(null);
        await Settle(page);
        return page;
    }

    private async Task Settle(FoldersViewModel page)
    {
        await _stack.Actions.WhenIdleAsync();
        await page.RefreshAsync();
        Ui.Flush();
    }

    [AvaloniaFact]
    public async Task VideosACameraNamed_AreOneRow_AndComeBackTogether()
    {
        var page = await Open("Heat (1995).mkv", @"Phone\IMG_0001.MOV", @"Phone\IMG_0002.MOV", @"Phone\IMG_0003.MOV");
        var row = Assert.Single(page.Folders[0].Ignored);
        Assert.Equal("3 camera videos", row.Name);
        Assert.False(row.IsOne); // nothing to move or delete as one

        await page.AddBackCommand.ExecuteAsync(row);
        await Settle(page);
        Assert.Empty(page.Folders[0].Ignored);
        await _stack.Actions.WhenIdleAsync();
        Assert.Empty(Library.Folders()[0].NotMedia ?? []);
    }

    [AvaloniaFact]
    public async Task AMarkedFolder_IsListedWithItsType_AndMoviesAndShowsTakesItBack()
    {
        var page = await Open("Heat (1995).mkv", @"Clips\one.mkv", @"Clips\two.mkv");
        var folder = page.Folders[0];
        Assert.False(folder.ShowsType); // nothing to choose without an Other media page
        Assert.False(folder.HasMarked);

        Library.SetFolderContents(folder.Id, "Clips", FolderContents.Ignored);
        await Settle(page);
        var clips = Assert.Single(page.Folders[0].Marked);
        Assert.Equal(("Clips", "2 videos", FolderKind.Ignored), (clips.Name, clips.CountText, clips.Type.Kind));
        Assert.Equal([FolderKind.Titles, FolderKind.Ignored], clips.Type.Kinds);
        Assert.Empty(page.Folders[0].Ignored);

        clips.Type.Kind = FolderKind.Titles;
        await Ui.WaitUntil(() => Library.Folders()[0].Marked is null or { Count: 0 });
        await Settle(page);
        Assert.False(page.Folders[0].HasMarked);
    }
}
