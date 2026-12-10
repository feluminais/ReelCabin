using SkiaSharp;

namespace ReelCabin.Desktop;

/// <summary>
/// Reads a picture the viewer picked, for the photo editor: checked to be a picture, turned the way the camera held
/// it, and no longer than <see cref="MaxSide"/> on its long side, which leaves room to zoom in on a poster.
/// </summary>
public static class PosterImport
{
    public const int MaxSide = 2400;

    // Far past any poster or photo. A file or a picture beyond this would take gigabytes to read.
    private const long MaxFileBytes = 50 * 1024 * 1024;
    private const long MaxPixels = 100_000_000;

    /// <exception cref="InvalidDataException">The file is no picture the app can read, or is far too large.</exception>
    public static SKBitmap Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxFileBytes) throw new InvalidDataException("That file is too large for a poster.");

        using var data = SKData.Create(file) ?? throw new InvalidDataException("That file isn't a picture.");
        return Load(data);
    }

    /// <summary>A picture already read (a pasted one), as <see cref="Load(string)"/> reads a file.</summary>
    /// <exception cref="InvalidDataException">The bytes are no picture the app can read, or far too many.</exception>
    public static SKBitmap Load(byte[] picture)
    {
        if (picture.LongLength > MaxFileBytes) throw new InvalidDataException("That picture is too large for a poster.");

        using var data = SKData.CreateCopy(picture);
        return Load(data);
    }

    private static SKBitmap Load(SKData data)
    {
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("That file isn't a picture.");
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            throw new InvalidDataException("That picture is too large for a poster.");

        // The size is read from the header first. A codec that can (JPEG) decodes a large picture smaller.
        var size = codec.GetScaledDimensions(Math.Min(1f, MaxSide / (float)Math.Max(width, height)));
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var decoded = new SKBitmap(info);
        if (codec.GetPixels(info, decoded.GetPixels()) != SKCodecResult.Success)
        {
            decoded.Dispose();
            throw new InvalidDataException("That file isn't a picture.");
        }

        using (decoded)
        {
            return Upright(Shrunk(decoded), codec.EncodedOrigin);
        }
    }

    // A copy no longer than MaxSide on its long side.
    private static SKBitmap Shrunk(SKBitmap bitmap)
    {
        var scale = Math.Min(1f, MaxSide / (float)Math.Max(bitmap.Width, bitmap.Height));
        var info = bitmap.Info.WithSize(Math.Max(1, (int)Math.Round(bitmap.Width * scale)), Math.Max(1, (int)Math.Round(bitmap.Height * scale)));
        return bitmap.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell)) ?? throw new InvalidDataException("That file isn't a picture.");
    }

    // A camera saves the picture as its sensor saw it and says in the file which way it was held.
    private static SKBitmap Upright(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return bitmap;

        using (bitmap)
        {
            var (w, h) = (bitmap.Width, bitmap.Height);
            var turned = origin >= SKEncodedOrigin.LeftTop; // the four origins from LeftTop on swap width and height
            var result = new SKBitmap(bitmap.Info.WithSize(turned ? h : w, turned ? w : h));
            using var canvas = new SKCanvas(result);
            canvas.SetMatrix(origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
                _ => SKMatrix.Identity,
            });
            canvas.DrawBitmap(bitmap, 0, 0);
            return result;
        }
    }
}
