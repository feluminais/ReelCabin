using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The picture on the graphics card: libmpv decodes and draws into textures that Avalonia's compositor reads, so no frame passes
/// through memory and controls lie over it like over anything else in the window.
/// </summary>
internal sealed class SharedPicture : FilmPicture
{
    // One on the screen, one on its way there and one being drawn.
    private const int Textures = 3;

    // Who may use a texture now: libmpv, or the compositor.
    private const ulong ForDrawing = 0;
    private const ulong ForShowing = 1;

    // Longer than any frame lasts. Then the UI thread is busy or the window can't be seen, and the frame is left out.
    private static readonly TimeSpan TextureTimeout = TimeSpan.FromMilliseconds(100);

    private readonly Compositor _compositor;
    private readonly ICompositionGpuInterop _interop;
    private readonly CompositionDrawingSurface _surface;
    private readonly FreeTextures _free = new();

    // Drawing thread only.
    private readonly List<Texture> _textures = [];
    private PixelSize _size;
    private bool _starved;

    // UI thread only.
    private VideoSurface? _shownIn;
    private CompositionSurfaceVisual? _visual;

    private SharedPicture(Compositor compositor, ICompositionGpuInterop interop, nint device)
    {
        _compositor = compositor;
        _interop = interop;
        Device = device;
        _surface = compositor.CreateDrawingSurface();
    }

    /// <summary>An ID3D11Device on the graphics card the compositor uses.</summary>
    public nint Device { get; }

    /// <summary>Null when the compositor shares no textures, as in a remote desktop session or without a graphics driver.</summary>
    public static async Task<SharedPicture?> TryCreateAsync(Compositor compositor)
    {
        try
        {
            if (await compositor.TryGetCompositionGpuInterop() is not { IsLost: false, DeviceLuid: { Length: sizeof(long) } luid } interop
                || !interop.SupportedImageHandleTypes.Contains(KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle))
            {
                return null;
            }

            var device = await Task.Run(() => D3D11.CreateDevice(BitConverter.ToInt64(luid)));
            return new SharedPicture(compositor, interop, device);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotSupportedException)
        {
            Trace.TraceWarning($"The film can't be drawn on the graphics card: {e.Message}");
            return null;
        }
    }

    internal override void ShowIn(VideoSurface surface)
    {
        if (_shownIn == surface) return;
        if (_shownIn is { } before) ElementComposition.SetElementChildVisual(before, null);
        _shownIn = surface;
        _visual = _compositor.CreateSurfaceVisual();
        _visual.Surface = _surface;
        ElementComposition.SetElementChildVisual(surface, _visual);
    }

    internal override void HideFrom(VideoSurface surface)
    {
        if (_shownIn != surface) return;
        ElementComposition.SetElementChildVisual(surface, null);
        (_shownIn, _visual) = (null, null);
    }

    internal override void Resize(Size size, double scaling)
    {
        if (_visual is { } visual) visual.Size = new Vector(size.Width, size.Height);
        base.Resize(size, scaling);
    }

    protected override bool Draw(MpvPicture source, PixelSize size, bool onTime)
    {
        if (size != _size)
        {
            // The compositor may still read one of these, so each goes when it is done with.
            foreach (var old in _textures) old.Retire();
            _textures.Clear();
            _free.Clear();
            _size = size;
        }

        var texture = Take();
        _starved = texture is null;
        if (texture is null || !D3D11.Acquire(texture.Mutex, ForDrawing, (uint)TextureTimeout.TotalMilliseconds))
        {
            if (texture is not null) _free.Add(texture);
            if (D3D11.IsLost(Device)) throw new InvalidOperationException("The graphics card was reset.");
            return false;
        }

        var drawn = source.RenderTo(texture.Pointer, onTime);
        D3D11.ReleaseTo(texture.Mutex, drawn ? ForShowing : ForDrawing);
        if (!drawn)
        {
            _free.Add(texture);
            return false;
        }

        texture.Lend();
        Dispatcher.UIThread.Post(texture.Show, DispatcherPriority.Render);
        return true;
    }

