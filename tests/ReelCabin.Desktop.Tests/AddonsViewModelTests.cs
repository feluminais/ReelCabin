using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public sealed class AddonsViewModelTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("reelcabin-addons-page-").FullName;
    private readonly ActivityHub _hub = new(TimeProvider.System);
    private readonly AddonManager _addons;
    private readonly List<ConfirmPrompt> _asked = [];
    private readonly List<string> _opened = [];
    private string? _picked;
    private bool _answer = true;

    public AddonsViewModelTests() =>
        _addons = new AddonManager(Path.Combine(_root, "addons"), new SettingsStore(Path.Combine(_root, "settings.json")), "1.0.0", _hub);

    public async ValueTask DisposeAsync()
    {
        await _addons.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private AddonsViewModel Create() => new(
        _addons, _hub,
        pickFile: () => Task.FromResult(_picked),
        confirm: (prompt, _) =>
        {
            _asked.Add(prompt);
            return Task.FromResult(_answer);
        },
        openFolder: _opened.Add);

    private async Task<AddonsViewModel> WithOneAsync(string behaviour = "ok")
    {
        var page = Create();
        _picked = AddonPackages.Pack(_root, behaviour);
        await page.AddCommand.ExecuteAsync(null);
        Ui.Flush();
        return page;
    }

    [AvaloniaFact]
    public async Task ComingBack_LandsWhereTheViewerLeft()
    {
        var page = await WithOneAsync();
        var first = new AddonsView { DataContext = page };
        var window = new Window { Width = 400, Height = 120, Content = first };
        window.Show();
        Ui.Flush();
        first.FindControl<ScrollViewer>("Scroller")!.Offset = new Vector(0, 20);
        Ui.Flush();
        Assert.Equal(20, first.FindControl<ScrollViewer>("Scroller")!.Offset.Y);

        var back = new AddonsView { DataContext = page };
        window.Content = back;
        Ui.Flush();

        Assert.Equal(20, back.FindControl<ScrollViewer>("Scroller")!.Offset.Y);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Add_SaysItGetsFullAccessAndAsksFirst()
    {
        var page = await WithOneAsync();

        Assert.Equal(("Add \"Test module\" 1.2.0?", "Add"), (Assert.Single(_asked).Question, _asked[0].Yes));
        Assert.Contains("full access to this PC", _asked[0].Detail, StringComparison.Ordinal);
        var item = Assert.Single(page.Addons);
        Assert.Equal(("Test module", "Disable", null), (item.Name, item.ToggleLabel, item.Problem));
        Assert.StartsWith("1.2.0 · ", item.Summary, StringComparison.Ordinal);
        Assert.EndsWith(" · Enabled", item.Summary, StringComparison.Ordinal);
        Assert.False(page.ShowEmpty);
    }

    [AvaloniaFact]
    public async Task Add_AnsweredNo_AddsNothing()
    {
        _answer = false;

        var page = await WithOneAsync();

        Assert.Empty(page.Addons);
        Assert.True(page.ShowEmpty);
        Assert.Null(page.Message);
        Assert.Empty(_addons.All);
    }

    [AvaloniaFact]
    public async Task Add_PickerCancelled_DoesNothing()
    {
        var page = Create();

        await page.AddCommand.ExecuteAsync(null);

        Assert.Empty(_asked);
        Assert.Null(page.Message);
    }

    [AvaloniaFact]
    public async Task Add_AFileThatIsNoAddon_SaysSoWithoutAsking()
    {
        var page = Create();
        _picked = Path.Combine(_root, "notes.rcmod");
        await File.WriteAllTextAsync(_picked, "notes", TestContext.Current.CancellationToken);

        await page.AddCommand.ExecuteAsync(null);

        Assert.Empty(_asked);
        Assert.Equal("The file is damaged or isn't an addon.", page.Message);
    }

    [AvaloniaFact]
    public async Task Toggle_TurnsItOffAndOnWithoutAskingAgain()
    {
        var page = await WithOneAsync();
        var item = page.Addons[0];

        await page.ToggleCommand.ExecuteAsync(item);
        Assert.Equal(("Enable", true), (item.ToggleLabel, item.Summary.EndsWith(" · Disabled", StringComparison.Ordinal)));

        await page.ToggleCommand.ExecuteAsync(item);
        Assert.Equal("Disable", item.ToggleLabel);
        Assert.Same(item, Assert.Single(page.Addons));
        Assert.Single(_asked);
    }

    [AvaloniaFact]
    public async Task AFilePutInTheFolder_AsksWhenItIsTurnedOn()
    {
        Directory.CreateDirectory(_addons.Folder);
        File.Move(AddonPackages.Pack(_root, "ok"), Path.Combine(_addons.Folder, "test.rcmod"));
        await _addons.StartAsync(TestContext.Current.CancellationToken);
        var page = Create();
        Assert.Equal("Enable", Assert.Single(page.Addons).ToggleLabel);

        _answer = false;
        await page.ToggleCommand.ExecuteAsync(page.Addons[0]);
        Assert.Equal("Enable \"Test module\" 1.2.0?", Assert.Single(_asked).Question);
        Assert.Equal("Enable", page.Addons[0].ToggleLabel);

        _answer = true;
        await page.ToggleCommand.ExecuteAsync(page.Addons[0]);
        Assert.Equal("Disable", page.Addons[0].ToggleLabel);
    }

    [AvaloniaFact]
    public async Task OneThatDoesNotStart_SaysSoOnItsRowAndCanBeEnabled()
    {
        var page = await WithOneAsync("throw-start");

        var item = Assert.Single(page.Addons);
        Assert.Equal(("Stopped working. Choose Enable to start it again.", "Enable", true), (item.Problem, item.ToggleLabel, item.CanToggle));
    }

    [AvaloniaFact]
    public async Task Remove_AsksThenDeletes()
    {
        var page = await WithOneAsync();

        await page.RemoveCommand.ExecuteAsync(page.Addons[0]);

        Assert.Equal("Remove \"Test module\"?", _asked[^1].Question);
        Assert.Empty(page.Addons);
        Assert.True(page.ShowEmpty);
        Assert.Empty(Directory.GetFiles(_addons.Folder));
    }

    [AvaloniaFact]
    public async Task OpenFolder_MakesItFirst()
    {
        var page = Create();

        await page.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal([_addons.Folder], _opened);
        Assert.True(Directory.Exists(_addons.Folder));
    }

    [AvaloniaTheory]
    [InlineData(900)]
    [InlineData(420)]
    public async Task View_ShowsTheRowAndItsButtonsAtBothWidths(double width)
    {
        var page = await WithOneAsync();
        var window = new Window { Content = new AddonsView { DataContext = page }, Width = width, Height = 500 };
        window.Show();
        Ui.Flush();

        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        Assert.Equal(["Open addons folder", "Add addon", "Disable", "Remove"], buttons.Select(AutomationProperties.GetName));
        Assert.All(buttons, b =>
        {
            var right = b.TranslatePoint(new Avalonia.Point(b.Bounds.Width, 0), window)!.Value.X;
            Assert.InRange(right, 1, width);
        });
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(1100)]
    [InlineData(420)]
    public void View_WithNoAddons_SaysSoInTheMiddle(double width)
    {
        var window = new Window { Content = new AddonsView { DataContext = Create() }, Width = width, Height = 500 };
        window.Show();
        try
        {
            Ui.Flush();
            Frames.Save(window, $"addons-empty-{width}");

            var texts = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && t.Text is "No addons yet" or "Add an .rcmod file.").ToList();
            Assert.Equal(2, texts.Count);
            Assert.All(texts, t => Assert.Equal(width / 2, t.TranslatePoint(new Point(t.Bounds.Width / 2, 0), window)!.Value.X, 1.0));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    [InlineData(Appearance.StarPlatinumId)]
    [InlineData(Appearance.HazeId)]
    [InlineData(Appearance.GruvboxId)]
    public async Task Sidebar_OpensThePage(string theme)
    {
        await using var world = new SharingWorld();
        var ct = TestContext.Current.CancellationToken;
        var addons = world.Services.GetRequiredService<AddonManager>();
        await addons.AddAsync(await addons.ReadAsync(AddonPackages.Pack(_root, "ok"), ct), ct);
        await addons.AddAsync(await addons.ReadAsync(AddonPackages.Pack(_root, "throw-start", manifest =>
        {
            manifest["id"] = "other";
            manifest["name"] = "Another module";
        }), ct), ct);
        var shell = world.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = shell, Width = 1100, Height = 700, RequestedThemeVariant = Appearance.Resolve(theme) };
        window.Show();
        try
        {
            shell.NavigateCommand.Execute(MainWindowViewModel.AddonsPage);
            Ui.Arrive(shell);

            var page = Assert.IsType<AddonsViewModel>(shell.CurrentPage);
            Assert.Equal(["Another module", "Test module"], page.Addons.Select(item => item.Name).Order());
            Assert.Equal(2, window.GetVisualDescendants().OfType<AddonsView>().Single().GetVisualDescendants().OfType<Button>()
                .Count(button => AutomationProperties.GetName(button) == "Remove"));
            Frames.Save(window, $"addons-{theme}");
        }
        finally
        {
            window.Close();
        }
    }
}
