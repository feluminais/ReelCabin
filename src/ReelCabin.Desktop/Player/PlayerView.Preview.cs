using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player;

// What is at the place under the pointer on the seek bar.
public partial class PlayerView
{
    // In a player this low a picture would cover most of the film.
    private const double LowestForPictures = 300;

    // Pictures come one after the other while the pointer moves. The one before stays that long, or they would flicker.
    private static readonly TimeSpan OldPictureStays = TimeSpan.FromSeconds(0.5);

    private PreviewFrames? _frames;
    private UiTimer? _oldPicture;
    private double _previewAt;
    private double? _pointedAt;
    private int _frameWaits;

    private void PointAt(double? at)
    {
        if (at is { } place) ShowPreview(place, withPicture: true);
        else if (_controls != Controls.Peek) HidePreview();
    }

    private void HidePreview()
    {
        Preview.IsVisible = PreviewFrame.IsVisible = false;
        _pointedAt = null;
        _oldPicture?.Stop();
    }

    private void ShowPreview(double at, bool withPicture)
    {
        if (_model is not { IsOpen: true } model || model.Duration <= TimeSpan.Zero)
        {
            HidePreview();
            return;
        }

        var place = TimeSpan.FromSeconds(at * model.Duration.TotalSeconds);
        var time = FilmTime.Text(place, model.Duration);
        PreviewText.Text = model.MarkAt(place.TotalSeconds) is { } name ? $"{time} · {name}" : time;
        (_previewAt, _pointedAt) = (at, withPicture ? at : null);
        if (withPicture) ShowPictureOf(place);
        else PreviewFrame.IsVisible = false;
        Preview.IsVisible = true;
        PlacePreview();
    }

    // Again when a picture comes or goes, which changes the width.
    private void PlacePreview()
    {
        Preview.UpdateLayout();
        var width = Preview.DesiredSize.Width;
        Canvas.SetLeft(Preview, Math.Clamp(Seek.XOf(_previewAt) - width / 2, 0, Math.Max(0, Seek.Bounds.Width - width)));
    }

    private void ShowPictureOf(TimeSpan place)
    {
        if (_model is not { Player: { } player } model || Area.Bounds.Height < LowestForPictures || model.Previews is not { } open)
        {
            PreviewFrame.IsVisible = false;
            return;
        }

        if (_frames is null)
        {
            _frames = open(player.Film);
            _frames.Ready += OnFrameReady;
        }

        if (_frames.At(place) is { } picture)
        {
            _oldPicture?.Stop();
            Draw(picture);
        }
        else if (PreviewFrame.IsVisible && _oldPicture is not { IsRunning: true })
        {
            _oldPicture ??= new UiTimer(model.Parts.Time, () =>
            {
                PreviewFrame.IsVisible = false;
                PlacePreview();
            });
            _oldPicture.Start(OldPictureStays);
        }
    }

    // On the thread that draws them.
    private void OnFrameReady()
    {
        if (Interlocked.Exchange(ref _frameWaits, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _frameWaits, 0);
            if (_pointedAt is { } at) ShowPreview(at, withPicture: true);
        });
    }

    internal void Draw(PreviewPicture picture)
    {
        var size = new PixelSize(picture.Width, picture.Height);
        if (PreviewPicture.Source is not WriteableBitmap frame || frame.PixelSize != size)
        {
            DropPicture();
            frame = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            PreviewPicture.Source = frame;
            PreviewFrame.Height = Math.Round(PreviewFrame.Width * picture.Height / picture.Width);
        }

        using (var pixels = frame.Lock())
        {
            var row = picture.Width * 4;
            for (var y = 0; y < picture.Height; y++) Marshal.Copy(picture.Pixels, y * row, pixels.Address + y * pixels.RowBytes, row);
        }

        PreviewPicture.InvalidateVisual();
        PreviewFrame.IsVisible = true;
        PlacePreview();
    }

    private void DropPicture()
    {
        var frame = PreviewPicture.Source as WriteableBitmap;
        PreviewPicture.Source = null;
        frame?.Dispose();
    }

    // With the film they are of.
    private void DropPreviews()
    {
        HidePreview();
        DropPicture();
        if (_frames is not { } frames) return;
        _frames = null;
        frames.Ready -= OnFrameReady;
        _ = frames.DisposeAsync().AsTask();
    }
}
