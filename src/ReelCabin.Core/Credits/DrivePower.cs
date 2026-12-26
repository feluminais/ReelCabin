using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ReelCabin.Core.Credits;

/// <summary>Tells whether a drive has stopped to save power, without starting it.</summary>
public static partial class DrivePower
{
    private const uint ShareReadAndWrite = 3;
    private const uint OpenExisting = 3;

    /// <returns>Null when Windows can't tell, as for a network folder.</returns>
    public static bool? IsAsleep(string path)
    {
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(path) is not { Length: 3 } root || root[1] != ':') return null;

        // Opened with no access at all, a volume only answers questions about itself and its drive stays as it is.
        using var volume = CreateFileW($@"\\.\{root[..2]}", 0, ShareReadAndWrite, 0, OpenExisting, 0, 0);
        return !volume.IsInvalid && GetDevicePowerState(volume, out var on) ? !on : null;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDevicePowerState(SafeFileHandle device, [MarshalAs(UnmanagedType.Bool)] out bool on);
}
