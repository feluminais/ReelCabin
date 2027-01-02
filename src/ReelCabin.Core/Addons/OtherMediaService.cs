using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;

namespace ReelCabin.Core.Addons;

/// <summary>A video on the Other media page: its file, and the name, group and picture the module keeps for it.</summary>
public sealed record ShelvedVideo(OwnVideo File, string Name, int? GroupId, VideoPicture? Picture);

public sealed record MediaShelf(IReadOnlyList<VideoGroup> Groups, IReadOnlyList<ShelvedVideo> Videos)
{
    public static MediaShelf Empty { get; } = new([], []);
}

/// <summary>
/// The videos that are no movies or shows, as the module for them arranges them. The files are the library's. The names,
/// groups and pictures are the module's, so without it there is no such page and <see cref="IsOn"/> is false.
/// </summary>
public sealed class OtherMediaService
{
    private readonly AddonManager _addons;
    private readonly IOwnerLibrary _library;
    private readonly ActivityHub _hub;
    private volatile IOtherMediaAddon? _told; // the module listeners last heard of

    public OtherMediaService(AddonManager addons, IOwnerLibrary library, ActivityHub hub)
    {
        _addons = addons;
        _library = library;
        _hub = hub;
        _told = addons.OtherMedia;
        addons.Changed += Follow;
    }

    /// <summary>Raised on any thread when a name, group or picture changed, and when the module came or went.</summary>
    public event Action? Changed;

    public bool IsOn => _addons.OtherMedia is not null;

    /// <summary>All groups and videos. Empty without the module. Null when it fails, which the activity log then says.</summary>
    public async Task<MediaShelf?> LoadAsync(CancellationToken ct)
    {
        if (_addons.OtherMedia is not { } module) return MediaShelf.Empty;

        try
        {
            var files = await Task.Run(_library.OtherVideos, ct).ConfigureAwait(false);
            var shelf = await module.ArrangeAsync([.. files.Select(f => new OtherVideoFile(f.FileId, f.Path, f.GroupFolder, f.Size))], ct)
                .ConfigureAwait(false);
            var said = shelf.Videos.DistinctBy(v => v.FileId).ToDictionary(v => v.FileId);
            return new MediaShelf(shelf.Groups, [.. files.Select(f => said.GetValueOrDefault(f.FileId) is { } video
                ? new ShelvedVideo(f, video.Name, video.GroupId, video.Picture)
                : new ShelvedVideo(f, Path.GetFileNameWithoutExtension(f.Path), null, null))]);
        }
        catch (AddonException e)
        {
            _hub.Log(ActivityLevel.Warning, "Couldn't read Other media", e.InnerException?.Message);
            return null;
        }
    }

    // Each edit answers false when it failed, which the activity log then says.

    public Task<bool> RenameAsync(int fileId, string? name) => EditAsync("rename the video", m => m.RenameAsync(fileId, name, CancellationToken.None));

    public Task<bool> SetPictureAsync(int fileId, VideoPicture? picture) =>
        EditAsync("change the picture", m => m.SetPictureAsync(fileId, picture, CancellationToken.None));

    public Task<bool> MoveAsync(IReadOnlyList<int> fileIds, int? groupId) =>
        EditAsync("change the group", m => m.MoveAsync(fileIds, groupId, CancellationToken.None));

    /// <returns>The group's number, or null when it could not be made.</returns>
    public async Task<int?> AddGroupAsync(string name, IReadOnlyList<int> fileIds)
    {
        var number = 0;
        return await EditAsync("make the group", async m => number = await m.AddGroupAsync(name, fileIds, CancellationToken.None).ConfigureAwait(false))
            .ConfigureAwait(false) ? number : null;
    }

    public Task<bool> RenameGroupAsync(int groupId, string name) =>
        EditAsync("rename the group", m => m.RenameGroupAsync(groupId, name, CancellationToken.None));

    public Task<bool> SetGroupPictureAsync(int groupId, VideoPicture? picture) =>
        EditAsync("change the picture", m => m.SetGroupPictureAsync(groupId, picture, CancellationToken.None));

    public Task<bool> RemoveGroupAsync(int groupId) => EditAsync("delete the group", m => m.RemoveGroupAsync(groupId, CancellationToken.None));

    private async Task<bool> EditAsync(string what, Func<IOtherMediaAddon, Task> edit)
    {
        if (_addons.OtherMedia is not { } module) return false;

        try
        {
            await edit(module).ConfigureAwait(false);
        }
        catch (AddonException e)
        {
            _hub.Log(ActivityLevel.Warning, $"Couldn't {what}", e.InnerException?.Message);
            return false;
        }

        Changed?.Invoke();
        return true;
    }

    // The manager tells from any thread, about every module.
    private void Follow()
    {
        var module = _addons.OtherMedia;
        if (ReferenceEquals(module, _told)) return;

        _told = module;
        Changed?.Invoke();
    }
}
