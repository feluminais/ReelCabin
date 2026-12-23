using System.Globalization;
using System.Runtime.InteropServices;

namespace ReelCabin.Core.Library;

/// <summary>Tells one drive from another that has the same letter.</summary>
internal static partial class DriveIdentity
{
    private const int MaxPath = 260;

    /// <summary>The serial number Windows gave the volume the folder is on when it was formatted. Null when it can't be read.</summary>
    public static string? Of(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;

        // The volume a folder is on can be mounted in another folder, not only as a letter.
        Span<char> root = stackalloc char[MaxPath + 1];
        if (!GetVolumePathNameW(path, root, (uint)root.Length)) return null;

        var end = root.IndexOf('\0');
        return GetVolumeInformationW(new string(root[..end]), 0, 0, out var serial, 0, 0, 0, 0)
            ? serial.ToString("X8", CultureInfo.InvariantCulture)
            : null;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathNameW(string fileName, Span<char> volumePathName, uint length);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationW(
        string root, nint volumeName, uint volumeNameLength, out uint serial, nint maximumComponentLength, nint flags, nint fileSystemName, uint fileSystemNameLength);
}
