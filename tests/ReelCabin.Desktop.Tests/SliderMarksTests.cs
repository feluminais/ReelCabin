using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>The app's slider: a mark for each step, with the one it is on longer and lit.</summary>
public sealed class SliderMarksTests
{
    [AvaloniaFact]
    public void EachStepHasAMark_TheOneItIsOnIsLit_AndTheUsualOneStandsOut()
    {
        var (window, slider) = Show(new Slider { Minimum = 75, Maximum = 135, TickFrequency = 5, Value = 120 }, usual: 100);
        try
        {
            var marks = Marks(slider).Layout(1);

            Assert.Equal(13, marks.Count);
            Assert.Equal(9, Assert.Single(marks.Index(), m => m.Item.Kind == MarkKind.Current).Index);
            Assert.Equal(5, Assert.Single(marks.Index(), m => m.Item.Kind == MarkKind.Usual).Index);
            Assert.Equal(marks.Max(m => m.Area.Height), marks[9].Area.Height);
            // Tapering towards the lit one from both sides
            Assert.True(marks[8].Area.Height > marks[7].Area.Height && marks[7].Area.Height > marks[6].Area.Height);
            Assert.Equal(marks[8].Area.Height, marks[10].Area.Height);
            // All inside the slider
            Assert.True(marks[0].Area.Left >= 0 && marks[^1].Area.Right <= slider.Bounds.Width);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AValueBetweenTwoSteps_LightsTheNearest_AndIsLeftAsItIs()
    {
        var (window, slider) = Show(new Slider { Minimum = 1, Maximum = 4, TickFrequency = 0.1, Value = 1.37 }, usual: 1);
        try
        {
            var marks = Marks(slider).Layout(1);

            Assert.Equal(31, marks.Count);
            Assert.Equal(4, Assert.Single(marks.Index(), m => m.Item.Kind == MarkKind.Current).Index);
            Assert.Equal(1.37, slider.Value);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public void Marks_FillWholeScreenPixels(double scale)
    {
        var (window, slider) = Show(new Slider { Minimum = 75, Maximum = 135, TickFrequency = 5, Value = 100 }, usual: 100);
        try
        {
            var marks = Marks(slider).Layout(scale);
            foreach (var edge in marks.SelectMany(m => new[] { m.Area.Left, m.Area.Right, m.Area.Top, m.Area.Bottom }))
                Assert.Equal(Math.Round(edge * scale), edge * scale, 0.001);
            Assert.Single(marks.Where(m => m.Kind != MarkKind.Current).Select(m => Math.Round(m.Area.Width, 3)).Distinct());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PressingAMark_PicksIt_DraggingFollows_AndTheArrowsMoveByOne()
    {
        var (window, slider) = Show(new Slider { Minimum = 75, Maximum = 135, TickFrequency = 5, Value = 100 }, usual: 100);
        try
        {
            var marks = Marks(slider).Layout(1);
            Point On(int mark) => slider.TranslatePoint(marks[mark].Area.Center, window)!.Value;

            window.MouseDown(On(2), MouseButton.Left);
            Assert.Equal(85, slider.Value);
            window.MouseMove(On(11), RawInputModifiers.LeftMouseButton);
            Assert.Equal(130, slider.Value);
            window.MouseUp(On(11), MouseButton.Left);
            window.MouseMove(On(4), RawInputModifiers.None);
            Assert.Equal(130, slider.Value);

            slider.Focus(NavigationMethod.Tab);
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
            Assert.Equal(125, slider.Value);
            window.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
            Assert.Equal(75, slider.Value);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(75)]
    [InlineData(135)]
    public void TheKeyboardFrame_LeavesTheLitMarkAtEitherEndInSight(double value)
    {
        var (window, slider) = Show(new Slider { Minimum = 75, Maximum = 135, TickFrequency = 5, Value = value }, usual: 100);
        try
        {
            var mark = Marks(slider).Layout(1).Single(m => m.Kind == MarkKind.Current).Area;
            var middle = slider.TranslatePoint(mark.Center, window)!.Value;
            var unfocused = Pixel(window, middle);

            slider.Focus(NavigationMethod.Tab);
            Ui.Flush();

            Assert.NotEqual(SKColors.Black, unfocused);
            Assert.Equal(unfocused, Pixel(window, middle));
            // The frame itself, beside the mark and outside the slider
            var beside = slider.TranslatePoint(new Point(value == 75 ? -5 : slider.Bounds.Width + 5, mark.Center.Y), window)!.Value;
            Assert.NotEqual(SKColors.Black, Pixel(window, beside));
        }
        finally
        {
            window.Close();
        }
    }

    private static SKColor Pixel(Window window, Point at)
    {
        using var frame = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
        using var png = new MemoryStream();
        frame.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;
        using var pixels = SKBitmap.Decode(png);
        return pixels.GetPixel((int)at.X, (int)at.Y);
    }

    private static SliderMarks Marks(Slider slider) => slider.GetVisualDescendants().OfType<SliderMarks>().Single();

    private static (Window Window, Slider Slider) Show(Slider slider, double usual)
    {
        slider.Width = 140;
        SliderMarks.SetUsual(slider, usual);
        var window = new Window { Width = 400, Height = 200, Background = Brushes.Black, Content = new Panel { Children = { slider } } };
        window.Show();
        Ui.Flush();
        return (window, slider);
    }
}
