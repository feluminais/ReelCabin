using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>Default and per-collection folder colours, and using a poster as the collection photo.</summary>
public sealed class CollectionLookTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-look-").FullName;
    private readonly CardWorld _world = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SettingsStore Store() => new(Path.Combine(_dir, "settings.json"));

    private void Seed()
    {
        _world.Library.TitleCards.Add(FakeLibrary.Card(1, "Alien", poster: "/a.jpg"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(2, "Aliens", poster: "/a.jpg"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(3, "Prometheus"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(4, "Alien Earth", TitleKind.Show, poster: "/e.jpg"));
        _world.Library.TitleCards.Add(FakeLibrary.Card(5, "Heat", poster: "/h.jpg"));
        _world.AddCollection(1, "Alien saga", 1, 2, 3, 4);
        _world.AddCollection(2, "Drafts", 3);
    }

    private static CollectionTileViewModel Tile(CollectionsViewModel page, int id) =>
        page.Items.OfType<CollectionTileViewModel>().Single(t => t.Id == id);

    private string Stripes(string name, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        for (var x = 0; x < width; x++)
        for (var y = 0; y < height; y++)
            bitmap.SetPixel(x, y, x / 4 % 2 == 0 ? SKColors.White : SKColors.Black);
        var path = Path.Combine(_dir, name);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    [AvaloniaFact]
    public void EveryPresetStandsOutFromThePage_InEveryTheme()
    {
        foreach (var theme in Appearance.Named.Append(ThemeVariant.Light).Append(ThemeVariant.Dark))
        {
            Assert.True(Application.Current!.TryGetResource("PageBrush", theme, out var page));
            foreach (var (name, color) in FolderColors.Presets)
            {
                var ratio = Contrast(color, ((ISolidColorBrush)page!).Color);
                Assert.True(ratio >= 3, $"{name} on {theme.Key}: {ratio:0.00}");
            }
        }
    }

    [AvaloniaFact]
    public async Task ATile_WearsTheAppsLook_UntilItsCollectionHasItsOwn()
    {
        Seed();
        var store = Store();
        _world.CollectionLooks = new CollectionLooks(store);
        var page = await _world.Collections();
        Assert.Null(Tile(page, 1).Tint);

        store.Update(s => s with { CollectionTiles = new CollectionLook { Color = "#2F7CCB", Blur = 40 } });
        Ui.Flush();
        Assert.Equal(Color.Parse("#2F7CCB"), Tile(page, 1).Tint); // the page open behind Settings follows at once

        _world.Library.SetCollectionLook(1, new CollectionLook { Color = "#C9483F" });
        _world.Library.SetCollectionLook(2, new CollectionLook { Color = CollectionLook.ThemeColor, Blur = 0 });
        var before = Tile(page, 1);
        await page.RefreshAsync();

        Assert.Same(before, Tile(page, 1)); // repainted in place, so its pictures stay
        Assert.Equal(Color.Parse("#C9483F"), Tile(page, 1).Tint);
        Assert.Null(Tile(page, 2).Tint);
    }

    [AvaloniaFact]
    public async Task FolderColor_IsTriedOnACopy_AndStoredOnSave()
    {
        Seed();
        _world.Library.SetCollectionLook(1, new CollectionLook { Blur = 30 });
        var page = await _world.Collections();
        var tile = Tile(page, 1);
        var customization = tile.MenuEntries().Entry("Customization").Submenu!();
        var edits = _world.Library.Edits.Count;
        Color? onSample = null;
        _world.OnEditCollectionLook = look =>
        {
            Assert.False(look.Editor.CanReset);
            look.Editor.Choose(look.Editor.Swatches.Single(s => s.Name == "Teal"));
            onSample = look.Tile.Tint;
            return false;
        };

        await customization.Choose("Folder colour");
        Assert.Equal(Color.Parse("#1F8A8C"), onSample);
        Assert.Null(tile.Tint); // cancelled: the page's tile never changed
        Assert.Equal(edits, _world.Library.Edits.Count);

        _world.OnEditCollectionLook = look =>
        {
            look.Editor.Choose(look.Editor.Swatches.Single(s => s.Name == "Teal"));
            return true;
        };
        await customization.Choose("Folder colour");
        Assert.Contains("collectionlook:1:#1F8A8C:-", _world.Library.Edits);
        Assert.Equal(Color.Parse("#1F8A8C"), Tile(page, 1).Tint);

        // Back to the app's, and then nothing to store when nothing was changed.
        _world.OnEditCollectionLook = look =>
        {
            Assert.True(look.Editor.CanReset);
            look.Editor.Reset();
            Assert.False(look.Editor.CanReset);
            return true;
        };
        await customization.Choose("Folder colour");
        Assert.Contains("collectionlook:1:-:-", _world.Library.Edits);
        edits = _world.Library.Edits.Count;
        _world.OnEditCollectionLook = _ => true;
        await customization.Choose("Folder colour");
        Assert.Equal(edits, _world.Library.Edits.Count);
    }

    [Fact]
    public void ACollectionCanGoBackToTheTheme_WhileTheAppHasAColour()
    {
        var editor = new CollectionLookEditor(new CollectionLook(), new CollectionLook { Color = "#C9483F", Blur = 30 });
        Assert.Equal("Red", editor.Swatches.Single(s => s.IsSelected).Name);

        editor.Choose(editor.Swatches[0]);

        Assert.Equal(new CollectionLook { Color = CollectionLook.ThemeColor }, editor.Look);
        Assert.Null(editor.Tint);
    }

    [Fact]
    public void ACustomColour_FollowsTheFieldTheStripAndTheCode()
    {
        var editor = new CollectionLookEditor(new CollectionLook());
        var settled = 0;
        editor.Settled += () => settled++;

        editor.StartCustom(Color.Parse("#405670"));
        Assert.Equal("#405670", editor.Hex);
        Assert.Equal(new CollectionLook(), editor.Look); // opening the picker changes nothing

        editor.PickCustom(120, 1, 0.5);
        Assert.Equal(("#008000", 0), (editor.Look.Color, settled)); // a drag shows, and is kept when it ends
        Assert.True(editor.Swatches[^1] is { IsSelected: true, IsCustom: true });
        Assert.Equal("#008000", editor.Hex);

        editor.Hex = "#12";
        Assert.Equal("#008000", editor.Look.Color); // half typed
        editor.Hex = "c9483f";
        Assert.Equal(("#C9483F", 1), (editor.Look.Color, settled));
        Assert.Equal("Red", editor.Swatches.Single(s => s.IsSelected).Name);
        Assert.Equal("c9483f", editor.Hex); // what is being typed stays as typed
    }

    [AvaloniaFact]
    public async Task ACollectionPhoto_StaysSharpWithSavedBlur()
    {
        var path = Stripes("stripes.png", 200, 300);
        var withPhoto = CollectionTileViewModel.For(
            new CollectionView(1, "Alien saga", []) { PosterPath = path },
            new PosterLoader((_, _, _) => Task.FromResult<string?>(path)), _ => { });
        withPhoto.Wear(new CollectionLook { Blur = 100 }, new CollectionLook { Blur = 80 });
        var folder = new CollectionFolder { DataContext = withPhoto };
        var window = new Window { Width = 180, Height = 250, Content = folder };
        window.Show();
        withPhoto.RequestPoster();
        var image = folder.GetVisualDescendants().OfType<PosterImage>().Single();
        await Ui.WaitUntil(() => image.Image is not null);

        Assert.InRange(Spread(image.Image!), 200, 255);
        window.Close();
    }

    private static int Spread(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        using var pixels = SKBitmap.Decode(stream.ToArray());
        var row = Enumerable.Range(pixels.Width / 5, pixels.Width * 3 / 5).Select(x => (int)pixels.GetPixel(x, pixels.Height / 2).Red).ToList();
        return row.Max() - row.Min();
    }

    [AvaloniaFact]
    public async Task ATitlesPoster_BecomesTheCollectionsPhoto_AsACopy()
    {
        Seed();
        var poster = Stripes("large.png", 500, 750);
        var asked = new List<(string Path, int Width)>();
        var picker = new CollectionPosterPickerViewModel("Alien saga",
            (await Opened(1)).Items.OfType<PosterCardViewModel>(),
            new PosterLoader((path, width, _) =>
            {
                asked.Add((path, width));
                return Task.FromResult(width == PosterPhoto.Width ? null : poster); // the large one can't be had offline
            }),
            _world.Hub,
            picture =>
            {
                _world.Library.SetCollectionImage(1, picture);
                return Task.FromResult(true);
            });
        var closed = false;
        picker.CloseRequested += () => closed = true;
        Assert.Equal(["/a.jpg", "/e.jpg"], picker.Choices.Select(c => c.PosterPath)); // a poster two titles share is there once

        await picker.ChooseAsync(picker.Choices[0]);

        Assert.True(closed);
        Assert.Equal([("/a.jpg", PosterPhoto.Width), ("/a.jpg", PosterLoader.CardWidth)], asked);
        Assert.Contains(_world.Library.Edits, e => e.StartsWith("collectionimage:1:", StringComparison.Ordinal) && !e.EndsWith(":none", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task APosterThatCannotBeLoaded_KeepsTheDialogOpen()
    {
        Seed();
        var picker = new CollectionPosterPickerViewModel("Alien saga", (await Opened(1)).Items.OfType<PosterCardViewModel>(),
            Posters.None(), _world.Hub, _ => Task.FromResult(true));
        picker.CloseRequested += () => Assert.Fail("The dialog closed without a photo.");

        await picker.ChooseAsync(picker.Choices[0]);

        Assert.Equal("Couldn't load that poster. Choose a different one.", picker.Message);
    }

    [AvaloniaTheory]
    [InlineData(1, 1)]
    [InlineData(5, 4)]
    [InlineData(40, 4)]
    public void ThePosterWindow_IsFilledByItsColumns_WithOneGapBothWays(int count, int columns)
    {
        var titles = Enumerable.Range(1, count).Select(i =>
            PosterCardViewModel.Picture($"/p{i}.jpg", "A name far too long to fit under a poster of this width", Posters.None()));
        var dialog = new CollectionPosterDialog(new CollectionPosterPickerViewModel("Alien saga", titles, Posters.None(), _world.Hub, _ => Task.FromResult(true)));
        dialog.Show();
        Ui.Flush();
        dialog.UpdateLayout();

        Rect Place(Visual v) => new(v.TranslatePoint(default, dialog)!.Value, v.Bounds.Size);
        var shown = dialog.GetVisualDescendants().OfType<PosterChoice>().Where(c => c.IsEffectivelyVisible && Place(c).Y > 0)
            .OrderBy(c => Place(c).Y).ThenBy(c => Place(c).X).ToList();
        var row = shown.TakeWhile(c => Place(c).Y == Place(shown[0]).Y).ToList();
        Assert.Equal(columns, row.Count);
        Assert.Equal(Place(row[0]).X, dialog.Bounds.Width - Place(row[^1]).Right, 1.0); // the same margin on both sides
        var name = shown[0].GetVisualDescendants().OfType<TextBlock>().Last();
        Assert.True(name.TextLayout.TextLines[0].HasCollapsed);
        if (count > columns)
        {
            Assert.Equal(24, Place(row[0]).X);
            var gap = Place(row[1]).X - Place(row[0]).Right;
            Assert.Equal(gap, Place(shown[columns]).Y - Place(name).Bottom, 1.0);
        }

        dialog.Close();
    }

    [AvaloniaFact]
    public async Task ChoosePosterFromCollection_IsOfferedOnlyWithPostersInside_AndShowsThePhoto()
    {
        Seed();
        var page = await _world.Collections();
        Assert.DoesNotContain("Choose poster from collection", Tile(page, 2).MenuEntries().Entry("Customization").Submenu!().Headers());
        _world.OnChooseCollectionPoster = async picker =>
        {
            Assert.Equal("Alien saga", picker.Name);
            _world.Library.SetCollectionImage(1, [1]);
            await Task.CompletedTask;
        };

        await Tile(page, 1).MenuEntries().Entry("Customization").Submenu!().Choose("Choose poster from collection");
        await page.RefreshAsync();

        Assert.True(Tile(page, 1).HasPhoto);
    }

    [AvaloniaFact]
    public async Task ChooseDrawing_KeepsTheOneClicked_AsThePhoto()
    {
        Seed();
        var page = await _world.Collections();
        _world.OnChooseDrawing = async picker =>
        {
            Assert.Equal("Alien saga", picker.Name);
            await picker.ChooseAsync(picker.Sets[0].Choices[0].Drawing);
        };

        await Tile(page, 1).MenuEntries().Entry("Customization").Submenu!().Choose("Choose drawing");
        await page.RefreshAsync();

        Assert.True(Tile(page, 1).HasPhoto);
    }

    private async Task<CollectionsViewModel> Opened(int id)
    {
        var page = await _world.Collections();
        page.OpenCollection(id);
        return page;
    }

    // ---- Settings ----

    private SettingsViewModel Settings(SettingsStore store, AppCapabilities? capabilities = null) => new(
        store, new PlayerDetector(_ => false, () => [], _world.Hub), _world.Hub,
        browsePlayer: () => Task.FromResult<string?>(null), openUrl: _ => { }, capabilities: capabilities);

    [AvaloniaFact]
    public void Settings_KeepsTheAppsLook_ResetsIt_AndCountsItAsAChange()
    {
        var store = Store();
        var settings = Settings(store);
        var unchanged = settings.ModifiedCount;

        settings.CollectionTiles.Choose(settings.CollectionTiles.Swatches.Single(s => s.Name == "Green"));
        Assert.Equal(new CollectionLook { Color = "#3F8F50" }, Store().Load().CollectionTiles);
        Assert.Equal(unchanged + 1, settings.ModifiedCount);
        Assert.Equal("Green", Settings(Store()).CollectionTiles.Swatches.Single(s => s.IsSelected).Name);

        settings.ResetCollectionTilesCommand.Execute(null);
        Assert.Equal(new CollectionLook(), Store().Load().CollectionTiles);
        Assert.Equal(unchanged, settings.ModifiedCount);

        settings.CollectionTiles.Choose(settings.CollectionTiles.Swatches.Single(s => s.Name == "Red"));
        settings.ResetToDefaultsCommand.Execute(null);
        Assert.Equal(new CollectionLook(), Store().Load().CollectionTiles);
        Assert.Null(settings.CollectionTiles.Tint);
    }

    [AvaloniaFact]
    public void ASettingsFileWithoutCollectionTiles_OrWithOddOnes_StillLoads()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{ "ThemeId": "default" }""");
        Assert.Equal(new CollectionLook(), Settings(Store()).CollectionTiles.Look);

        File.WriteAllText(path, """{ "CollectionTiles": { "Color": "reddish", "Blur": 900 } }""");
        var editor = Settings(Store()).CollectionTiles;
        Assert.Null(editor.Tint);
        Assert.Null(editor.Look.Blur);
    }

    // ---- The controls ----

    private static (Window Window, CollectionLookEditor Editor) ShownEditor()
    {
        var editor = new CollectionLookEditor(new CollectionLook());
        var window = new Window { Width = 420, Height = 420, Content = new ColorPickerView { DataContext = editor } };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        return (window, editor);
    }

    [AvaloniaFact]
    public void DraggingTheField_ShowsEachColour_AndSettlesOnceAtTheEnd()
    {
        var (window, editor) = ShownEditor();
        editor.StartCustom(Color.Parse("#FF0000"));
        var settled = 0;
        editor.Settled += () => settled++;
        var field = window.GetVisualDescendants().OfType<ColorField>().Single();
        Point At(double x, double y) => field.TranslatePoint(new Point(field.Bounds.Width * x, field.Bounds.Height * y), window)!.Value;

        window.MouseDown(At(0.5, 0.5), MouseButton.Left);
        Assert.Equal("#804040", editor.Look.Color);
        window.MouseMove(new Point(-50, At(0, 0.5).Y)); // past the edge: the colour at the edge
        Assert.Equal("#808080", editor.Look.Color);
        Assert.Equal(0, settled);
        window.MouseUp(new Point(-50, At(0, 0.5).Y), MouseButton.Left);
        Assert.Equal(1, settled);
        window.Close();
    }

    [AvaloniaFact]
    public void TheArrowKeys_StepTheColour()
    {
        var (window, editor) = ShownEditor();
        editor.StartCustom(Color.Parse("#804040"));
        var strip = window.GetVisualDescendants().OfType<HueStrip>().Single();
        strip.Focus(NavigationMethod.Tab);

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);

        Assert.Equal(3, editor.Hue, 1.0);
        Assert.NotNull(strip.RingBrush); // the keyboard's place shows
        window.Close();
    }

    [AvaloniaFact]
    public void TheCustomFolder_OpensThePicker_AndAPresetNeedsOneClick()
    {
        var editor = new CollectionLookEditor(new CollectionLook());
        var view = new CollectionLookEditorView { DataContext = editor };
        var window = new Window { Width = 420, Height = 420, Content = view };
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        void Click(string name)
        {
            var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is FolderSwatch s && s.Name == name);
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Ui.Flush();
        }

        Click("Pink");
        Assert.Equal("#C94F8D", editor.Look.Color);

        Click("Custom");
        Assert.Equal("#C94F8D", editor.Hex); // the picker starts from the colour the folder has
        Assert.Equal("#C94F8D", editor.Look.Color);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SwatchOutlines_AndCollectionTilesControls_StayInsideEveryClip_AndDrawBothEdges()
    {
        static void AssertUnclipped(Visual target, TopLevel root)
        {
            var rect = new Rect(target.TranslatePoint(default, root)!.Value, target.Bounds.Size);
            for (var p = target.GetVisualParent(); p is not null && p != root; p = p.GetVisualParent())
            {
                if (!p.ClipToBounds) continue;
                var clip = new Rect(p.TranslatePoint(default, root)!.Value, p.Bounds.Size);
                var isScroll = p.GetType().Name.Contains("Scroll", StringComparison.Ordinal);
                Assert.True(rect.Left >= clip.Left - 0.5, $"{target.GetType().Name}#{target.Name} left {rect.Left} clipped by {p.GetType().Name}#{p.Name} left {clip.Left}");
                Assert.True(rect.Right <= clip.Right + 0.5, $"{target.GetType().Name}#{target.Name} right {rect.Right} clipped by {p.GetType().Name}#{p.Name} right {clip.Right}");
                if (!isScroll)
                {
                    Assert.True(rect.Top >= clip.Top - 0.5, $"{target.GetType().Name}#{target.Name} top {rect.Top} clipped by {p.GetType().Name}#{p.Name} top {clip.Top}");
                    Assert.True(rect.Bottom <= clip.Bottom + 0.5, $"{target.GetType().Name}#{target.Name} bottom {rect.Bottom} clipped by {p.GetType().Name}#{p.Name} bottom {clip.Bottom}");
                }
            }
        }

        static void AssertBothBorderSidesDrawn(TopLevel root, Button swatch, Color expected)
        {
            using var stream = new MemoryStream();
            root.CaptureRenderedFrame()!.Save(stream, new PngBitmapEncoderOptions());
            using var pixels = SKBitmap.Decode(stream.ToArray());
            var origin = swatch.TranslatePoint(default, root)!.Value;
            var midY = (int)Math.Round(origin.Y + (swatch.Bounds.Height / 2));
            var leftX = (int)Math.Round(origin.X + 1);
            var rightX = (int)Math.Round(origin.X + swatch.Bounds.Width - 2);
            var left = pixels.GetPixel(leftX, midY);
            var right = pixels.GetPixel(rightX, midY);
            Assert.InRange(Math.Abs(left.Red - expected.R) + Math.Abs(left.Green - expected.G) + Math.Abs(left.Blue - expected.B), 0, 20);
            Assert.InRange(Math.Abs(left.Red - right.Red) + Math.Abs(left.Green - right.Green) + Math.Abs(left.Blue - right.Blue), 0, 12);
        }

        var app = Application.Current!;
        var accent = ((ISolidColorBrush)app.FindResource(Appearance.Haze, "AccentBrush")!).Color;
        var focusRing = ((ISolidColorBrush)app.FindResource(Appearance.Haze, "SystemControlFocusVisualPrimaryBrush")!).Color;
        var model = new CollectionLookViewModel(CollectionTileViewModel.For(new CollectionView(1, "Drama", []), Posters.None(), _ => { }), new CollectionLook());
        var dialog = new CollectionLookDialog(model)
        {
            RequestedThemeVariant = Appearance.Haze,
        };
        dialog.Show();
        Ui.Flush();
        dialog.UpdateLayout();

        var dialogSwatches = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("swatch")).ToList();
        foreach (var swatch in dialogSwatches) AssertUnclipped(swatch, dialog);
        AssertBothBorderSidesDrawn(dialog, dialogSwatches[0], accent);

        model.Editor.Choose((FolderSwatch)dialogSwatches[6].DataContext!);
        dialogSwatches[6].Focus(NavigationMethod.Tab);
        Ui.Flush();
        dialog.UpdateLayout();
        AssertBothBorderSidesDrawn(dialog, dialogSwatches[6], focusRing);
        dialog.Close();

        using var stack = new ShellStack();
        var shell = stack.Services.GetRequiredService<MainWindowViewModel>();
        shell.NavigateCommand.Execute(MainWindowViewModel.SettingsPage);
        Ui.Arrive(shell);
        var win = new MainWindow { DataContext = shell, Width = 1100, Height = 800, RequestedThemeVariant = Appearance.Haze };
        win.Show();
        await Ui.WaitUntil(() => win.GetVisualDescendants().OfType<CollectionLookEditorView>().Any());
        Ui.Flush();
        win.UpdateLayout();

        var settingsSwatches = win.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("swatch")).ToList();
        foreach (var swatch in settingsSwatches) AssertUnclipped(swatch, win);
        foreach (var theme in win.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("themePick")))
            AssertUnclipped(theme, win);
        AssertUnclipped(win.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CollectionTilesResetButton"), win);

        var scroller = win.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "SettingsScroller");
        var part = win.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "CollectionTilesPart");
        scroller.Offset = new Vector(0, part.TranslatePoint(default, (Visual)scroller.Content!)!.Value.Y - 24);
        Ui.Flush();
        win.UpdateLayout();
        AssertBothBorderSidesDrawn(win, settingsSwatches[0], accent);
        win.Close();
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte c)
        {
            var v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));

        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
