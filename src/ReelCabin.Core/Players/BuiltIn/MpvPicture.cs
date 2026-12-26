using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>
/// Where a player's picture is drawn: libmpv's render context. Whoever shows the picture owns the thread that calls
/// <see cref="Update"/> and the Render methods, one at a time, and never on the UI thread: rendering can wait for the moment the
/// frame is due.
/// </summary>
/// <remarks>
/// The frame signal comes from one of libmpv's own threads and must only wake that thread. <see cref="Dispose"/> must
/// run after the last render call and before the player ends, which <see cref="BuiltInPlayer"/> sees to: it asks the
/// owner to stop and waits.
/// </remarks>
public sealed unsafe class MpvPicture : IDisposable
{
    private const ulong FrameIsReady = 1;

    private readonly Action _frameReady;
    private GCHandle _self;
    private nint _context;

    private MpvPicture(Action frameReady) => _frameReady = frameReady;

    /// <summary>Draws with Direct3D 11 on the caller's device, which also decodes.</summary>
    /// <param name="mpv">The player's handle.</param>
    /// <param name="device">An ID3D11Device made with video support and without the single-threaded flag.</param>
    /// <param name="frameReady">Wakes the drawing thread.</param>
    internal static MpvPicture? OnDirect3D(nint mpv, nint device, Action frameReady)
    {
        fixed (byte* api = "d3d11\0"u8)
        {
            var advanced = 1;
            var parameters = stackalloc Libmpv.RenderParam[]
            {
                new(Libmpv.RenderParamType.ApiType, api),
                new(Libmpv.RenderParamType.D3D11InitParams, &device),
                new(Libmpv.RenderParamType.AdvancedControl, &advanced),
                default,
            };
            return Create(mpv, parameters, frameReady);
        }
    }

    /// <summary>Draws into memory, with the processor alone.</summary>
    internal static MpvPicture? InMemory(nint mpv, Action frameReady)
    {
        fixed (byte* api = "sw\0"u8)
        {
            var parameters = stackalloc Libmpv.RenderParam[] { new(Libmpv.RenderParamType.ApiType, api), default };
            return Create(mpv, parameters, frameReady);
        }
    }

    private static MpvPicture? Create(nint mpv, Libmpv.RenderParam* parameters, Action frameReady)
    {
        var created = Libmpv.RenderCreate(out var context, mpv, parameters);
        if (created < 0)
        {
            Trace.TraceWarning($"libmpv can't draw this way ({created})");
            return null;
        }

        var picture = new MpvPicture(frameReady) { _context = context };
        picture._self = GCHandle.Alloc(picture);
        Libmpv.RenderSetUpdateCallback(context, &OnFrame, GCHandle.ToIntPtr(picture._self));
        return picture;
    }

    /// <summary>Whether there is a new frame to draw. Call once for each wake.</summary>
    public bool Update() => (Libmpv.RenderUpdate(_context) & FrameIsReady) != 0;

    /// <summary>Draws the current frame into a Direct3D 11 texture that can be a render target.</summary>
    /// <param name="texture">An ID3D11Texture2D.</param>
    /// <param name="onTime">Waits until the frame is due. False draws at once, for a new size.</param>
    public bool RenderTo(nint texture, bool onTime)
    {
        var wait = onTime ? 1 : 0;
        var parameters = stackalloc Libmpv.RenderParam[]
        {
            new(Libmpv.RenderParamType.D3D11Fbo, &texture),
            new(Libmpv.RenderParamType.BlockForTargetTime, &wait),
            default,
        };
        return Libmpv.Render(_context, parameters) >= 0;
    }

    /// <summary>Draws the current frame as 32-bit pixels, blue first and the fourth byte unused.</summary>
    /// <param name="pixels">The first row. Aligned to 64 bytes it is drawn faster.</param>
    /// <param name="width">In pixels.</param>
    /// <param name="height">In pixels.</param>
    /// <param name="stride">Bytes from one row to the next.</param>
    /// <param name="onTime">Waits until the frame is due.</param>
    public bool RenderTo(nint pixels, int width, int height, int stride, bool onTime)
    {
        var size = stackalloc int[] { width, height };
        nuint bytes = (nuint)stride;
        var wait = onTime ? 1 : 0;
        fixed (byte* format = "bgr0\0"u8)
        {
            var parameters = stackalloc Libmpv.RenderParam[]
            {
                new(Libmpv.RenderParamType.SwSize, size),
                new(Libmpv.RenderParamType.SwFormat, format),
                new(Libmpv.RenderParamType.SwStride, &bytes),
                new(Libmpv.RenderParamType.SwPointer, (void*)pixels),
                new(Libmpv.RenderParamType.BlockForTargetTime, &wait),
                default,
            };
            return Libmpv.Render(_context, parameters) >= 0;
        }
    }

    /// <summary>Leaves the current frame out: there is nowhere to draw it now, and the film must not wait for that.</summary>
    public void Skip()
    {
        int skip = 1, wait = 1;
        var parameters = stackalloc Libmpv.RenderParam[]
        {
            new(Libmpv.RenderParamType.SkipRendering, &skip),
            new(Libmpv.RenderParamType.BlockForTargetTime, &wait),
            default,
        };
        if (Libmpv.Render(_context, parameters) >= 0) Presented();
    }

    /// <summary>Tells libmpv the drawn frame is on its way to the screen, which its timing uses.</summary>
    public void Presented() => Libmpv.RenderReportSwap(_context);

    /// <summary>Ends drawing. The film's picture stops, its sound plays on.</summary>
    public void Dispose()
    {
        if (_context == 0) return;
        Libmpv.RenderFree(_context);
        _context = 0;
        _self.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFrame(nint data)
    {
        // An exception must not leave into libmpv.
        try
        {
            ((MpvPicture)GCHandle.FromIntPtr(data).Target!)._frameReady();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceError($"Waking the picture failed: {e}");
        }
    }
}
