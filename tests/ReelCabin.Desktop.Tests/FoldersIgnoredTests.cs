using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>The Folders page's Ignored group: its one reason, its folding, and moving, deleting and adding back what it lists.</summary>
public sealed class FoldersIgnoredTests : IDisposable
{
    private readonly ShellStack _stack = new();
    private readonly List<ConfirmPrompt> _asked = [];
    private readonly List<string> _recycled = [];
    private readonly List<string> _copied = [];
    private readonly List<string?> _pickedFrom = [];
    private bool _answer = true;
    private string? _target;

    public FoldersIgnoredTests() =>
        _stack.Services.GetRequiredService<LocalLibrary>().SendToBin = path =>
        {
            _recycled.Add(path);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
            return RecycleResult.Recycled;
        };

    public void Dispose() => _stack.Dispose();

    private async Task<(FoldersViewModel Page, string Root)> Open(params string[] files)
    {
        var root = _stack.MakeLibrary("Downloads", files);
        var page = new FoldersViewModel(
            _stack.Library, _stack.Actions, _stack.Hub, () => Task.FromResult<string?>(root),
            prompt =>
            {
                _asked.Add(prompt);
                return Task.FromResult(_answer);
            },
            pickTarget: startIn =>
            {
                _pickedFrom.Add(startIn);
                return Task.FromResult(_target);
            },
            copy: text =>
            {
                _copied.Add(text);
                return Task.CompletedTask;
            });
        await page.AddFolderCommand.ExecuteAsync(null);
        await Settle(page);
        return (page, root);
    }

    private async Task Settle(FoldersViewModel page)
    {
        await _stack.Actions.WhenIdleAsync();
        await page.RefreshAsync();
        Ui.Flush();
    }

    private async Task Mark(FoldersViewModel page, string relPath)
    {
        var file = _stack.Services.GetRequiredService<FileStore>().ByFolder(page.Folders[0].Id).Single(f => f.RelPath == relPath);
        _stack.Services.GetRequiredService<IOwnerLibrary>().SetAside([file.Id], other: false);
        await Settle(page);
    }

    private static IgnoredItem Item(FoldersViewModel page, string name) => page.Folders[0].Ignored.Single(i => i.Name == name);

    [AvaloniaFact]
    public async Task TheReasonIsSaidOnce_AndOnARowOnlyWhereItDiffers()
    {
        var (page, _) = await Open("Heat (1995).mkv", @"Extras\bonus.mkv", @"GTA IV\setup.exe", @"Photoscape\readme.txt");
        var folder = page.Folders[0];
        Assert.Equal(("Ignored (2)", "no video"), (folder.IgnoredTitle, folder.IgnoredReason));
        Assert.All(folder.Ignored, i => Assert.Null(i.Note));

        await Mark(page, @"Extras\bonus.mkv");

        Assert.Equal(["bonus.mkv", "GTA IV", "Photoscape"], folder.Ignored.Select(i => i.Name));
        Assert.Equal("Ignored (3)", folder.IgnoredTitle);
        Assert.Equal(["Not a movie or show · Extras", null, null], folder.Ignored.Select(i => i.Note));
    }

    [AvaloniaFact]
    public async Task OnlyMarkedFiles_GiveTheHeadingTheirReason()
    {
        var (page, _) = await Open("Heat (1995).mkv", "bonus.mkv");
        await Mark(page, "bonus.mkv");

        Assert.Equal("not a movie or show", page.Folders[0].IgnoredReason);
        Assert.Null(Assert.Single(page.Folders[0].Ignored).Note);
    }

