using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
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

/// <summary>The colour and blur of collection tiles, for the app and for one collection, and a poster of a collection as its photo.</summary>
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
        Assert.Equal(0, Tile(page, 1).Blur);

        store.Update(s => s with { CollectionTiles = new CollectionLook { Color = "#2F7CCB", Blur = 40 } });
        Ui.Flush();
        Assert.Equal(Color.Parse("#2F7CCB"), Tile(page, 1).Tint); // the page open behind Settings follows at once
        Assert.Equal(40, Tile(page, 1).Blur);

        _world.Library.SetCollectionLook(1, new CollectionLook { Color = "#C9483F" });
        _world.Library.SetCollectionLook(2, new CollectionLook { Color = CollectionLook.ThemeColor, Blur = 0 });
        var before = Tile(page, 1);
        await page.RefreshAsync();

        Assert.Same(before, Tile(page, 1)); // repainted in place, so its pictures stay
        Assert.Equal((Color.Parse("#C9483F"), 40), (Tile(page, 1).Tint, Tile(page, 1).Blur));
        Assert.Equal(((Color?)null, 0), (Tile(page, 2).Tint, Tile(page, 2).Blur));
    }

    [AvaloniaFact]
    public async Task FolderLook_IsTriedOnACopy_AndStoredOnSave()
    {
        Seed();
        var page = await _world.Collections();
        var tile = Tile(page, 1);
        Color? onSample = null;
        _world.OnEditCollectionLook = look =>
        {
            look.Editor.Choose(look.Editor.Swatches.Single(s => s.Name == "Teal"));
            onSample = look.Tile.Tint;
            return false;
        };

        await tile.MenuEntries().Choose("Folder look");
        Assert.Equal(Color.Parse("#1F8A8C"), onSample);
        Assert.Null(tile.Tint); // cancelled: the page's tile never changed
        Assert.DoesNotContain(_world.Library.Edits, e => e.StartsWith("collectionlook", StringComparison.Ordinal));

        _world.OnEditCollectionLook = look =>
        {
            look.Editor.Choose(look.Editor.Swatches.Single(s => s.Name == "Teal"));
            return true;
        };
        await tile.MenuEntries().Choose("Folder look");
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
        await tile.MenuEntries().Choose("Folder look");
        Assert.Contains("collectionlook:1:-:-", _world.Library.Edits);
        var edits = _world.Library.Edits.Count;
        _world.OnEditCollectionLook = _ => true;
        await tile.MenuEntries().Choose("Folder look");
        Assert.Equal(edits, _world.Library.Edits.Count);
    }

    [Fact]
    public void ACollectionCanGoBackToTheTheme_WhileTheAppHasAColour()
    {
        var editor = new CollectionLookEditor(new CollectionLook(), new CollectionLook { Color = "#C9483F", Blur = 30 });
        Assert.Equal("Red", editor.Swatches.Single(s => s.IsSelected).Name);
        Assert.Equal((30, "30%"), (editor.BlurPercent, editor.BlurText));

        editor.Choose(editor.Swatches[0]);
        editor.Blur = 0;

        Assert.Equal(new CollectionLook { Color = CollectionLook.ThemeColor, Blur = 0 }, editor.Look);
        Assert.Null(editor.Tint);
        Assert.Equal("Off", editor.BlurText);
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
    public async Task ABlurredPicture_IsMadeOnce_AndTheSharpOneStaysUntilItIsThere()
    {
        var path = Stripes("stripes.png", 200, 300);
        var image = new PosterImage { DecodeWidth = 100, LocalPath = path };
        var window = new Window { Width = 100, Height = 150, Content = image };
        window.Show();
        await Ui.WaitUntil(() => image.Image is not null);
        var sharp = image.Image!;

        image.Blur = 50;
        Assert.Same(sharp, image.Image);
        await Ui.WaitUntil(() => !ReferenceEquals(image.Image, sharp));
        Assert.Equal(sharp.PixelSize, image.Image!.PixelSize);
        Assert.False(image.IsFadingIn);
        Assert.InRange(Spread(image.Image), 0, 40); // the black and white stripes run into one grey

        var other = new PosterImage { DecodeWidth = 100, LocalPath = path, Blur = 50 };
        var second = new Window { Width = 100, Height = 150, Content = other };
        second.Show();
        Assert.Same(image.Image, other.Image); // the cached one, drawn at once
        second.Close();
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
        Assert.DoesNotContain("Choose poster from collection", Tile(page, 2).MenuEntries().Headers());
        _world.OnChooseCollectionPoster = async picker =>
        {
            Assert.Equal("Alien saga", picker.Name);
            _world.Library.SetCollectionImage(1, [1]);
            await Task.CompletedTask;
        };

        await Tile(page, 1).MenuEntries().Choose("Choose poster from collection");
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
        settings.CollectionTiles.Blur = 20;
        Assert.Equal(new CollectionLook { Color = "#3F8F50", Blur = 20 }, Store().Load().CollectionTiles);
        Assert.Equal(unchanged + 1, settings.ModifiedCount);
        Assert.Equal("Green", Settings(Store()).CollectionTiles.Swatches.Single(s => s.IsSelected).Name);

        settings.ResetCollectionTilesCommand.Execute(null);
        Assert.Equal(new CollectionLook(), Store().Load().CollectionTiles);
        Assert.Equal(unchanged, settings.ModifiedCount);

        settings.CollectionTiles.Blur = 70;
        settings.ResetToDefaultsCommand.Execute(null);
        Assert.Equal(new CollectionLook(), Store().Load().CollectionTiles);
        Assert.Equal(0, settings.CollectionTiles.BlurPercent);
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
        Assert.Equal(100, editor.BlurPercent);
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
