using ReelCabin.Addons;

namespace ReelCabin.Core.Addons;

/// <summary>The module for other videos as the app calls it (see <see cref="AddonGuard"/>).</summary>
internal sealed class GuardedOtherMedia(IOtherMediaAddon inner, Action<Exception> broke) : AddonGuard(broke), IOtherMediaAddon
{
    public Task<OtherMediaShelf> ArrangeAsync(IReadOnlyList<OtherVideoFile> files, CancellationToken ct) =>
        GuardAsync(() => inner.ArrangeAsync(files, ct), ct);

    public Task RenameAsync(int fileId, string? name, CancellationToken ct) => EditAsync(() => inner.RenameAsync(fileId, name, ct), ct);

    public Task SetPictureAsync(int fileId, VideoPicture? picture, CancellationToken ct) =>
        EditAsync(() => inner.SetPictureAsync(fileId, picture, ct), ct);

    public Task<int> AddGroupAsync(string name, IReadOnlyList<int> fileIds, CancellationToken ct) =>
        GuardAsync(() => inner.AddGroupAsync(name, fileIds, ct), ct);

    public Task MoveAsync(IReadOnlyList<int> fileIds, int? groupId, CancellationToken ct) =>
        EditAsync(() => inner.MoveAsync(fileIds, groupId, ct), ct);

    public Task RenameGroupAsync(int groupId, string name, CancellationToken ct) =>
        EditAsync(() => inner.RenameGroupAsync(groupId, name, ct), ct);

    public Task SetGroupPictureAsync(int groupId, VideoPicture? picture, CancellationToken ct) =>
        EditAsync(() => inner.SetGroupPictureAsync(groupId, picture, ct), ct);

    public Task RemoveGroupAsync(int groupId, CancellationToken ct) => EditAsync(() => inner.RemoveGroupAsync(groupId, ct), ct);

    private Task EditAsync(Func<Task> edit, CancellationToken ct) => GuardAsync(async () =>
    {
        await edit().ConfigureAwait(false);
        return true;
    }, ct);
}
