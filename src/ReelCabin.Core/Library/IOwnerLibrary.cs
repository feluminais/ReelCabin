using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

/// <summary>
/// This PC's own library: <see cref="ICollectionLibrary"/> plus the edits a viewer of a shared library cannot make. Edits only
/// change the app's own data. <see cref="DeleteFromDiskAsync"/> is the one call that touches media files.
/// </summary>
public interface IOwnerLibrary : ICollectionLibrary
{
    /// <summary>Files in the owner's folders that a link brings in from elsewhere, which sharing leaves out.</summary>
    int FilesBehindLinks();

    /// <summary>
    /// The shows identified with TMDB that have files linked to no episode ("Other files" on their pages), by name.
    /// Hidden files, hidden shows and files missing from disk are not counted. Empty for a library read from another PC.
    /// </summary>
    IReadOnlyList<ShowLooseFiles> ShowsWithLooseFiles();

    /// <summary>Sets the display name. Null (or blank) clears it. For a season, <paramref name="id"/> is <see cref="SeasonView.Id"/>.</summary>
    void Rename(TargetKind kind, int id, string? displayName);

    void SetHidden(TargetKind kind, int id, bool hidden);

    /// <summary>
    /// Replaces the file's match with a TMDB title chosen by the user, and remembers the choice for the other
    /// episodes of the same show folder. Throws <see cref="MetadataUnavailableException"/> when TMDB cannot
    /// answer. Nothing is stored then.
    /// </summary>
    Task FixMatchAsync(int fileId, int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>
    /// <see cref="FixMatchAsync"/> for this file alone: the other files of its show folder stay where they are, now and
    /// in later scans.
    /// </summary>
    Task FixFileMatchAsync(int fileId, int tmdbId, TitleKind kind, CancellationToken ct);

    /// <summary>
    /// What <see cref="ApplyFolderMatchAsync"/> would do if the viewer chose this show for the file: which waiting files
    /// of its folder get which episode, and which stay in review. Nothing is stored. Throws
    /// <see cref="MetadataUnavailableException"/> when TMDB cannot answer.
    /// </summary>
    Task<FolderMatchProposal> ProposeFolderMatchAsync(int fileId, int tmdbId, CancellationToken ct);

    /// <summary>
    /// Stores a proposal the viewer confirmed, as their own matches, with the folder rule of the chosen file when <see cref="FolderMatchProposal.Remember"/> is set. A file
    /// that is no longer waiting is left alone. Returns the files matched.
    /// </summary>
    Task<IReadOnlyList<int>> ApplyFolderMatchAsync(FolderMatchProposal proposal, CancellationToken ct);

    /// <summary>
    /// What reading the show's matched files again would change (see <see cref="EpisodeRepairProposal"/>), with the
    /// files of its folders that are on a film and are one of its episodes. Nothing is stored. Throws
    /// <see cref="MetadataUnavailableException"/> when TMDB cannot answer.
    /// </summary>
    Task<EpisodeRepairProposal> ProposeEpisodeRepairsAsync(int titleId, CancellationToken ct);

    /// <summary>
    /// Stores the rows of a proposal the viewer ticked. A file changed since the preview is left as it is. Watch marks
    /// follow the files and their progress stays with them.
    /// </summary>
    Task<EpisodeRepairOutcome> ApplyEpisodeRepairsAsync(EpisodeRepairProposal proposal, IReadOnlyCollection<int> fileIds, CancellationToken ct);

    /// <summary>
    /// Links the file to an episode chosen by the user, on the episode's show: as the whole episode (one more version
    /// when the episode has a file already), or as part <paramref name="part"/> of it, counted from 1. The choice
    /// stays through later scans.
    /// </summary>
    void SetEpisode(int fileId, int episodeId, int? part);

    /// <summary>The part number in the file's name and the other parts of its story. See <see cref="NamedParts"/>.</summary>
    NamedParts PartsNamedLike(int fileId);

    /// <summary>
    /// Takes back the "Fix match" picks behind a title: every file on it is queued for identification again and the
    /// folder rules those picks left are dropped. A file keeps its title until identification places it, so a run
    /// that cannot reach TMDB loses nothing. Returns the files queued.
    /// </summary>
    IReadOnlyList<int> ForgetMatch(int titleId);

    /// <summary>
    /// <see cref="ForgetMatch"/> for these files alone, such as those a folder match just stored: the user's picks among
    /// them are taken back and the files queued for identification again. Returns the files queued.
    /// </summary>
    IReadOnlyList<int> ForgetFileMatches(IReadOnlyCollection<int> fileIds);

    /// <summary>The title a file is on now, or null.</summary>
    int? TitleOfFile(int fileId);

    /// <summary>
    /// Every file of the title: each version of an episode or movie, missing files, and files in a folder that is
    /// switched off. The title page lists one file for an episode. A change to the whole title needs them all.
    /// </summary>
    IReadOnlyList<int> FileIdsOf(int titleId);

    /// <summary>Where these files are on this PC's disk, missing ones included. Empty for a library on another PC.</summary>
    IReadOnlyList<string> FilePaths(IReadOnlyCollection<int> fileIds);

    /// <summary>
    /// The file is not a movie or show: it leaves the lists and is not identified again, until
    /// <see cref="RestoreNotMedia"/>. <see cref="Folders"/> lists the files marked so.
    /// </summary>
    void MarkNotMedia(int fileId);

    /// <summary>
    /// Leaves a file that needs review without a match: it leaves the review list and stays in the library under its
    /// known show or file name, until a match is picked for it or <see cref="ForgetMatch"/> sends it back to identification.
    /// Only explicitly included files still in review on the same show go along. Returns the files left so.
    /// </summary>
    IReadOnlyList<int> LeaveUnmatched(int fileId, IReadOnlyCollection<int>? include = null, bool separate = false);

    /// <summary>Attach a file to a show without assigning episodes or creating a folder rule.</summary>
    Task KeepUnderShowAsync(int fileId, int tmdbId, CancellationToken ct);

    /// <summary>Takes back <see cref="MarkNotMedia"/>: the file waits for identification like a new one.</summary>
    void RestoreNotMedia(int fileId);

    /// <summary>
    /// Forgets the missing files of a title, an episode or one file: their rows go, with the place each was left at and
    /// the names and hides set on them. Only a file that is gone from a library folder that can be read is removed. One
    /// whose folder is unavailable stays, since its drive may only be unplugged. Nothing on disk is touched. A title left
    /// with no file is archived or forgotten, as <see cref="ArchivesDeleted"/> says.
    /// </summary>
    /// <returns>How many files were removed.</returns>
    int RemoveMissing(TargetKind kind, int id);

    /// <summary>What <see cref="RemoveMissing"/> would do to the titles, each asked for by itself. Asks the disk, and changes nothing.</summary>
    AfterFiles AfterRemovingMissing(TargetKind kind, IReadOnlyCollection<int> ids);

    /// <summary>
    /// Checks whether files waiting in Needs review are still on disk, marking any that are gone from a readable
    /// folder as missing without walking the folders. Returns how many were marked missing.
    /// </summary>
    int MarkMissingReviewFiles();

    // ---- The Archive ----

    /// <summary>A title whose last file is deleted, or whose folder is removed, is archived. False when it is forgotten.</summary>
    bool ArchivesDeleted { get; }

    /// <summary>The archived titles, newest first.</summary>
    IReadOnlyList<ArchivedTitle> Archived(bool includeHidden);

    /// <summary>The archived titles whose name matches, found and ordered as <see cref="ILibrary.SearchLocal"/> does. Hidden ones are left out.</summary>
    IReadOnlyList<TitleCard> SearchArchive(string query, int limit);

    /// <summary>The archived title with this source key and kind. Null when there is none.</summary>
    int? ArchivedId(int key, TitleKind kind);

    /// <summary>Archives the titles. Their files stay on disk, and their watch history is kept.</summary>
    void MoveToArchive(IReadOnlyCollection<int> titleIds);

    /// <summary>Puts archived titles back in the library. One with no file stays where it is.</summary>
    void BackToLibrary(IReadOnlyCollection<int> titleIds);

    /// <summary>
    /// Forgets archived titles with their watch history. One that is saved or in a collection stays there. One with a file
    /// that is not gone stays archived: the next scan would only bring it back.
    /// </summary>
    /// <returns>How many titles left the Archive.</returns>
    int RemoveFromArchive(IReadOnlyCollection<int> titleIds);

    /// <summary>What <see cref="RemoveFromArchive"/> would do to the titles. Asks the disk, and changes nothing.</summary>
    AfterFiles AfterRemovingFromArchive(IReadOnlyCollection<int> titleIds);

    // ---- Several titles at once: each call is one change, and all of it or none of it lands in the database. ----

    void SetTitlesHidden(IReadOnlyCollection<int> titleIds, bool hidden);

    // ---- Collections: what needs the owner's pictures or watchlist. The rest is in ICollectionLibrary. ----

    /// <summary>
    /// Keeps a copy of the picture (PNG) in the app's data and shows it as the collection's tile. Null goes back to
    /// its titles' posters.
    /// </summary>
    void SetCollectionImage(int collectionId, byte[]? png);

    /// <summary>Sets the color and blur of the collection's tile. What the look leaves open follows the app's setting.</summary>
    void SetCollectionLook(int collectionId, CollectionLook look);

    /// <summary>Adds a watchlist title whose files are not in the library to the collection.</summary>
    void AddSavedToCollection(int collectionId, int tmdbId, TitleKind kind);

    void RemoveSavedFromCollection(int collectionId, int tmdbId, TitleKind kind);

    /// <summary>Puts the collection's watchlist titles in this order.</summary>
    void ReorderSavedInCollection(int collectionId, IReadOnlyList<SavedRef> saved);

    /// <summary>Puts the titles in this order on the Movies or Shows page, for <see cref="TitleSort.Custom"/>.</summary>
    void ReorderTitles(IReadOnlyList<int> titleIds);

    // ---- Posters ----

    /// <summary>The poster the title shows and TMDB's. Null for a title that isn't in the library.</summary>
    PosterState? Poster(int titleId);

    /// <summary>Shows another TMDB poster for the title. Null goes back to TMDB's own.</summary>
    void SetPoster(int titleId, string? posterPath);

    /// <summary>Keeps a copy of the picture (PNG) in the app's data and shows it as the title's poster.</summary>
    void SetPosterImage(int titleId, byte[] png);

    // ---- Delete from disk ----

    DeletePreview PreviewDelete(int titleId);

    /// <summary>The files of several titles in one preview, for one confirmation.</summary>
    DeletePreview PreviewDelete(IReadOnlyCollection<int> titleIds);

    /// <summary>
    /// Sends the previewed files to the Recycle Bin. A title left with no file is archived or forgotten, as
    /// <see cref="ArchivesDeleted"/> says. Call only after the user confirmed the preview.
    /// </summary>
    Task<DeleteResult> DeleteFromDiskAsync(DeletePreview preview);
}
