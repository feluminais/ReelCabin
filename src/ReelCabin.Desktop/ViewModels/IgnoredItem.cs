using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A row of the Folders page that stands for a place on disk: it shows a short path, and the whole one can be read and copied.</summary>
public abstract partial class DiskPlace : ObservableObject
{
    /// <summary>The whole path.</summary>
    public string Path { get; protected set; } = "";

    /// <summary>The path went to the clipboard from this row last.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PathTip))]
    public partial bool IsCopied { get; set; }

    public string PathTip => $"{Path}\n{(IsCopied ? "Copied" : "Click to copy")}";

    /// <summary>A path cut to its drive and its last two folders: "D:\…\Media\Movies". One that is that short already stays whole.</summary>
    public static string Shorten(string path)
    {
        var root = System.IO.Path.GetPathRoot(path) ?? "";
        var parts = path[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 3) return path;

        var start = root.Length == 0 || System.IO.Path.EndsInDirectorySeparator(root) ? root : root + "\\";
        return $@"{start}…\{parts[^2]}\{parts[^1]}";
    }
}

/// <summary>Something a library folder has that is not in the library: a folder with no video, or a file marked "not a movie or show".</summary>
public sealed partial class IgnoredItem : DiskPlace
{
    private string? _idleNote;

    public IgnoredItem(IgnoredEntry entry, string folderPath)
    {
        Entry = entry;
        Path = System.IO.Path.Combine(folderPath, entry.RelPath);
        Name = System.IO.Path.GetFileName(entry.RelPath);
        Files = entry.FileId is { } file ? [file] : [];
        Explain(null);
    }

    private IgnoredItem(IgnoredEntry entry, string folderPath, IReadOnlyList<int> files)
    {
        Entry = entry;
        Path = folderPath;
        Name = Plural.Of(files.Count, "camera video");
        Files = files;
    }

    /// <summary>One line for all videos of a library folder that a camera or a phone named.</summary>
    internal static IgnoredItem Camera(int folderId, string folderPath, IReadOnlyList<int> files) => new(CameraEntry(folderId), folderPath, files);

    internal static IgnoredEntry CameraEntry(int folderId) => new(folderId, "");

    public IgnoredEntry Entry { get; }

    public string Name { get; }

    /// <summary>The files it stands for. None for a folder with no video.</summary>
    public IReadOnlyList<int> Files { get; }

    /// <summary>Marked files and extras can be added back. A folder is back once it holds a video.</summary>
    public bool CanAddBack => Files.Count > 0;

    public bool IsFolder => Files.Count == 0;

    /// <summary>It is one thing on the disk, to move or delete.</summary>
    public bool IsOne => Entry.RelPath.Length > 0;

    /// <summary>
    /// Why it is ignored, where the list's heading says something else, and where in the library folder it is, or what
    /// is being done to it. Null for nothing to say.
    /// </summary>
    [ObservableProperty]
    public partial string? Note { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    internal void Explain(string? reason)
    {
        var parent = System.IO.Path.GetDirectoryName(Entry.RelPath) is { Length: > 0 } below ? Shorten(below) : null;
        _idleNote = reason is null || parent is null ? reason ?? parent : $"{reason} · {parent}";
        if (!IsBusy) Note = _idleNote;
    }

    /// <summary>"Moving…" while that is going on. Null when it is over.</summary>
    internal void SetBusy(string? doing)
    {
        IsBusy = doing is not null;
        Note = doing ?? _idleNote;
    }
}
