namespace ReelCabin.Core.Scanning;

/// <param name="IgnoredFolders">Top-level folders with no video file anywhere below them, as relative paths.</param>
/// <param name="SkippedLocked">Files another program holds open (a download in progress). The next scan picks them up.</param>
/// <param name="FolderUnavailable">The folder could not be read, so its files were marked missing and nothing else changed.</param>
/// <param name="UnreadableFolders">Subfolders the scan could not list, as relative paths. Rows below them were left as they were.</param>
public sealed record ScanResult(
    int Added,
    int Changed,
    int MarkedMissing,
    int Restored,
    int Relinked,
    IReadOnlyList<string> IgnoredFolders,
    IReadOnlyList<string> SkippedLocked,
    bool FolderUnavailable,
    IReadOnlyList<string>? UnreadableFolders = null)
{
    public IReadOnlyList<string> UnreadableFolders { get; } = UnreadableFolders ?? [];
}
