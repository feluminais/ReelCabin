namespace ReelCabin.Core.Library;

/// <summary>Files and folders that hold no movies and shows: kept out of the library, listed on their own, and added back.</summary>
public sealed partial class LocalLibrary
{
    public AsideChange SetAside(IReadOnlyCollection<int> fileIds, bool other) => Told(_aside.SetFiles(Reachable(fileIds), other));

    public AsideChange AddBack(IReadOnlyCollection<int> fileIds) => Told(_aside.AddBack(Reachable(fileIds)));

    public AsideChange SetFolderContents(int folderId, string relPath, FolderContents contents)
    {
        if (!_viewer.CanReach(folderId) || _folders.All().All(f => f.Id != folderId))
            throw new ArgumentException($"There is no folder with id {folderId}.", nameof(folderId));

        return Told(_aside.SetFolder(folderId, relPath, contents), folderChanged: true);
    }

    public void Undo(AsideChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _aside.Undo(change);
        RaiseChanged();
    }

    public IReadOnlyList<FolderAround> FoldersAround(IReadOnlyCollection<int> fileIds) => _aside.Around(Reachable(fileIds));

    public IReadOnlyList<OwnVideo> OtherVideos() => _aside.Others(_viewer.UserId).Where(v => _viewer.CanReach(v.FolderId)).ToList();

    public void SetOthersWatched(IReadOnlyCollection<int> fileIds, bool watched)
    {
        _progress.SetWatched(_viewer.UserId, Reachable(fileIds), watched);
        NotifyProgressChanged();
    }

    public void SetLength(int fileId, double seconds) => _files.SetDuration(fileId, seconds);

    private AsideChange Told(AsideChange change, bool folderChanged = false)
    {
        if (change.Count > 0 || folderChanged) RaiseChanged();
        return change;
    }

    private List<int> Reachable(IReadOnlyCollection<int> fileIds)
    {
        if (_viewer.AllowedFolderIds is null) return [.. fileIds];

        return [.. fileIds.Where(id => _files.Get(id) is { } file && _viewer.CanReach(file.FolderId))];
    }
}
