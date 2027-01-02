using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>A picture from this PC made into a poster: reading it, placing it, and the editor that does it.</summary>
public sealed class PhotoEditorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-photo-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---- Reading the file ----

    [AvaloniaFact]
    public void Load_ShrinksALargePicture_KeepsASmallOne_AndRefusesWhatIsNoPicture()
    {
        using (var large = PosterImport.Load(Posters.WritePng(_dir, "large.png", 3000, 1500)))
        {
            Assert.Equal((2400, 1200), (large.Width, large.Height));
        }

        using (var small = PosterImport.Load(Posters.WritePng(_dir, "small.png", 200, 300)))
        {
            Assert.Equal((200, 300), (small.Width, small.Height));
        }

        var text = Path.Combine(_dir, "not-a-picture.jpg");
        File.WriteAllText(text, "hello");
        Assert.Throws<InvalidDataException>(() => PosterImport.Load(text));
        var empty = Path.Combine(_dir, "empty.png");
        File.WriteAllBytes(empty, []);
        Assert.Throws<InvalidDataException>(() => PosterImport.Load(empty));
        var cut = Path.Combine(_dir, "cut.png"); // a good header, then nothing
        File.WriteAllBytes(cut, File.ReadAllBytes(Path.Combine(_dir, "large.png"))[..40]);
        Assert.Throws<InvalidDataException>(() => PosterImport.Load(cut));

        // A pasted picture, already read
        using (var pasted = PosterImport.Load(File.ReadAllBytes(Path.Combine(_dir, "large.png"))))
        {
            Assert.Equal((2400, 1200), (pasted.Width, pasted.Height));
        }

        Assert.Throws<InvalidDataException>(() => PosterImport.Load("hello"u8.ToArray()));
    }

    // ---- Placing the photo ----

    [Fact]
    public void AWidePhoto_FitsTheWidth_AndMovesOnlyUpAndDown()
    {
        var frame = new SKSize(200, 300);
        var wide = new SKSize(400, 200);

        Assert.Equal(SKRect.Create(0, 100, 200, 100), PosterPhoto.Place(wide, frame, new PhotoPlacement()));
        // Sideways it can't leave the frame's edges. Downwards it goes as far as the bottom edge.
        Assert.Equal(SKRect.Create(0, 200, 200, 100), PosterPhoto.Place(wide, frame, new PhotoPlacement(X: 0.9, Y: 2)));
    }

    [Fact]
    public void AZoomedPhoto_AlwaysCoversTheSideItOverflows()
    {
        var frame = new SKSize(200, 300);
        var wide = new SKSize(400, 200);

        // Twice the fit: 400 by 200, wider than the frame, so its left edge stops at the frame's.
        Assert.Equal(SKRect.Create(0, 50, 400, 200), PosterPhoto.Place(wide, frame, new PhotoPlacement(2, X: 1)));
        Assert.Equal(SKRect.Create(-200, 50, 400, 200), PosterPhoto.Place(wide, frame, new PhotoPlacement(2, X: -1)));
        // Past the largest zoom is the largest zoom.
        Assert.Equal(800, PosterPhoto.Place(wide, frame, new PhotoPlacement(10)).Width);
    }

    [Fact]
    public void Kept_PutsTheCentreWhereThePhotoCanBe()
    {
        var wide = new SKSize(400, 200);

        Assert.Equal(new PhotoPlacement(1, 0.5, 0.5), PosterPhoto.Kept(wide, new PhotoPlacement(0.2, 0.9, 0.5)));
    }

    [Fact]
    public void Render_FillsWhatThePhotoLeaves_WithTheColourOrTheBlurredPhoto()
    {
        using var photo = Solid(400, 200, SKColors.Red);

        using (var coloured = PosterPhoto.Render(photo, new PhotoPlacement(), PhotoFill.Colour, SKColors.Blue, 200, 300))
        {
            Assert.Equal(SKColors.Blue, coloured.GetPixel(100, 10));
            Assert.Equal(SKColors.Red, coloured.GetPixel(100, 150));
        }

        using var blurred = PosterPhoto.Render(photo, new PhotoPlacement(), PhotoFill.Blur, SKColors.Blue, 200, 300);
        Assert.Equal(SKColors.Red, blurred.GetPixel(100, 10));
    }

    [Fact]
    public void FromPicture_FitsAFoundPictureWholeOverItsBlur_AndRefusesWhatIsNoPicture()
    {
        using var wide = Solid(400, 200, SKColors.Red);
        using var encoded = wide.Encode(SKEncodedImageFormat.Png, 100);

        using var poster = SKBitmap.Decode(PosterPhoto.FromPicture(encoded.ToArray()));

        Assert.Equal((PosterPhoto.Width, PosterPhoto.Height), (poster.Width, poster.Height));
        Assert.Equal(SKColors.Red, poster.GetPixel(PosterPhoto.Width / 2, 10));
        Assert.Null(PosterPhoto.FromPicture("hello"u8.ToArray()));
        Assert.Null(PosterPhoto.FromPicture([]));
    }

    [Fact]
    public void Average_IsThePhotosColour()
    {
        using var photo = Solid(40, 20, new SKColor(10, 120, 200));

        var average = PosterPhoto.Average(photo);

        Assert.InRange(average.Red, 8, 12);
        Assert.InRange(average.Green, 118, 122);
        Assert.InRange(average.Blue, 198, 202);
    }

    // ---- The editor ----

    [AvaloniaFact]
    public async Task TheEditor_MovesAndFillsThePhoto_AndSavesThePoster()
    {
        using var photo = Solid(400, 200, SKColors.Red);
        var editor = new PhotoEditorViewModel(photo);
        var owner = new Window();
        owner.Show();

        var closed = new PhotoEditorDialog(editor).ShowDialog<bool>(owner);
        Ui.Flush();
        var dialog = Assert.IsType<PhotoEditorDialog>(Assert.Single(owner.OwnedWindows));
        dialog.UpdateLayout();
        Ui.Flush();
        var frame = dialog.FindControl<Border>("Frame")!;
        Assert.True(frame.IsFocused);
        var middle = frame.TranslatePoint(new Point(130, 195), dialog)!.Value;

        dialog.MouseDown(middle, MouseButton.Left);
        dialog.MouseMove(middle + new Point(40, 300), RawInputModifiers.LeftMouseButton);
        dialog.MouseUp(middle + new Point(40, 300), MouseButton.Left);
        Ui.Flush();

        // A wide photo at its fit only moves up and down, and stops at the bottom edge.
        Assert.Equal(0.5, editor.Placement.X);
        Assert.Equal(1 - (1 / 6.0), editor.Placement.Y, 3);

        dialog.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
        Assert.True(editor.Placement.Y < 1 - (1 / 6.0));

        // The wheel zooms freely. The arrows on the slider go on from there by one mark.
        editor.Zoom = 1.37;
        var slider = dialog.FindControl<Slider>("ZoomSlider")!;
        Ui.Flush();
        Assert.Equal(1.37, editor.Zoom);
        slider.Focus(NavigationMethod.Tab);
        dialog.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Assert.Equal(1.5, editor.Zoom, 6);
        dialog.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
        Assert.Equal(1, editor.Zoom);

        var white = editor.Swatches.Single(s => s.Name == "White");
        var swatch = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == white);
        swatch.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Same(white, editor.Swatch);
        Assert.True(white.IsSelected);
        Assert.False(editor.Swatches[0].IsSelected);

        dialog.FindControl<Button>("SaveButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(await closed);

        using var poster = SKBitmap.Decode(editor.ToPng());
        Assert.Equal((PosterPhoto.Width, PosterPhoto.Height), (poster.Width, poster.Height));
        Assert.Equal(new SKColor(0xF2, 0xF2, 0xF2), poster.GetPixel(PosterPhoto.Width / 2, 10));
        Assert.Equal(SKColors.Red, poster.GetPixel(PosterPhoto.Width / 2, PosterPhoto.Height - 100));
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public async Task ThePreview_MatchesTheSavedFraming_AtDisplayScaling(double scale)
    {
        using var photo = Solid(400, 200, SKColors.Red);
        var editor = new PhotoEditorViewModel(photo);
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = new PhotoEditorDialog(editor);
            dialog.SetRenderScaling(scale);
            var closed = dialog.ShowDialog<bool>(owner);
            dialog.UpdateLayout();
            editor.Choose(editor.Swatches[1]);
            editor.Zoom = 1.5;
            editor.MoveBy(0, -35, 260, 390);
            Ui.Flush();

            var image = dialog.FindControl<Image>("Preview")!;
            using var capture = Assert.IsAssignableFrom<Bitmap>(dialog.CaptureRenderedFrame());
            using var png = new MemoryStream();
            capture.Save(png, PngBitmapEncoderOptions.Default);
            png.Position = 0;
            using var preview = SKBitmap.Decode(png);
            var origin = image.TranslatePoint(new Point(0, 0), dialog)!.Value;
            var bounds = image.Bounds;

            dialog.FindControl<Button>("SaveButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(await closed);
            using var saved = SKBitmap.Decode(editor.ToPng());

            // The zoomed photo spans the middle half of the frame, shifted up by the drag.
            foreach (var (height, colour) in new[] { (0.21, SKColors.Red), (0.5, SKColors.Red), (0.73, SKColors.Black) })
            {
                var x = (int)((origin.X + (bounds.Width / 2)) * scale);
                var y = (int)((origin.Y + (bounds.Height * height)) * scale);
                Assert.Equal(colour, saved.GetPixel(saved.Width / 2, (int)(saved.Height * height)));
                Assert.Equal(colour, preview.GetPixel(x, y));
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void TheEditorsZoom_StaysBetweenTheWholePhotoAndFourTimesIt()
    {
        using var photo = Solid(400, 200, SKColors.Red);
        var editor = new PhotoEditorViewModel(photo);

        editor.ZoomBy(0.5);
        Assert.Equal(1, editor.Zoom);
        editor.Zoom = 9;
        Assert.Equal(PosterPhoto.MaxZoom, editor.Zoom);
    }

    private static SKBitmap Solid(int width, int height, SKColor colour)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(colour);
        return bitmap;
    }
}