    [AvaloniaFact]
    public async Task Extras_SayWhatTheyAre_AndCanBeAddedBack()
    {
        var (page, _) = await Open(@"Heat\Heat (1995).mkv", @"Heat\Heat-trailer.mkv", "bonus.mkv");
        var folder = page.Folders[0];
        Assert.Equal(("Ignored (1)", "trailers and extras"), (folder.IgnoredTitle, folder.IgnoredReason));
        Assert.Equal("Heat", Item(page, "Heat-trailer.mkv").Note);

        await Mark(page, "bonus.mkv");

        Assert.Equal("not a movie or show", folder.IgnoredReason);
        Assert.Equal("Extra · Heat", Item(page, "Heat-trailer.mkv").Note);
        Assert.Null(Item(page, "bonus.mkv").Note);

        await page.AddBackCommand.ExecuteAsync(Item(page, "Heat-trailer.mkv"));
        await Settle(page);

        Assert.Equal(["bonus.mkv"], folder.Ignored.Select(i => i.Name));
    }

    [AvaloniaFact]
    public async Task ALongList_StartsFolded_AndStaysAsChosenOverAReload()
    {
        var (page, _) = await Open([.. Enumerable.Range(1, 7).Select(i => $@"App {i}\readme.txt")]);
        var folder = page.Folders[0];
        Assert.False(folder.IsIgnoredOpen);

        folder.ToggleIgnoredCommand.Execute(null);
        var list = folder.Ignored;
        await Settle(page);

        Assert.True(folder.IsIgnoredOpen);
        Assert.Same(list, folder.Ignored); // an unchanged list keeps its place on screen
    }

    [AvaloniaFact]
    public async Task Delete_NamesTheItemAndItsFiles_AndAsksFirst()
    {
        var (page, root) = await Open("Heat (1995).mkv", @"GTA IV\setup.exe", @"GTA IV\data\one.dat", @"Photoscape\readme.txt");
        _answer = false;
        await page.DeleteIgnoredCommand.ExecuteAsync(Item(page, "GTA IV"));

        var asked = Assert.Single(_asked);
        Assert.Equal(("Delete \"GTA IV\"?", "2 files (0 B) go to the Recycle Bin.", "Delete"), (asked.Question, asked.Detail, asked.Yes));
        Assert.Empty(_recycled);

        _answer = true;
        await page.DeleteIgnoredCommand.ExecuteAsync(Item(page, "GTA IV"));
        Assert.Equal([Path.Combine(root, "GTA IV")], _recycled);
        Assert.Equal(["Photoscape"], page.Folders[0].Ignored.Select(i => i.Name));
        Assert.Null(page.Message);
    }

    [AvaloniaFact]
    public async Task Delete_ThatCantBeDone_SaysWhy_WithoutAsking()
    {
        var (page, root) = await Open("Heat (1995).mkv", @"GTA IV\setup.exe");
        File.WriteAllBytes(Path.Combine(root, "GTA IV", "trailer.mkv"), []);

        await page.DeleteIgnoredCommand.ExecuteAsync(Item(page, "GTA IV"));

        Assert.Contains("has a video in it now", page.Message);
        Assert.Empty(_asked);
        Assert.Empty(_recycled);
    }

    [AvaloniaFact]
    public async Task Move_AsksForAFolder_AndARefusalLeavesTheRow()
    {
        var (page, root) = await Open("Heat (1995).mkv", @"GTA IV\setup.exe");
        await page.MoveIgnoredCommand.ExecuteAsync(Item(page, "GTA IV")); // the picker was cancelled
        Assert.True(Directory.Exists(Path.Combine(root, "GTA IV")));
        Assert.Null(page.Message);

        _target = _stack.MakeLibrary("Games", @"GTA IV\mine.txt");
        await page.MoveIgnoredCommand.ExecuteAsync(Item(page, "GTA IV"));
        Assert.Equal("That folder already has a \"GTA IV\".", page.Message);
        Assert.False(Item(page, "GTA IV").IsBusy);

        _target = _stack.MakeLibrary("Elsewhere");
        await page.MoveIgnoredCommand.ExecuteAsync(Item(page, "GTA IV"));
        Assert.Null(page.Message);
        Assert.True(File.Exists(Path.Combine(_target, "GTA IV", "setup.exe")));
        Assert.False(page.Folders[0].HasIgnored);
        Assert.Equal([root, root, root], _pickedFrom);
    }

