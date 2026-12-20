using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ReelCabin.Desktop.Tests.Support;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>The chevron of a heading that folds its part: opening turns it in place.</summary>
public class HeadingChevronTests
{
    // Drawn about four times its usual size, so a shift of a fraction of a pixel at the usual size shows.
    [AvaloniaFact]
    public void Opening_TurnsTheChevronAboutItsOwnMiddle()
    {
        var folded = InkMiddle(open: false);
        var open = InkMiddle(open: true);
        Assert.True(Math.Abs(folded.X - open.X) <= 1 && Math.Abs(folded.Y - open.Y) <= 1,
            $"folded at {folded}, open at {open}");
    }

    private static Point InkMiddle(bool open)
    {
        var chevron = new Avalonia.Controls.Shapes.Path { Classes = { "headingChevron" }, RenderTransformOrigin = RelativePoint.Center };
        chevron.Classes.Set("open", open);
        var window = new Window
        {
            Width = 120,
            Height = 120,
            Background = Brushes.Black,
            Content = new Viewbox
            {
                Classes = { "headingChevron" },
                Height = 64,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                Child = chevron,
            },
        };
        window.Show();
        try
        {
            Ui.Flush();
            using var frame = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
            using var png = new MemoryStream();
            frame.Save(png, PngBitmapEncoderOptions.Default);
            png.Position = 0;
            using var pixels = SKBitmap.Decode(png);

            int? left = null, right = null, top = null, bottom = null;
            for (var y = 0; y < pixels.Height; y++)
            {
                for (var x = 0; x < pixels.Width; x++)
                {
                    var p = pixels.GetPixel(x, y);
                    if (p.Red + p.Green + p.Blue < 120) continue;
                    left = Math.Min(left ?? x, x);
                    right = Math.Max(right ?? x, x);
                    top ??= y;
                    bottom = y;
                }
            }

            Assert.NotNull(top);
            return new Point((left!.Value + right!.Value) / 2.0, (top.Value + bottom!.Value) / 2.0);
        }
        finally
        {
            window.Close();
        }
    }
}
