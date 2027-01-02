using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>What the videos of a folder are.</summary>
public enum FolderContents
{
    /// <summary>Movies and shows, which are identified. True of every folder nobody marked.</summary>
    Titles,

    /// <summary>Videos of another kind, for the Other media page.</summary>
    Other,

    /// <summary>Videos of another kind, listed under Ignored and nowhere else.</summary>
    Ignored,
}

/// <param name="RelPath">The folder below the library folder, with backslashes. Empty for the library folder itself.</param>
public sealed record FolderMark(int FolderId, string RelPath, FolderContents Contents);

/// <summary>A marked folder as the Folders page lists it.</summary>
/// <param name="FileCount">How many files the mark keeps out of Movies and Shows.</param>
public sealed record MarkedFolder(string RelPath, FolderContents Contents, int FileCount);

/// <summary>A folder a file is in, near or far, and what marking it would take out of Movies and Shows.</summary>
/// <param name="FileCount">The videos in it and below. Those matched by hand stay, and are not counted.</param>
/// <param name="Titles">The names of the matched movies and shows that would have no file left.</param>
public sealed record FolderAround(int FolderId, string RelPath, string Path, int FileCount, IReadOnlyList<string> Titles);

/// <summary>A video of another kind than movies and shows.</summary>
/// <param name="GroupFolder">The folder on the disk it starts grouped by: the first one below the marked folder, else the marked folder. Null for none.</param>
/// <param name="Written">When the file was last written, which for a video from a camera is when it was taken.</param>
/// <param name="LengthS">In seconds. Null until something read it.</param>
public sealed record OwnVideo(
    int FileId, int FolderId, string RelPath, string Path, string? GroupFolder, long Size, DateTime Written,
    double? LengthS, double PositionS, bool Watched, DateTime? LastPlayed);

/// <summary>What setting files aside, or adding them back, changed. It is all that taking it back needs.</summary>
public sealed class AsideChange
{
    internal AsideChange(IReadOnlyList<FileBefore> files) => Files = files;

    /// <summary>How many files went, or came back.</summary>
    public int Count => Files.Count;

    internal IReadOnlyList<FileBefore> Files { get; }

    /// <summary>The folder whose mark changed, and its marks and those inside it from before.</summary>
    internal (int FolderId, string RelPath)? Folder { get; init; }

    internal IReadOnlyList<FolderMark> Marks { get; init; } = [];

    /// <param name="Match">The match it had. Null for a file that was waiting for one.</param>
    internal sealed record FileBefore(int Id, bool IsAside, long? Extra, bool Other, CurrentMatch? Match = null);
}