    [AvaloniaFact]
    public async Task Move_StartsThePickerInTheFilesCurrentFolder()
    {
        var (page, root) = await Open("Heat (1995).mkv", @"Extras\bonus.mkv");
        await Mark(page, @"Extras\bonus.mkv");

        await page.MoveIgnoredCommand.ExecuteAsync(Item(page, "bonus.mkv"));

        Assert.Equal([Path.Combine(root, "Extras")], _pickedFrom);
    }

    [Theory]
    [InlineData(@"D:\Movies", @"D:\Movies")]
    [InlineData(@"D:\Media\Old\Movies", @"D:\Media\Old\Movies")]
    [InlineData(@"C:\Users\me\Videos\Media\Movies", @"C:\…\Media\Movies")]
    [InlineData(@"\\nas\share\a\b\c\Movies", @"\\nas\share\…\c\Movies")]
    [InlineData(@"D:\", @"D:\")]
    public void APathIsCutToItsDriveAndLastTwoFolders(string path, string shown) => Assert.Equal(shown, DiskPlace.Shorten(path));

    [AvaloniaFact]
    public async Task TheWholePath_IsInTheTip_AndAClickCopiesIt()
    {
        var (page, root) = await Open("Heat (1995).mkv", @"GTA IV\setup.exe");
        var item = Item(page, "GTA IV");

        await page.CopyPathCommand.ExecuteAsync(item);
        Assert.Equal($"{Path.Combine(root, "GTA IV")}\nCopied", item.PathTip);

        await page.CopyPathCommand.ExecuteAsync(page.Folders[0]);
        Assert.Equal([Path.Combine(root, "GTA IV"), root], _copied);
        Assert.Equal($"{Path.Combine(root, "GTA IV")}\nClick to copy", item.PathTip);
    }

    [AvaloniaFact]
    public async Task AfterADelete_TheFocusGoesToTheRowThatTookItsPlace()
    {
        var (page, _) = await Open("Heat (1995).mkv", @"App 1\a.txt", @"App 2\a.txt", @"App 3\a.txt");
        var window = new Window { Width = 900, Height = 600, Content = new FoldersView { DataContext = page } };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        var delete = window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.DataContext is IgnoredItem { Name: "App 2" } && AutomationProperties.GetName(b) == "Delete");
        delete.Focus(NavigationMethod.Tab);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Ui.WaitUntil(() => page.Folders[0].Ignored.Count == 2);
        await Ui.WaitUntil(() => window.FocusManager?.GetFocusedElement() is Button { DataContext: IgnoredItem { Name: "App 3" } });
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(440, false)]
    [InlineData(900, true)]
    public async Task AFoldersButtons_StandBesideItsName_WhereThereIsRoom(double width, bool beside)
    {
        var (page, _) = await Open("Heat (1995).mkv");
        var window = new Window { Width = width, Height = 600, Content = new FoldersView { DataContext = page } };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();

        var name = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Downloads");
        var remove = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Remove");
        var (nameTop, removeTop) = (name.TranslatePoint(default, window)!.Value.Y, remove.TranslatePoint(default, window)!.Value.Y);
        Assert.Equal(beside, removeTop < nameTop + 40);
        Assert.True(remove.TranslatePoint(new Point(remove.Bounds.Width, 0), window)!.Value.X <= width);
        window.Close();
    }

    [AvaloniaFact]
    public async Task HundredsOfIgnoredFolders_MakeRowsOnlyForWhatShows()
    {
        var library = new FakeLibrary();
        library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Films") with { IgnoredFolders = [.. Enumerable.Range(1, 2000).Select(i => $"App {i}")] });
        var page = new FoldersViewModel(library, new IdleFolderActions(), _stack.Hub, () => Task.FromResult<string?>(null), _ => Task.FromResult(true));
        await page.RefreshAsync();
        Ui.Flush();
        page.Folders[0].ToggleIgnoredCommand.Execute(null);
        var window = new Window { Width = 900, Height = 600, Content = new FoldersView { DataContext = page } };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();

        var rows = window.GetVisualDescendants().OfType<Button>().Count(b => AutomationProperties.GetName(b) == "Move");
        Assert.InRange(rows, 5, 30);
        window.Close();
    }
}
