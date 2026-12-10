using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>The keyboard focus outline of a collection tile follows the whole folder, tab included.</summary>
public class CollectionTileShapeTests
{
    private static readonly Color Accent = Color.Parse("#3B82F6");

    private static async Task<(CollectionTile Tile, Window Window)> Shown()
    {
        var world = new CardWorld();
        world.Library.TitleCards.Add(FakeLibrary.Card(1, "Heat"));
        world.AddCollection(1, "Drama", 1);
        var page = await world.Collections();
        var model = Assert.Single(page.Items.OfType<CollectionTileViewModel>());

        var tile = new CollectionTile
        {
            DataContext = model,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16),
        };
        var window = new Window { Width = 240, Height = 340, Content = tile };
        window.Resources["AccentBrush"] = new SolidColorBrush(Accent);
        window.Show();
        Ui.Flush();
        window.UpdateLayout();
        return (tile, window);
    }

    [AvaloniaFact]
    public async Task FocusOutline_FollowsTheTabAndDoesNotCutAcrossItsBase()
    {
        var (tile, window) = await Shown();
        try
        {
            var button = tile.GetVisualDescendants().OfType<Button>().First();
            var frame = tile.GetVisualDescendants().OfType<FolderShape>().Single(f => f.Classes.Contains("frame"));
            frame.Transitions = null;

            Assert.True(button.Focus(NavigationMethod.Tab));
            Ui.Flush();
            window.UpdateLayout();

            var origin = frame.TranslatePoint(default, window)!.Value;
            var ox = (int)Math.Round(origin.X);
            var oy = (int)Math.Round(origin.Y);
            var width = (int)Math.Round(frame.Bounds.Width);
            var height = (int)Math.Round(frame.Bounds.Height);

            using var bitmap = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
            using var png = new MemoryStream();
            bitmap.Save(png, PngBitmapEncoderOptions.Default);
            png.Position = 0;
            using var pixels = SKBitmap.Decode(png);

            // Top of the tab and its right side take the accent ring.
            Assert.True(IsAccent(pixels.GetPixel(ox + 32, oy + 1)), "tab top edge should carry the accent outline");
            Assert.True(IsAccent(pixels.GetPixel(ox + 63, oy + 9)), "tab right edge should carry the accent outline");

            // The base of the tab stays open into the folder body, with no line cutting across it.
            Assert.False(IsAccent(pixels.GetPixel(ox + 32, oy + 12)), "tab base must not be cut by an outline");
            Assert.False(IsAccent(pixels.GetPixel(ox + 32, oy + 13)), "tab base must not be cut by an outline");

            // Body top edge to the right of the tab, plus left, right, and bottom edges.
            Assert.True(IsAccent(pixels.GetPixel(ox + 100, oy + 13)), "body top edge should carry the accent outline");
            Assert.True(IsAccent(pixels.GetPixel(ox + 1, oy + 120)), "folder left edge should carry the accent outline");
            Assert.True(IsAccent(pixels.GetPixel(ox + width - 2, oy + height / 2)), "folder right edge should carry the accent outline");
            Assert.True(IsAccent(pixels.GetPixel(ox + width / 2, oy + height - 2)), "folder bottom edge should carry the accent outline");

            // Empty cutout above the body to the right of the tab has no outline.
            Assert.False(IsAccent(pixels.GetPixel(ox + 100, oy + 4)), "cutout beside tab must stay empty");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FolderHitTest_CoversTheTabAndBody_NotTheCutout()
    {
        var (tile, window) = await Shown();
        try
        {
            var folder = tile.GetVisualDescendants().OfType<FolderShape>().Single(f => f.Classes.Contains("folder"));

            Assert.True(folder.HitTest(new Point(32, 6)));
            Assert.True(folder.HitTest(new Point(100, 100)));
            Assert.False(folder.HitTest(new Point(100, 6)));
        }
        finally
        {
            window.Close();
        }
    }

    private static bool IsAccent(SKColor p) =>
        Math.Abs(p.Red - Accent.R) + Math.Abs(p.Green - Accent.G) + Math.Abs(p.Blue - Accent.B) < 30;
}
