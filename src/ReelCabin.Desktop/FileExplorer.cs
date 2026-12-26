using System.Diagnostics;

namespace ReelCabin.Desktop;

/// <summary>Shows library files in File Explorer.</summary>
public static class FileExplorer
{
    /// <summary>
    /// One file on disk opens its folder with the file selected. Several open the folder that holds them all. Files that
    /// are gone open the folder they were in. Touches the disk: call off the UI thread.
    /// </summary>
    /// <returns>False when neither the files nor their folders are there.</returns>
    public static bool Reveal(IReadOnlyList<string> paths)
    {
        var found = paths.Where(File.Exists).ToList();
        if (found.Count == 1)
        {
            Start($"/select,\"{found[0]}\"");
            return true;
        }

        var folder = found.Count > 0
            ? CommonFolder(found)
            : paths.Select(Path.GetDirectoryName).FirstOrDefault(Directory.Exists);
        if (folder is null) return false;

        Start($"\"{folder}\"");
        return true;
    }

    /// <summary>Opens a folder that is there.</summary>
    public static void Open(string folder) => Start($"\"{folder}\"");

    // The deepest folder that holds every path. The first one's folder when they share none (different drives).
    internal static string? CommonFolder(IReadOnlyList<string> paths)
    {
        var common = Path.GetDirectoryName(paths[0]);
        while (common is not null && !paths.All(p => Holds(common, p))) common = Path.GetDirectoryName(common);
        return common ?? Path.GetDirectoryName(paths[0]);
    }

    private static bool Holds(string folder, string path)
    {
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void Start(string arguments)
    {
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false });
    }
}
