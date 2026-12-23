using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>Why titles moved between the library and the Archive on their own.</summary>
public enum ArchiveReason
{
    /// <summary>Their files were deleted.</summary>
    FilesDeleted,

    /// <summary>The library folder their files are in was removed from the app.</summary>
    FolderRemoved,

    /// <summary>They were archived, and a file for them was found.</summary>
    FileFound,
}

/// <summary>Titles that moved together, for the Activity log.</summary>
public sealed record ArchiveMove(ArchiveReason Reason, IReadOnlyList<MovedTitle> Titles);

/// <summary>
/// The Archive: titles that left the library and are kept with their watch history. A title is archived by hand, with its
/// files kept, or on its own when its last file goes (unless the setting is off, which forgets it). A new file brings it
/// back (<see cref="MatchStore"/>).
/// </summary>
public sealed partial class LocalLibrary
{
    // Files looked for on disk before the drive is taken for another one.
    private const int KnownFilesAsked = 20;

    /// <summary>How a drive is told from another with its letter. Tests set their own.</summary>
    internal Func<string, string?> DriveOf { get; init; } = DriveIdentity.Of;

    /// <summary>Raised when titles moved to the Archive or back on their own. A move made by hand raises nothing.</summary>
    public event Action<ArchiveMove>? TitlesMoved
    {
        add => _shared.TitlesMoved += value;
        remove => _shared.TitlesMoved -= value;
    }

    public bool ArchivesDeleted => _shared.ArchivesDeleted();

    public void MoveToArchive(IReadOnlyCollection<int> titleIds)
    {
        if (_archive.Archive(titleIds) > 0) RaiseChanged();
    }

    public void BackToLibrary(IReadOnlyCollection<int> titleIds)
    {
        if (_archive.Return(titleIds) > 0) RaiseChanged();
    }

    public int RemoveFromArchive(IReadOnlyCollection<int> titleIds)
    {
        var (archived, gone) = ArchivedAmong(titleIds);
        var (titles, departure) = _archive.Forget(archived, gone);
        Settle(departure, ArchiveReason.FilesDeleted);
        return titles;
    }

    public AfterFiles AfterRemovingFromArchive(IReadOnlyCollection<int> titleIds)
    {
        var (archived, gone) = ArchivedAmong(titleIds);
        return _archive.AfterForgetting(archived, gone);
    }

    // Those of the titles that are archived, and their files that are gone.
    private (List<int> Titles, List<int> GoneFiles) ArchivedAmong(IReadOnlyCollection<int> titleIds)
    {
        var snapshot = Snapshot();
        var archived = titleIds.Where(id => snapshot.Titles.GetValueOrDefault(id) is { ArchivedAt: not null }).ToList();
        return (archived, GoneAmong(snapshot, archived.SelectMany(id => snapshot.FilesByTitle[id])));
    }

    /// <summary>Takes a library folder out of the app. Its titles with no file elsewhere are archived, or forgotten with the setting off.</summary>
    public void RemoveFolder(int folderId)
    {
        var departure = _archive.RemoveFolder(folderId, ArchivesDeleted);
        _scans.TryRemove(folderId, out _);
        DeletePosters(departure);
        RaiseChanged();
        RaiseArchived(departure, ArchiveReason.FolderRemoved);
    }

    /// <summary>Tells who listens that identification brought these titles back from the Archive.</summary>
    public void ReportReturned(IReadOnlyCollection<int> titleIds)
    {
        var titles = _archive.Named(titleIds);
        if (titles.Count > 0) _shared.RaiseMoved(new ArchiveMove(ArchiveReason.FileFound, titles));
    }

