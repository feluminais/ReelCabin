using System.Diagnostics;
using System.Text;

namespace ReelCabin.Core.Probing;

/// <summary>How ffprobe is started, the same for everything that reads its answer.</summary>
internal static class FfprobeCommand
{
    /// <param name="configured">The ffprobe to run. Null or blank looks "ffprobe" up on PATH.</param>
    public static ProcessStartInfo StartInfo(string? configured, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(string.IsNullOrWhiteSpace(configured) ? "ffprobe" : configured)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // ffprobe writes UTF-8. Left out, an app with no console reads it in the PC's own code page, and every
            // name outside ASCII comes out garbled.
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }
}
