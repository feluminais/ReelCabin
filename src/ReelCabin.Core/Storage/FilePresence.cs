namespace ReelCabin.Core.Storage;

/// <summary>Tells a file that is gone from one that only can't be reached right now.</summary>
internal static class FilePresence
{
    /// <summary>
    /// True when the library folder is there and the file below it is not. False when the folder itself can't be
    /// found (a drive that is not connected), when the file is there, when a link on the way leads to a place that can't
    /// be opened (a drive mounted in a folder), and when nothing can be said (access denied).
    /// </summary>
    public static bool IsGone(string folderPath, string relPath)
    {
        try
        {
            if (!Directory.Exists(folderPath)) return false;

            File.GetAttributes(Path.Combine(folderPath, relPath));
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Asked again: the folder may have gone between the two looks.
            return !IsBehindBrokenLink(folderPath, relPath) && Directory.Exists(folderPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The library folder, or one between it and the file, is a link whose target can't be opened. Windows says "path not
    /// found" for everything below such a link, and that the link itself is there.
    /// </summary>
    private static bool IsBehindBrokenLink(string folderPath, string relPath)
    {
        var directory = folderPath;
        foreach (var name in relPath.Split('\\', '/').SkipLast(1).Prepend(""))
        {
            directory = Path.Combine(directory, name);
            try
            {
                if (!File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false; // not there, so the file was deleted with its folder
            }

            try
            {
                using var entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
                entries.MoveNext();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }
}