    /// <summary>
    /// Lets go of the files the last scans marked missing and that are deleted, and archives the titles left with none.
    /// For when every scan is over and what they found is identified: until then a file that seems gone may turn up in
    /// another folder, or as a new copy that takes its place. Nothing happens with the setting off. A file stays marked
    /// missing when its folder could not be read, when it can't be told whether it is deleted, and while a file of the
    /// same name waits to be identified.
    /// </summary>
    public void ArchiveGoneFiles()
    {
        if (!ArchivesDeleted) return;

        HashSet<string>? waiting = null;
        var gone = new List<int>();
        foreach (var folder in _folders.All())
        {
            if (!folder.Enabled || _scans.GetValueOrDefault(folder.Id) is not { Unavailable: false }) continue;

            var missing = _archive.Missing(folder.Id);
            if (!IsSameDrive(folder, missing)) continue;

            waiting ??= missing.Count == 0 ? null : _archive.Waiting().Select(CopyKey).ToHashSet(StringComparer.Ordinal);
            gone.AddRange(missing
                .Where(f => !waiting!.Contains(CopyKey(f.Parsed)) && FilePresence.IsGone(folder.Path, f.RelPath))
                .Select(f => f.Id));
        }

        if (gone.Count == 0) return;

        _matches.HandOver(gone);
        Settle(_archive.RemoveFiles(gone, archive: true, onlyMissing: true), ArchiveReason.FilesDeleted);
    }

    /// <summary>
    /// The folder is still on the drive its files were found on. Another drive can get the letter of one that was
    /// unplugged, and a server can share a folder whose drive is not mounted: every file is missing then and none is
    /// deleted. The drive is noted while nothing is missing. Without that, or for a folder on the network, a file known
    /// for as long as the missing ones has to be there.
    /// </summary>
    private bool IsSameDrive(LibraryFolder folder, IReadOnlyList<MissingFile> missing)
    {
        var drive = _driveTypeOf(folder.Path) == DriveType.Network ? null : DriveOf(folder.Path);
        var noted = drive is not null && drive == _archive.DriveOf(folder.Id);
        if (noted) return true;

        if (missing.Count > 0
            && !_archive.KnownSince(folder.Id, missing.Max(f => f.FirstSeen), KnownFilesAsked)
                .Any(relPath => File.Exists(Path.Combine(folder.Path, relPath)))) return false;

        if (drive is not null) _archive.NoteDrive(folder.Id, drive);
        return true;
    }

    // What the name says the file is. Two files with the same are taken for copies of one thing until they are identified.
    private static string CopyKey(ParsedMedia parsed) => string.Join(
        '|', parsed.Kind, TitleNormalizer.Normalize(parsed.Title), parsed.Year, parsed.Season, string.Join(',', parsed.Episodes));

    /// <summary>Those of the files that are marked missing and are deleted, asking the disk again.</summary>
    private static List<int> GoneAmong(LibrarySnapshot snapshot, IEnumerable<FileEntry> files)
    {
        var folders = snapshot.Folders.ToDictionary(f => f.Id, f => f.Path);
        return files
            .Where(f => f.Missing && folders.TryGetValue(f.FolderId, out var folder) && FilePresence.IsGone(folder, f.RelPath))
            .Select(f => f.Id).ToList();
    }

    // After every write that took files from the library.
    private void Settle(Departure departure, ArchiveReason reason)
    {
        DeletePosters(departure);
        _titles.DeleteUnkeptProvisional();
        RaiseChanged();
        RaiseArchived(departure, reason);
    }

    private void DeletePosters(Departure departure)
    {
        foreach (var poster in departure.Posters.Where(CustomPosters.IsCustom)) _posters?.Delete(poster);
    }

    private void RaiseArchived(Departure departure, ArchiveReason reason)
    {
        if (departure.Archived.Count > 0) _shared.RaiseMoved(new ArchiveMove(reason, departure.Archived));
    }

    // ---- The Archive page ----

    public IReadOnlyList<ArchivedTitle> Archived(bool includeHidden)
    {
        var snapshot = Snapshot();
        return Cards(snapshot, includeHidden && _viewer.SeesHidden, listed: t => t.ArchivedAt is not null)
            .OrderByDescending(c => c.Archive!.Since).ThenBy(c => SortKey(c.Name), StringComparer.Ordinal)
            .Select(c =>
            {
                var aired = c.Kind == TitleKind.Show ? VisibleAired(snapshot, c.TitleId) : [];
                return new ArchivedTitle(c, aired.Count(e => snapshot.WatchedEpisodes.Contains(e.Id)), aired.Count);
            })
            .ToList();
    }

    public int? ArchivedId(int key, TitleKind kind) => _titles.ArchivedId(key, kind);

    public IReadOnlyList<TitleCard> SearchArchive(string query, int limit) => Search(query, limit, archived: true);
}
