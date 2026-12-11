namespace ReelCabin.Core.Library;

/// <summary>Why nothing was done, or what was left half done, in words for the person at the PC.</summary>
public sealed class DiskProblemException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// Moves one file or folder into another folder and never overwrites. Within a drive it is a rename. To another drive
/// the copy is made under a temporary name beside its destination, checked, and only then given its name, after which
/// the originals go. Until that rename a failure leaves the original as it was and takes the copy away again.
/// </summary>
internal static class DiskMove
{
    private const int NotSameDevice = unchecked((int)0x80070011);
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private const int HandleDiskFull = unchecked((int)0x80070027);
    private const int DiskFull = unchecked((int)0x80070070);

    private static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };
    private static readonly EnumerationOptions OneLevel = new() { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };

    internal sealed record Entry(string RelPath, long Size, DateTime LastWriteUtc);

    /// <summary>What is below a folder, or the one file. <see cref="HasLinks"/> tells that a link to another place is among it.</summary>
    internal sealed record Contents(IReadOnlyList<Entry> Files, IReadOnlyList<string> Folders, bool HasLinks)
    {
        public long Size => Files.Sum(f => f.Size);
    }

    /// <summary>Lists a file or folder. A link inside it is named, not followed.</summary>
    internal static Contents List(string path)
    {
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            return new Contents([new Entry("", info.Length, info.LastWriteTimeUtc)], [], info.LinkTarget is not null);
        }

        var files = new List<Entry>();
        var folders = new List<string>();
        var links = false;
        var waiting = new Stack<DirectoryInfo>([new DirectoryInfo(path)]);
        while (waiting.TryPop(out var directory))
        {
            foreach (var found in directory.EnumerateFileSystemInfos("*", OneLevel))
            {
                var relPath = Path.GetRelativePath(path, found.FullName);
                if (found.Attributes.HasFlag(FileAttributes.ReparsePoint) && found.LinkTarget is not null)
                {
                    links = true;
                }
                else if (found is DirectoryInfo below)
                {
                    folders.Add(relPath);
                    waiting.Push(below);
                }
                else
                {
                    var file = (FileInfo)found;
                    files.Add(new Entry(relPath, file.Length, file.LastWriteTimeUtc));
                }
            }
        }

        return new Contents(files, folders, links);
    }

    /// <param name="source">The full path of the file or folder.</param>
    /// <param name="targetFolder">The folder it goes into, under its own name.</param>
    /// <param name="sameDrive">Whether a rename can do it. Null compares the drives.</param>
    /// <returns>Where it is now.</returns>
    /// <exception cref="DiskProblemException">It was not moved, or it was and the original could not be removed.</exception>
    public static string Into(string source, string targetFolder, Func<string, string, bool>? sameDrive = null)
    {
        var name = Path.GetFileName(source);
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFolder));
        if (!Directory.Exists(target)) throw new DiskProblemException("Can't find that folder.");
        if (Same(target, Path.GetDirectoryName(source)!)) throw new DiskProblemException($"\"{name}\" is already in that folder.");
        if (Same(target, source) || IsInside(target, source)) throw new DiskProblemException("A folder can't be moved into itself.");

        var destination = Path.Combine(target, name);
        if (Path.Exists(destination)) throw Taken(name);

        try
        {
            if ((sameDrive ?? SameDrive)(source, destination))
            {
                try
                {
                    Rename(source, destination);
                    return destination;
                }
                catch (IOException e) when (e.HResult == NotSameDevice)
                {
                    // A drive mounted as a folder: it looks like one drive and is two.
                }
            }

            Copy(source, destination, name);
            return destination;
        }
        catch (Exception e) when (e is not DiskProblemException and (IOException or UnauthorizedAccessException))
        {
            throw Explain(e, name, destination);
        }
    }

    private static void Copy(string source, string destination, string name)
    {
        var contents = List(source);
        if (contents.HasLinks) throw new DiskProblemException($"\"{name}\" has links to other places in it. Move it in File Explorer.");
        if (FreeSpace(destination) is { } free && free < contents.Size) throw new DiskProblemException("That drive doesn't have enough free space.");

        // A copied original that is open somewhere could not be removed. Better to know before the copy.
        foreach (var file in contents.Files)
        {
            using var _ = new FileStream(At(source, file.RelPath), FileMode.Open, FileAccess.Read, FileShare.None);
        }

        // No video extension and a leading dot, so a scan that runs meanwhile takes it for nothing.
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".reelcabin-{Guid.NewGuid():N}.part");
        var isFolder = Directory.Exists(source);
        try
        {
            if (isFolder) Directory.CreateDirectory(temporary);
            foreach (var folder in contents.Folders) Directory.CreateDirectory(Path.Combine(temporary, folder));
            foreach (var file in contents.Files)
            {
                var copy = At(temporary, file.RelPath);
                File.Copy(At(source, file.RelPath), copy, overwrite: false);
                if (new FileInfo(copy).Length != file.Size) throw new DiskProblemException($"\"{name}\" changed while it was copied. Try again.");
            }

            var now = List(source);
            if (!now.Files.ToHashSet().SetEquals(contents.Files)) throw new DiskProblemException($"\"{name}\" changed while it was copied. Try again.");

            Rename(temporary, destination);
        }
        catch
        {
            TryRemoveCopy(temporary);
            throw;
        }

        RemoveOriginals(source, contents, isFolder, name, destination);
    }

    // Only what was copied goes, one by one: a file that appeared since keeps its folder.
    private static void RemoveOriginals(string source, Contents contents, bool isFolder, string name, string destination)
    {
        try
        {
            foreach (var file in contents.Files)
            {
                var path = At(source, file.RelPath);
                File.SetAttributes(path, FileAttributes.Normal); // a read-only file can't be removed
                File.Delete(path);
            }

            if (!isFolder) return;

            foreach (var folder in contents.Folders.OrderByDescending(f => f.Length)) Directory.Delete(Path.Combine(source, folder));
            Directory.Delete(source);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DiskProblemException(
                $"\"{name}\" was copied to {Path.GetDirectoryName(destination)}, but not all of the original could be removed: {Reason(e)}", e);
        }
    }

    private static void TryRemoveCopy(string temporary)
    {
        try
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            else if (Directory.Exists(temporary)) RemoveTree(temporary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The drive is gone or full of trouble. The original is untouched, and that is what the message says.
        }
    }

    // Read-only files came over with their mark, and Directory.Delete stops at them.
    private static void RemoveTree(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", Everything)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    private static string At(string root, string relPath) => relPath.Length == 0 ? root : Path.Combine(root, relPath);

    private static void Rename(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to, overwrite: false);
    }

    private static DiskProblemException Taken(string name) => new($"That folder already has a \"{name}\".");

    private static DiskProblemException Explain(Exception e, string name, string destination) =>
        Path.Exists(destination) ? Taken(name) : new DiskProblemException($"Couldn't move \"{name}\": {Reason(e)}", e);

    /// <summary>What Windows said, for the errors a person can do something about.</summary>
    internal static string Reason(Exception e) => e.HResult switch
    {
        SharingViolation or LockViolation => "another program is using it.",
        DiskFull or HandleDiskFull => "the drive is full.",
        _ when e is UnauthorizedAccessException => "Windows refused access, or another program is using it.",
        _ => e.Message,
    };

    internal static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    internal static bool IsInside(string child, string parent) =>
        child.StartsWith(Path.TrimEndingDirectorySeparator(parent).TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    private static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    // Null for a network place, which has no drive letter to ask.
    private static long? FreeSpace(string path)
    {
        try
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root && !root.StartsWith(@"\\", StringComparison.Ordinal)
                ? new DriveInfo(root).AvailableFreeSpace
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
