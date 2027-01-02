namespace ReelCabin.Addons;

/// <summary>
/// A module that looks after videos that are no movies or shows: home videos, recordings, clips. The app finds the files,
/// shows them and plays them. The module says what each is called, which group it is in and what picture it has.
/// </summary>
public interface IOtherMediaAddon : IAddon
{
    /// <summary>
    /// Everything about these videos, which are all there are now. Asked when they are shown and after files came, moved or
    /// went. A video the module meets for the first time gets a group here, which it then remembers.
    /// </summary>
    Task<OtherMediaShelf> ArrangeAsync(IReadOnlyList<OtherVideoFile> files, CancellationToken ct);

    /// <summary>Calls a video something else than its file. Null takes that back.</summary>
    Task RenameAsync(int fileId, string? name, CancellationToken ct);

    /// <summary>Null takes the chosen picture back.</summary>
    Task SetPictureAsync(int fileId, VideoPicture? picture, CancellationToken ct);

    /// <summary>Makes a group with these videos in it, which leave the one they were in.</summary>
    /// <returns>The group's number.</returns>
    Task<int> AddGroupAsync(string name, IReadOnlyList<int> fileIds, CancellationToken ct);

    /// <summary>Puts videos into a group, or into none.</summary>
    Task MoveAsync(IReadOnlyList<int> fileIds, int? groupId, CancellationToken ct);

    Task RenameGroupAsync(int groupId, string name, CancellationToken ct);

    /// <summary>Null takes the chosen picture back.</summary>
    Task SetGroupPictureAsync(int groupId, VideoPicture? picture, CancellationToken ct);

    /// <summary>Takes a group apart. Its videos are then in none.</summary>
    Task RemoveGroupAsync(int groupId, CancellationToken ct);
}

/// <param name="Id">The app's number for the file. It stays when the file is moved or renamed inside the library.</param>
/// <param name="GroupFolder">The folder on the disk whose videos start out as one group. Null for a video that starts in none.</param>
public sealed record OtherVideoFile(int Id, string Path, string? GroupFolder, long Size);

/// <param name="Groups">The ones with a video in them, and the ones someone made.</param>
public sealed record OtherMediaShelf(IReadOnlyList<VideoGroup> Groups, IReadOnlyList<OtherVideo> Videos);

public sealed record VideoGroup(int Id, string Name, VideoPicture? Picture = null);

public sealed record OtherVideo(int FileId, string Name, int? GroupId = null, VideoPicture? Picture = null);

public enum PictureKind
{
    /// <summary>A moment of the video, in seconds from its start.</summary>
    Frame,

    /// <summary>A picture that comes with the app, by its key.</summary>
    Drawing,

    /// <summary>A picture file. The module copies the one it is given, and answers with the path of its copy.</summary>
    Photo,
}

public sealed record VideoPicture(PictureKind Kind, string Value);
