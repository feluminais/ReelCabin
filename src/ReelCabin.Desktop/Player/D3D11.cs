using System.Runtime.InteropServices;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The few Direct3D 11 calls that share a picture between libmpv and Avalonia, called through the interfaces' tables. The
/// numbers are each method's place in d3d11.h, dxgi.h and dxgi1_4.h.
/// </summary>
internal static unsafe partial class D3D11
{
    private const int DriverUnknown = 0;
    private const uint SdkVersion = 7;

    // Avalonia draws on this device's textures (BGRA), and libmpv decodes on it (video).
    private const uint BgraAndVideo = 0x20 | 0x800;
    private const int FormatR8G8B8A8UNorm = 28;
    private const uint RenderTargetAndShaderResource = 0x20 | 0x8;
    private const uint SharedWithKeyedMutex = 0x100;

    private static readonly Guid Factory4Id = new("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
    private static readonly Guid Adapter1Id = new("29038f61-3839-4626-91fd-086879011a05");
    private static readonly Guid ResourceId = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
    private static readonly Guid KeyedMutexId = new("9d8e1289-d7b3-465f-8126-250e349af85d");

    /// <summary>A device on the graphics card with this LUID, which is the one Avalonia draws with. Takes tens of milliseconds.</summary>
    /// <returns>An ID3D11Device to give back with <see cref="Release"/>.</returns>
    /// <exception cref="COMException">The card has gone, or its driver can't.</exception>
    public static nint CreateDevice(long luid)
    {
        nint factory = 0, adapter = 0;
        try
        {
            Check(CreateDXGIFactory1(Factory4Id, out factory));
            fixed (Guid* id = &Adapter1Id)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, long, Guid*, nint*, int>)Method(factory, 26))(factory, luid, id, &adapter));
            }

            var levels = stackalloc int[] { 0xb100, 0xb000, 0xa100, 0xa000 };
            Check(D3D11CreateDevice(adapter, DriverUnknown, 0, BgraAndVideo, levels, 4, SdkVersion, out var device, out _, out var context));
            Release(context);
            return device;
        }
        finally
        {
            Release(adapter);
            Release(factory);
        }
    }

    /// <summary>A texture both sides can open, with a keyed mutex that hands it from one to the other.</summary>
    public static (nint Texture, nint Mutex, nint Handle) CreateShared(nint device, int width, int height)
    {
        var wanted = new TextureDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = FormatR8G8B8A8UNorm,
            SampleCount = 1,
            BindFlags = RenderTargetAndShaderResource,
            MiscFlags = SharedWithKeyedMutex,
        };
        nint texture = 0, mutex = 0, resource = 0, handle;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, void*, nint*, int>)Method(device, 5))(device, &wanted, null, &texture));
            mutex = Query(texture, KeyedMutexId);
            resource = Query(texture, ResourceId);
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(resource, 8))(resource, &handle));
            return (texture, mutex, handle);
        }
        catch
        {
            Release(mutex);
            Release(texture);
            throw;
        }
        finally
        {
            Release(resource);
        }
    }

    /// <summary>Takes a shared texture. False when the other side still holds it after the timeout, or the device has gone.</summary>
    public static bool Acquire(nint mutex, ulong key, uint timeoutMs) =>
        ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Method(mutex, 8))(mutex, key, timeoutMs) == 0;

    /// <summary>Hands a shared texture to whoever acquires <paramref name="key"/>.</summary>
    public static void ReleaseTo(nint mutex, ulong key) => _ = ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Method(mutex, 9))(mutex, key);

    /// <summary>Whether the graphics card has gone or its driver restarted. Nothing made from the device works then.</summary>
    public static bool IsLost(nint device) => ((delegate* unmanaged[Stdcall]<nint, int>)Method(device, 39))(device) != 0;

    /// <summary>Gives back one reference. 0 is nothing.</summary>
    public static void Release(nint unknown)
    {
        if (unknown != 0) _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(unknown, 2))(unknown);
    }

    private static nint Query(nint unknown, Guid id)
    {
        nint found;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(unknown, 0))(unknown, &id, &found));
        return found;
    }

    private static void* Method(nint unknown, int place) => (*(void***)unknown)[place];

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(
        nint adapter, int driver, nint software, uint flags, int* levels, uint levelCount, uint sdk, out nint device, out int level, out nint context);

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(in Guid id, out nint factory);

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public int Format;
        public uint SampleCount;
        public uint SampleQuality;
        public int Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }
}