    protected override void Free()
    {
        foreach (var texture in _textures) texture.Retire();
        _textures.Clear();
        Dispatcher.UIThread.Post(() =>
        {
            if (_shownIn is { } surface) HideFrom(surface);
            _surface.Dispose();
        });

        // Each texture keeps the device alive for as long as it needs it.
        D3D11.Release(Device);
    }

    private Texture? Take()
    {
        if (_free.TryTake(TimeSpan.Zero) is { } free) return free;

        // The compositor gives nothing back while the window is minimised. Waiting once is enough to know.
        if (_textures.Count == Textures) return _starved ? null : _free.TryTake(TextureTimeout);

        var (pointer, mutex, handle) = D3D11.CreateShared(Device, _size.Width, _size.Height);
        var made = new Texture(pointer, mutex, handle, _size, Show);
        _textures.Add(made);
        return made;
    }

    private async void Show(Texture texture)
    {
        try
        {
            texture.Imported ??= _interop.ImportImage(
                new PlatformHandle(texture.Handle, KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle),
                new PlatformGraphicsExternalImageProperties
                {
                    Width = texture.Size.Width,
                    Height = texture.Size.Height,
                    Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
                    TopLeftOrigin = true,
                });
            await _surface.UpdateWithKeyedMutexAsync(texture.Imported, (uint)ForShowing, (uint)ForDrawing);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Closing the window ends the compositor's side first.
            Trace.TraceWarning($"A frame wasn't shown: {e.GetType().Name}");
        }

        if (texture.Return()) _free.Add(texture);
    }

    /// <summary>A texture of the pool. It is freed on the UI thread, once it is out of the pool and the compositor is done with it.</summary>
    private sealed class Texture
    {
        private readonly Lock _gate = new();
        private bool _retired;
        private bool _shown;

        public Texture(nint pointer, nint mutex, nint handle, PixelSize size, Action<Texture> show)
        {
            (Pointer, Mutex, Handle, Size) = (pointer, mutex, handle, size);
            Show = () => show(this);
        }

        public nint Pointer { get; }

        public nint Mutex { get; }

        public nint Handle { get; }

        public PixelSize Size { get; }

        /// <summary>Puts it on the screen. Made once, because it is posted for every frame.</summary>
        public Action Show { get; }

        /// <summary>The compositor's side of it. UI thread only.</summary>
        public ICompositionImportedGpuImage? Imported { get; set; }

        public void Lend()
        {
            lock (_gate) _shown = true;
        }

        /// <summary>The compositor is done with it. False when it isn't wanted any more.</summary>
        public bool Return()
        {
            lock (_gate)
            {
                _shown = false;
                if (!_retired) return true;
            }

            Free();
            return false;
        }

        public void Retire()
        {
            lock (_gate)
            {
                _retired = true;
                if (_shown) return;
            }

            Dispatcher.UIThread.Post(Free);
        }

        private async void Free()
        {
            try
            {
                if (Imported is { } imported) await imported.DisposeAsync();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Giving back a frame failed: {e.GetType().Name}");
            }

            D3D11.Release(Mutex);
            D3D11.Release(Pointer);
        }
    }

    /// <summary>The textures nobody uses, for the drawing thread to wait on.</summary>
    private sealed class FreeTextures
    {
        private readonly object _gate = new();
        private readonly Queue<Texture> _free = [];

        public void Add(Texture texture)
        {
            lock (_gate)
            {
                _free.Enqueue(texture);
                Monitor.Pulse(_gate);
            }
        }

        public void Clear()
        {
            lock (_gate) _free.Clear();
        }

        // Only the drawing thread takes any, so a pulse is always for it.
        public Texture? TryTake(TimeSpan timeout)
        {
            lock (_gate)
            {
                if (_free.Count == 0 && timeout > TimeSpan.Zero) Monitor.Wait(_gate, timeout);
                return _free.TryDequeue(out var texture) ? texture : null;
            }
        }
    }
}
