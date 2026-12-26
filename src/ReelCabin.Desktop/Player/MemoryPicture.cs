using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The picture drawn by the processor, for a PC whose graphics card can't share one with Avalonia. No larger than Full HD: the
/// screen's own size would cost more than decoding the film.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
internal sealed class MemoryPicture : FilmPicture
{
    private const int MostWidth = 1920;
    private const int MostHeight = 1080;

    // The UI thread took the last frame, so another one is worth drawing. Free at first.
    private readonly SemaphoreSlim _taken = new(1);
    private readonly Action _show;

    // One is shown while the other is drawn. They change places on the UI thread, which has taken the frame then.
    private WriteableBitmap? _drawn;
    private WriteableBitmap? _shown;
    private VideoSurface? _shownIn;
    private bool _freed;

    public MemoryPicture() => _show = Show;

    internal override void ShowIn(VideoSurface surface)
    {
        var before = _shownIn;
        _shownIn = surface;
        before?.InvalidateVisual();
        surface.InvalidateVisual();
    }

    internal override void HideFrom(VideoSurface surface)
    {
        if (_shownIn == surface) _shownIn = null;
    }

    internal override void DrawIn(DrawingContext context, Rect bounds)
    {
        if (_shown is { } picture) context.DrawImage(picture, bounds);
    }

    protected override bool Draw(MpvPicture source, PixelSize size, bool onTime)
    {
        // A UI thread that is busy misses frames. The film doesn't wait for it.
        if (!_taken.Wait(TimeSpan.FromMilliseconds(100))) return false;

        var part = Math.Min(1, Math.Min((double)MostWidth / size.Width, (double)MostHeight / size.Height));
        var fits = new PixelSize(Math.Max(1, (int)(size.Width * part)), Math.Max(1, (int)(size.Height * part)));
        if (_drawn?.PixelSize != fits)
        {
            _drawn?.Dispose();
            _drawn = new WriteableBitmap(fits, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        bool drawn;
        using (var pixels = _drawn.Lock())
        {
            drawn = source.RenderTo(pixels.Address, fits.Width, fits.Height, pixels.RowBytes, onTime);
        }

        if (drawn) Dispatcher.UIThread.Post(_show, DispatcherPriority.Render);
        else _taken.Release();
        return drawn;
    }

    protected override void Free() => Dispatcher.UIThread.Post(() =>
    {
        _freed = true;
        _shownIn?.InvalidateVisual();
        _shownIn = null;
        _shown?.Dispose();
        _drawn?.Dispose();
        (_shown, _drawn) = (null, null);
    });

    private void Show()
    {
        if (_freed) return;
        (_shown, _drawn) = (_drawn, _shown);
        _shownIn?.InvalidateVisual();
        _taken.Release();
    }
}
