using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// A film's picture, drawn by libmpv on a thread of its own from the player's start to its end. <see cref="VideoSurface"/> shows
/// it, and can hand it to another surface in another window while the film plays. All members but the drawing are for the UI
/// thread, which never waits for a frame.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "The drawing thread disposes the event as it ends.")]
public abstract class FilmPicture
{
    // Reallocating for every step of a window being dragged costs more than the film itself. In between, the last size is
    // stretched to the new one. A frame that couldn't be drawn is tried again after this too.
    private static readonly TimeSpan ResizeInterval = TimeSpan.FromMilliseconds(100);

    private readonly AutoResetEvent _wake = new(false);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private PixelSize _wanted;
    private bool _over;
    private volatile bool _stopping;

    /// <summary>
    /// Drawing stopped by itself while the film plays on, as after the graphics driver restarted. <see cref="OpenAsync"/> makes a
    /// new picture. Raised on a background thread.
    /// </summary>
    public event Action? Lost;

    /// <summary>
    /// Opens a picture for a player: on the graphics card Avalonia draws with, or in memory where the two can't share one, as in a
    /// remote desktop session. Returns null when the player has ended meanwhile.
    /// </summary>
    /// <param name="player">Waits for this before it opens its film.</param>
    /// <param name="compositor">The window's.</param>
    public static async Task<FilmPicture?> OpenAsync(BuiltInPlayer player, Compositor compositor)
    {
        if (await SharedPicture.TryCreateAsync(compositor) is { } shared)
        {
            if (await Task.Run(() => shared.Start(player, shared.Device))) return shared;
            shared.Free(); // it never started, so nothing else will
        }

        var inMemory = new MemoryPicture();
        return await Task.Run(() => inMemory.Start(player, device: 0)) ? inMemory : null;
    }

    /// <summary>Shows the picture in a surface. The one that had it before stops showing it.</summary>
    internal abstract void ShowIn(VideoSurface surface);

    /// <summary>Stops showing it in this surface, if it still does.</summary>
    internal abstract void HideFrom(VideoSurface surface);

    /// <summary>Draws the picture as part of the surface, for one that has no visual of its own.</summary>
    internal virtual void DrawIn(DrawingContext context, Rect bounds)
    {
    }

    /// <summary>Asks for the picture at the size it covers on the screen, in pixels.</summary>
    internal virtual void Resize(Size size, double scaling)
    {
        var pixels = new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scaling)), Math.Max(1, (int)Math.Round(size.Height * scaling)));
        lock (_gate)
        {
            if (_wanted == pixels) return;
            _wanted = pixels;
        }

        Wake();
    }

    /// <summary>Draws one frame at a size, on the drawing thread.</summary>
    /// <param name="source">What to draw.</param>
    /// <param name="size">In pixels.</param>
    /// <param name="onTime">Wait until the frame is due.</param>
    /// <returns>False when there is nowhere to draw it now, as while the window is minimised.</returns>
    protected abstract bool Draw(MpvPicture source, PixelSize size, bool onTime);

    /// <summary>Gives back what drawing used, after the last frame.</summary>
    protected abstract void Free();

    private bool Start(BuiltInPlayer player, nint device)
    {
        // The player asks for the stop when it ends, whether or not a frame was ever drawn.
        var source = player.OpenPicture(device, Wake, StopAsync);
        if (source is null) return false;

        // Above normal: a frame that is ready must not wait for a scan or a poster.
        new Thread(() => Run(source)) { IsBackground = true, Name = "Film picture", Priority = ThreadPriority.AboveNormal }.Start();
        return true;
    }

    // Called on a background thread by the player, which waits for it.
    private Task StopAsync()
    {
        _stopping = true;
        Wake();
        return _stopped.Task;
    }

    private void Wake()
    {
        lock (_gate)
        {
            if (!_over) _wake.Set();
        }
    }

    private void Run(MpvPicture source)
    {
        try
        {
            Draw(source);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceError($"Drawing the film stopped: {e}");
        }
        finally
        {
            // In this order: libmpv may still use the device until its context is gone.
            source.Dispose();
            Free();
            lock (_gate)
            {
                _over = true;
                _wake.Dispose();
            }

            _stopped.TrySetResult();
        }

        if (!_stopping) Lost?.Invoke();
    }

    private void Draw(MpvPicture source)
    {
        var size = default(PixelSize); // none until the surface has one: a film can open before its window does
        var sizedAt = 0L;
        while (true)
        {
            var wait = Wanted(size) is null ? Timeout.InfiniteTimeSpan : ResizeInterval - Stopwatch.GetElapsedTime(sizedAt);
            if (wait == Timeout.InfiniteTimeSpan || wait > TimeSpan.Zero) _wake.WaitOne(wait);
            if (_stopping) return;

            var isNew = source.Update();
            var resizes = false;
            if (Wanted(size) is { } wanted && (size == default || Stopwatch.GetElapsedTime(sizedAt) >= ResizeInterval))
            {
                (size, sizedAt, resizes) = (wanted, Stopwatch.GetTimestamp(), true);
            }

            if (!isNew && !resizes) continue;
            if (size != default && Draw(source, size, onTime: !resizes))
            {
                source.Presented();
                continue;
            }

            // Once more a little later, for a paused film brings no other frame.
            if (isNew) source.Skip();
            (size, sizedAt) = (default, Stopwatch.GetTimestamp());
        }
    }

    private PixelSize? Wanted(PixelSize now)
    {
        lock (_gate) return _wanted == now || _wanted == default ? null : _wanted;
    }
}
