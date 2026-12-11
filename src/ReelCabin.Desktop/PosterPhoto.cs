using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace ReelCabin.Desktop;

/// <summary>Where a photo sits in a poster: its zoom, 1 showing it whole, and its centre as fractions of the frame.</summary>
public sealed record PhotoPlacement(double Zoom = 1, double X = 0.5, double Y = 0.5);

/// <summary>What fills the part of the poster the photo leaves.</summary>
public enum PhotoFill
{
    Colour,

    /// <summary>The photo itself, enlarged to cover the poster and blurred.</summary>
    Blur,
}

/// <summary>
/// A photo made into a poster, the same way for the editor's preview and for the PNG that is kept: the fill, then
/// the photo at its placement.
/// </summary>
public static class PosterPhoto
{
    /// <summary>The size of the PNG kept: the largest poster the app asks TMDB for, so viewers fetch it the same way.</summary>
    public const int Width = 780;

    public const int Height = 1170;

    public const double MaxZoom = 4;

    /// <summary>
    /// Where the photo goes in a frame. A side larger than the frame always covers it, and a side smaller stays inside
    /// it, so the centre may not be where the placement asks.
    /// </summary>
    public static SKRect Place(SKSize photo, SKSize frame, PhotoPlacement placement)
    {
        var fit = Math.Min(frame.Width / photo.Width, frame.Height / photo.Height);
        var scale = fit * Math.Clamp(placement.Zoom, 1, MaxZoom);
        var (width, height) = (photo.Width * scale, photo.Height * scale);
        var x = Centre(placement.X * frame.Width, width, frame.Width);
        var y = Centre(placement.Y * frame.Height, height, frame.Height);
        return SKRect.Create((float)(x - (width / 2)), (float)(y - (height / 2)), (float)width, (float)height);
    }

    /// <summary>The placement with its centre where <see cref="Place"/> puts it, so a drag past an edge doesn't build up.</summary>
    public static PhotoPlacement Kept(SKSize photo, PhotoPlacement placement)
    {
        var frame = new SKSize(Width, Height);
        var rect = Place(photo, frame, placement);
        return placement with
        {
            Zoom = Math.Clamp(placement.Zoom, 1, MaxZoom),
            X = rect.MidX / frame.Width,
            Y = rect.MidY / frame.Height,
        };
    }

    /// <summary>The poster at this size.</summary>
    public static SKBitmap Render(SKBitmap photo, PhotoPlacement placement, PhotoFill fill, SKColor colour, int width, int height)
    {
        var poster = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(poster);
        using var image = SKImage.FromBitmap(photo);
        Draw(canvas, image, placement, fill, colour, width, height);
        return poster;
    }

    /// <summary>Draws the poster on a canvas of this size.</summary>
    public static void Draw(SKCanvas canvas, SKImage photo, PhotoPlacement placement, PhotoFill fill, SKColor colour, int width, int height)
    {
        var frame = new SKSize(width, height);
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
        if (fill == PhotoFill.Blur)
        {
            // Enlarged to cover the frame. The edges are clamped so the blur does not fade them to nothing.
            var cover = Math.Max(frame.Width / photo.Width, frame.Height / photo.Height);
            var (w, h) = (photo.Width * cover, photo.Height * cover);
            using var blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(width / 30f, width / 30f, SKShaderTileMode.Clamp) };
            canvas.Save();
            canvas.ClipRect(SKRect.Create(frame));
            canvas.DrawImage(photo, SKRect.Create((frame.Width - w) / 2, (frame.Height - h) / 2, w, h), sampling, blur);
            canvas.Restore();
        }
        else
        {
            canvas.Clear(colour);
        }

        canvas.DrawImage(photo, Place(new SKSize(photo.Width, photo.Height), frame, placement), sampling);
    }

    /// <summary>The PNG kept as the poster.</summary>
    public static byte[] ToPng(SKBitmap photo, PhotoPlacement placement, PhotoFill fill, SKColor colour)
    {
        using var poster = Render(photo, placement, fill, colour, Width, Height);
        using var data = poster.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// A picture found with a title's files made into a poster the way Edit poster makes one by default: whole, over a
    /// blurred copy of itself. Null for bytes that are no picture, or far too large for one.
    /// </summary>
    public static byte[]? FromPicture(byte[] picture)
    {
        try
        {
            using var photo = PosterImport.Load(picture);
            return ToPng(photo, new PhotoPlacement(), PhotoFill.Blur, Average(photo));
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>A poster file at this width, blurred by a share of it: 100 leaves only its colours.</summary>
    public static Bitmap Blurred(string path, int width, int percent)
    {
        using var photo = PosterImport.Load(path);
        var info = new SKImageInfo(width, Math.Max(1, (int)Math.Round((double)photo.Height * width / photo.Width)), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var picture = new SKBitmap(info);
        using (var canvas = new SKCanvas(picture))
        using (var image = SKImage.FromBitmap(photo))
        using (var small = new SKBitmap(info))
        {
            // Made small first, so the blur covers the few pixels that are shown and its edges repeat the picture's own.
            image.ScalePixels(small.PeekPixels(), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            var sigma = width / 12f * Math.Clamp(percent, 0, 100) / 100f;
            using var blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) };
            using var drawn = SKImage.FromBitmap(small);
            canvas.ClipRect(SKRect.Create(info.Width, info.Height));
            canvas.DrawImage(drawn, 0, 0, blur);
        }

        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, picture.GetPixels(), new PixelSize(info.Width, info.Height), new Vector(96, 96), picture.RowBytes);
    }

    /// <summary>The photo's average colour, offered as a fill that goes with it.</summary>
    public static SKColor Average(SKBitmap photo)
    {
        using var dot = photo.Resize(new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return dot?.GetPixel(0, 0).WithAlpha(255) ?? SKColors.Black;
    }

    // A side as large as the frame or larger covers it. A smaller one stays inside.
    private static double Centre(double wanted, double size, double frame) =>
        size >= frame
            ? Math.Clamp(wanted, frame - (size / 2), size / 2)
            : Math.Clamp(wanted, size / 2, frame - (size / 2));
}
