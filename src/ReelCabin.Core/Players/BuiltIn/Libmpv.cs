using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>
/// libmpv's client and render API (client.h and render.h, client API 2.7), and where the DLL is. Every call here except
/// the ones that create, start and end a player returns at once: commands and properties go through the *_async calls,
/// whose answers arrive as events.
/// </summary>
internal static unsafe partial class Libmpv
{
    private const string Dll = "libmpv-2";
    private static readonly Lock Gate = new();
    private static string? s_path;
    private static nint s_library;

    /// <summary>
    /// Loads the DLL from <paramref name="path"/>, once for the life of the process. It is about 100 MB, so not on the UI
    /// thread. False when it can't be loaded, as on a PC without the Vulkan runtime (vulkan-1.dll), which it links to.
    /// </summary>
    public static bool Load(string path, [NotNullWhen(false)] out string? problem)
    {
        lock (Gate)
        {
            problem = null;
            if (s_library != 0) return true;

            try
            {
                s_library = NativeLibrary.Load(path);
                s_path = path;
                NativeLibrary.SetDllImportResolver(typeof(Libmpv).Assembly, Resolve);
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
            {
                problem = e.Message;
                return false;
            }
        }
    }

    // Only for libmpv. Every other import of this assembly is a Windows DLL and keeps its System32 search.
    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? search) =>
        name == Dll ? s_library != 0 ? s_library : throw new DllNotFoundException($"{s_path ?? Dll} isn't loaded.") : 0;

    [LibraryImport(Dll, EntryPoint = "mpv_create")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial nint Create();

    [LibraryImport(Dll, EntryPoint = "mpv_initialize")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int Initialize(nint mpv);

    [LibraryImport(Dll, EntryPoint = "mpv_terminate_destroy")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial void TerminateDestroy(nint mpv);

    [LibraryImport(Dll, EntryPoint = "mpv_set_option_string", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int SetOption(nint mpv, string name, string value);

    [LibraryImport(Dll, EntryPoint = "mpv_command_async")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int CommandAsync(nint mpv, ulong id, byte** args);

    [LibraryImport(Dll, EntryPoint = "mpv_set_property_async", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int SetPropertyAsync(nint mpv, ulong id, string name, Format format, void* data);

    [LibraryImport(Dll, EntryPoint = "mpv_get_property_async", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int GetPropertyAsync(nint mpv, ulong id, string name, Format format);

    [LibraryImport(Dll, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int ObserveProperty(nint mpv, ulong id, string name, Format format);

    [LibraryImport(Dll, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int RequestLogMessages(nint mpv, string level);

    [LibraryImport(Dll, EntryPoint = "mpv_wait_event")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial Event* WaitEvent(nint mpv, double timeoutS);

    [LibraryImport(Dll, EntryPoint = "mpv_wakeup")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial void Wakeup(nint mpv);

    [LibraryImport(Dll, EntryPoint = "mpv_render_context_create")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int RenderCreate(out nint context, nint mpv, RenderParam* parameters);

    [LibraryImport(Dll, EntryPoint = "mpv_render_context_set_update_callback")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial void RenderSetUpdateCallback(nint context, delegate* unmanaged[Cdecl]<nint, void> callback, nint data);

    [LibraryImport(Dll, EntryPoint = "mpv_render_context_update")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial ulong RenderUpdate(nint context);

    [LibraryImport(Dll, EntryPoint = "mpv_render_context_render")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial int Render(nint context, RenderParam* parameters);

    [LibraryImport(Dll, EntryPoint = "mpv_render_context_report_swap")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial void RenderReportSwap(nint context);

    [LibraryImport(Dll, EntryPoint = "mpv_render_context_free")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    public static partial void RenderFree(nint context);

    public enum Format
    {
        None = 0,
        String = 1,
        Flag = 3,
        Int64 = 4,
        Double = 5,
    }

    public enum EventId
    {
        None = 0,
        Shutdown = 1,
        LogMessage = 2,
        GetPropertyReply = 3,
        SetPropertyReply = 4,
        CommandReply = 5,
        StartFile = 6,
        EndFile = 7,
        FileLoaded = 8,
        Seek = 20,
        PlaybackRestart = 21,
        PropertyChange = 22,
    }

    public enum EndReason
    {
        Eof = 0,
        Stop = 2,
        Quit = 3,
        Error = 4,
        Redirect = 5,
    }

    public enum RenderParamType
    {
        End = 0,
        ApiType = 1,
        AdvancedControl = 10,
        BlockForTargetTime = 12,
        SkipRendering = 13,
        SwSize = 17,
        SwFormat = 18,
        SwStride = 19,
        SwPointer = 20,
        D3D11InitParams = 21,
        D3D11Fbo = 22,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public EventId Id;
        public int Error;
        public ulong ReplyId;
        public void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventProperty
    {
        public byte* Name;
        public Format Format;
        public void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventEndFile
    {
        public EndReason Reason;
        public int Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventLogMessage
    {
        public byte* Prefix;
        public byte* Level;
        public byte* Text;
        public int LogLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RenderParam(RenderParamType type, void* data)
    {
        public RenderParamType Type = type;
        public void* Data = data;
    }

    public static string? Text(byte* utf8) => Marshal.PtrToStringUTF8((nint)utf8);
}
