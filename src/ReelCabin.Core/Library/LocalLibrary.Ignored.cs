using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Library;

/// <summary>Something a library folder's ignored list shows: a top-level folder with no video, or a file marked "not a movie or show".</summary>
/// <param name="FileId">The marked file. Null for a folder.</param>
public sealed record IgnoredEntry(int FolderId, string RelPath, int? FileId = null);

/// <summary>What deleting or moving an ignored entry takes along, as it was when the person was asked.</summary>
public sealed record IgnoredPreview(IgnoredEntry Entry, string Path, int FileCount, long Size);

/// <summary>
/// Deleting and moving what the Folders page lists as ignored. Both look at the entry again first: it must still be
/// ignored, and lie below an added folder and not be one, hold one, or go through a link. A problem is a
/// <see cref="DiskProblemException"/>, and then nothing happened unless its message says otherwise.
/// </summary>
public sealed partial class LocalLibrary
{
    public IgnoredPreview PreviewIgnored(IgnoredEntry entry)
    {
        var path = IgnoredPath(entry);
        var name = Path.GetFileName(path);
        DiskMove.Contents contents;
        try
        {
            contents = DiskMove.List(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DiskProblemException($"Couldn't read \"{name}\": {DiskMove.Reason(e)}", e);
        }

        // Ignored by the last scan, and perhaps filled since.
        if (entry.FileId is null && contents.Files.Any(f => MediaFileRules.IsVideo(f.RelPath)))
            throw new DiskProblemException($"\"{name}\" has a video in it now. Rescan the library to see it.");

        return new IgnoredPreview(entry, path, contents.Files.Count, contents.Size);
    }

    /// <summary>Sends the entry to the Recycle Bin. One that Windows would delete for good is left where it is.</summary>
    /// <param name="preview">What the person agreed to. Something added or taken away since is a problem.</param>
    public void DeleteIgnored(IgnoredPreview preview)
    {
        if (PreviewIgnored(preview.Entry) != preview)
            throw new DiskProblemException($"\"{Path.GetFileName(preview.Path)}\" changed in the meantime. Try again.");

        var name = Path.GetFileName(preview.Path);
        var result = SendToBin(preview.Path);
        switch (result.Outcome)
        {
            case RecycleOutcome.Recycled:
                Forget(preview.Entry, fileIsGone: true);
                break;
            case RecycleOutcome.Declined:
                throw new DiskProblemException($"\"{name}\" can't go to the Recycle Bin, so it was not deleted.");
            default:
                throw new DiskProblemException(result.Detail ?? $"Windows couldn't move \"{name}\" to the Recycle Bin.");
        }
    }

    /// <summary>Moves the entry into another folder on this PC, under its own name.</summary>
    /// <returns>The library folder it is in now. Null when it left the library.</returns>
    public int? MoveIgnored(IgnoredEntry entry, string targetFolder)
    {
        var path = PreviewIgnored(entry).Path;
        var moved = DiskMove.Into(path, targetFolder, SameDrive);
        var now = _folders.All().FirstOrDefault(f => DiskMove.IsInside(moved, f.Path));
        // A file that stays in the library keeps its row: the scan of its new folder finds it there.
        Forget(entry, fileIsGone: now is null);
        return now?.Id;
    }

    /// <summary>Whether two paths are on one drive. Tests set it to try the way across drives on one.</summary>
    internal Func<string, string, bool>? SameDrive { get; set; }

    /// <summary>What recycles an ignored entry. Tests put a stand-in here, so nothing of theirs reaches the real Recycle Bin.</summary>
    internal Func<string, RecycleResult> SendToBin { get; set; } = RecycleOnly.Send;

    private string IgnoredPath(IgnoredEntry entry)
    {
        var all = _folders.All();
        var folders = all.ToDictionary(f => f.Id, f => f.Path);
        if (!_viewer.CanReach(entry.FolderId) || InsideLibrary(folders, entry.FolderId, entry.RelPath) is not { } path)
            throw new DiskProblemException("That item is not inside a library folder, so it was left alone.");

        if (!IsStillIgnored(entry)) throw new DiskProblemException("That item is no longer on the ignored list.");
        if (all.Any(f => DiskMove.Same(f.Path, path) || DiskMove.IsInside(f.Path, path)))
            throw new DiskProblemException("That folder contains a library folder, so it was left alone.");

        var name = Path.GetFileName(path);
        if (entry.FileId is null ? !Directory.Exists(path) : !File.Exists(path))
            throw new DiskProblemException($"\"{name}\" is not on the disk any more. Rescan the library to update the list.");

        // A link's target can be anywhere, so what is on the list may not be what is on the disk.
        for (var at = path; at is not null && !DiskMove.Same(at, folders[entry.FolderId]); at = Path.GetDirectoryName(at))
        {
            if (new DirectoryInfo(at).LinkTarget is not null)
                throw new DiskProblemException($"\"{Path.GetFileName(at)}\" is a link to another place. Change it in File Explorer.");
        }

        return path;
    }

    private bool IsStillIgnored(IgnoredEntry entry) => entry.FileId is { } id
        ? _files.NotMedia().Any(f => f.Id == id && f.FolderId == entry.FolderId && f.RelPath == entry.RelPath)
        : _scans.TryGetValue(entry.FolderId, out var scan) && scan.IgnoredFolders.Contains(entry.RelPath, StringComparer.OrdinalIgnoreCase);

    // The list loses the entry at once, not with the next scan.
    private void Forget(IgnoredEntry entry, bool fileIsGone)
    {
        if (entry.FileId is { } id)
        {
            if (!fileIsGone) return;

            _files.Remove([id]);
            _titles.DeleteOrphanProvisional();
        }
        else if (_scans.TryGetValue(entry.FolderId, out var scan))
        {
            _scans[entry.FolderId] = scan with
            {
                IgnoredFolders = scan.IgnoredFolders.Where(f => !string.Equals(f, entry.RelPath, StringComparison.OrdinalIgnoreCase)).ToList(),
            };
        }

        RaiseChanged();
    }
}
