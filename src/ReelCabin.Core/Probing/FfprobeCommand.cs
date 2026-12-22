using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ReelCabin.Core.Probing;

/// <summary>Runs ffprobe, the same way for everything that reads its answer.</summary>
internal static class FfprobeCommand
{
    // A file with dozens of tracks gives tens of kilobytes. More than this is not ffprobe's answer about a video.
    public const int MaxDetailsChars = 4 * 1024 * 1024;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <param name="configured">The ffprobe to run. Null or blank looks "ffprobe" up on PATH.</param>
    /// <param name="args">Its arguments.</param>
    /// <param name="maxChars">A longer answer is given up on.</param>
    /// <param name="onMissing">Called when there is no ffprobe to run.</param>
    /// <param name="ct">Stops ffprobe.</param>
    /// <returns>What ffprobe wrote, or null when it is missing, failed, took too long or wrote too much.</returns>
    public static async Task<string?> RunAsync(
        string? configured, IEnumerable<string> args, int maxChars, Action? onMissing, CancellationToken ct)
    {
        Process process;
        try
        {
            process = Process.Start(StartInfo(configured, args)) ?? throw new Win32Exception();
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or DirectoryNotFoundException)
        {
            onMissing?.Invoke();
            return null;
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            try
            {
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                var output = await ReadUpToAsync(process.StandardOutput, maxChars, timeout.Token).ConfigureAwait(false);
                if (output is null)
                {
                    Kill(process);
                    return null;
                }

                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                return process.ExitCode == 0 ? output : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Kill(process);
                return null;
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                throw;
            }
        }
    }

    // Null once the text grows past the limit.
    private static async Task<string?> ReadUpToAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[81920];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            if (text.Length + read > maxChars) return null;
            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }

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
